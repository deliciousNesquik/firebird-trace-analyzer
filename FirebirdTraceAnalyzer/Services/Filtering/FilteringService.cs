using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using FirebirdTraceAnalyzer.Interfaces;
using FirebirdTraceAnalyzer.Interfaces.EventProperties;
using FirebirdTraceAnalyzer.Interfaces.Filtering;
using FirebirdTraceAnalyzer.Models;
using FirebirdTraceParser.Enums;
using FirebirdTraceParser.Models.Events;
using NLog;

namespace FirebirdTraceAnalyzer.Services.Filtering;

public sealed class FilteringService : IFilteringService
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly IEventPropertyAccessor _propertyAccessor;
    private readonly IFieldDiscoveryService _fieldDiscovery;

    private readonly Dictionary<string, FilterDescriptor> _customFilters = new();

    private List<FilterDescriptor>? _lastGeneratedFilters;
    private HashSet<Type>? _lastEventTypes;

    public FilteringService(
        IEventPropertyAccessor propertyAccessor,
        IFieldDiscoveryService fieldDiscovery)
    {
        _propertyAccessor = propertyAccessor ?? throw new ArgumentNullException(nameof(propertyAccessor));
        _fieldDiscovery = fieldDiscovery ?? throw new ArgumentNullException(nameof(fieldDiscovery));
    }

    public void RegisterCustomFilter(FilterDescriptor descriptor)
    {
        // Словарь ключуется по Id: повторная регистрация с тем же Id перезапишет прежний фильтр.
        // Предупреждаем, чтобы коллизия Id (например, между плагинами) не терялась молча.
        if (_customFilters.TryGetValue(descriptor.Id, out var existing))
            Logger.Warn(
                "Filter with Id '{Id}' overwrites existing one: '{Old}' -> '{New}'",
                descriptor.Id, existing.DisplayName, descriptor.DisplayName);

        _customFilters[descriptor.Id] = descriptor;
        Logger.Info("Register filter: {DisplayName}", descriptor.DisplayName);
    }

    public IReadOnlyList<FilterDescriptor> GetAvailableFilters(IEnumerable<EventBase> events)
    {
        var eventList = events.ToList();
        
        if (eventList.Count == 0)
        {
            return _customFilters.Values
                .OrderBy(f => f.DisplayOrder)
                .ToList();
        }

        var currentEventTypes = eventList
            .Select(e => e.GetType())
            .ToHashSet();

        if (_lastEventTypes != null && 
            _lastGeneratedFilters != null && 
            currentEventTypes.SetEquals(_lastEventTypes))
        {
            Logger.Debug("Event types haven't changed, we'll reuse filters");
            // Значения/счётчики/диапазоны обновляются отдельно (ScanFilterValues + ApplyFilterValues):
            // тяжёлый O(N)-скан идёт в фоне, здесь возвращаем только структуру.
            return _lastGeneratedFilters;
        }

        Logger.Info("Event types have changed, we are generating new filters");

        var availableFilters = new List<FilterDescriptor>(_customFilters.Values);

        // Используем новый сервис для получения фильтруемых полей
        var filterableFields = _fieldDiscovery.GetFilterableFields(eventList);

        foreach (var field in filterableFields)
        {
            var filterId = _propertyAccessor.ToFilterId(field.PropertyPath);

            if (_customFilters.ContainsKey(filterId))
                continue;

            var descriptor = CreateFieldFilter(field, eventList);
            if (descriptor != null)
            {
                availableFilters.Add(descriptor);
            }
        }

        var result = availableFilters
            .OrderBy(f => f.Category)
            .ThenBy(f => f.DisplayOrder)
            .ToList();

        _lastGeneratedFilters = result;
        _lastEventTypes = currentEventTypes;

        return result;
    }

    // Скан (фон): только читает события и PropertyPath/FilterType дескрипторов, ничего не пишет в UI.
    public FilterValueScan ScanFilterValues(IReadOnlyList<EventBase> events, IReadOnlyList<FilterDescriptor> filters)
    {
        var scan = new FilterValueScan();

        foreach (var filter in filters)
        {
            switch (filter.FilterType)
            {
                case FilterType.EnumMultiSelect or FilterType.StringMultiSelect:
                {
                    // Для строк считаем OrdinalIgnoreCase — как CreateStringFilter и предикат, иначе
                    // 'isql' и 'ISQL' расходятся: счётчик занижается и появляется строка-дубль.
                    var valueCounts = new Dictionary<object, int>(MultiSelectComparer(filter.FilterType));
                    var isCollection = IsCollectionPath(filter.PropertyPath);
                    foreach (var evt in events)
                    foreach (var value in EnumerateValues(evt, filter.PropertyPath, isCollection))
                    {
                        valueCounts.TryGetValue(value!, out var count);
                        valueCounts[value!] = count + 1;
                    }
                    scan.MultiSelectCounts[filter.Id] = valueCounts;
                    break;
                }
                case FilterType.NumericRange or FilterType.DateTimeRange:
                {
                    IComparable? min = null, max = null;
                    var isCollection = IsCollectionPath(filter.PropertyPath);
                    foreach (var evt in events)
                    foreach (var raw in EnumerateValues(evt, filter.PropertyPath, isCollection))
                    {
                        if (raw is not IComparable value) continue;
                        if (min == null || value.CompareTo(min) < 0) min = value;
                        if (max == null || value.CompareTo(max) > 0) max = value;
                    }
                    if (min != null && max != null)
                        scan.Ranges[filter.Id] = (min, max);
                    break;
                }
            }
        }

        return scan;
    }

    // Применение (UI): пишет счётчики/новые значения/границы в дескрипторы. Только на UI-потоке.
    public void ApplyFilterValues(IReadOnlyList<FilterDescriptor> filters, FilterValueScan scan)
    {
        foreach (var filter in filters)
        {
            switch (filter.FilterType)
            {
                case FilterType.EnumMultiSelect or FilterType.StringMultiSelect:
                {
                    if (!scan.MultiSelectCounts.TryGetValue(filter.Id, out var valueCounts))
                        break;

                    foreach (var item in filter.AvailableValues)
                        item.Count = valueCounts.GetValueOrDefault(item.Value, 0);

                    var existingValues = filter.AvailableValues.Select(v => v.Value)
                        .ToHashSet(MultiSelectComparer(filter.FilterType));
                    foreach (var (value, count) in valueCounts.Where(kv => !existingValues.Contains(kv.Key)))
                    {
                        var displayName = value is Enum ? GetEnumDisplayName(value) : value.ToString()!;
                        filter.AvailableValues.Add(new FilterValueItem(value, displayName, count));
                    }
                    break;
                }
                case FilterType.NumericRange or FilterType.DateTimeRange:
                {
                    if (scan.Ranges.TryGetValue(filter.Id, out var range))
                    {
                        filter.MinValue = range.Min;
                        filter.MaxValue = range.Max;
                        filter.CurrentMinValue ??= filter.MinValue;
                        filter.CurrentMaxValue ??= filter.MaxValue;
                    }
                    break;
                }
            }
        }
    }

    public IEnumerable<EventBase> ApplyFilters(
        IEnumerable<EventBase> events,
        IEnumerable<FilterDescriptor> filters)
    {
        var activeFilters = filters.Where(f => f.IsActive).ToList();

        if (activeFilters.Count == 0)
            return events;

        Logger.Info("Apply {Count} activity filter(s)", activeFilters.Count);

        // Состояние фильтров (наборы значений, границы диапазонов) постоянно в течение одного прохода.
        // Компилируем предикат ОДИН раз на фильтр, а не пересобираем HashSet-ы и не парсим границы дат
        // на КАЖДОМ событии (на миллионах событий это были миллионы лишних аллокаций/парсингов).
        var compiled = new Func<EventBase, bool>[activeFilters.Count];
        for (var i = 0; i < activeFilters.Count; i++)
            compiled[i] = CompilePredicate(activeFilters[i]);

        return events.Where(evt =>
        {
            foreach (var predicate in compiled)
                if (!predicate(evt))
                    return false;
            return true;
        });
    }

    /// <summary>
    /// Строит предикат фильтра с предвычисленным состоянием (наборы значений/границы диапазона).
    /// Для стандартных полевых фильтров логика повторяет Check*-методы, но без пересчёта на каждое
    /// событие. Кастомные/плагинные фильтры сохраняют свой оригинальный предикат.
    /// </summary>
    private Func<EventBase, bool> CompilePredicate(FilterDescriptor filter)
    {
        // Кастомные фильтры (в т.ч. из плагинов) имеют произвольную логику — не подменяем её.
        if (_customFilters.ContainsKey(filter.Id))
            return filter.FilterPredicate;

        var path = filter.PropertyPath;
        switch (filter.FilterType)
        {
            case FilterType.EnumMultiSelect or FilterType.Boolean:
            {
                var included = filter.AvailableValues.Where(v => v.IsSelected).Select(v => v.Value).ToHashSet();
                var excluded = filter.AvailableValues.Where(v => v.IsExcluded).Select(v => v.Value).ToHashSet();
                if (included.Count == 0 && excluded.Count == 0)
                    return static _ => true;
                if (!IsCollectionPath(path))
                    return evt =>
                    {
                        var value = _propertyAccessor.GetValue(evt, path);
                        if (included.Count > 0 && (value == null || !included.Contains(value)))
                            return false;
                        return value == null || !excluded.Contains(value);
                    };
                // Путь коллекции: «совпал любой элемент» для included, «есть исключённый элемент» → скрыть.
                return evt =>
                {
                    var matchedIncluded = false;
                    foreach (var value in _propertyAccessor.GetValues(evt, path))
                    {
                        if (value == null) continue;
                        if (excluded.Contains(value)) return false;
                        if (included.Count > 0 && included.Contains(value)) matchedIncluded = true;
                    }
                    return included.Count == 0 || matchedIncluded;
                };
            }
            case FilterType.StringMultiSelect:
            {
                var included = filter.AvailableValues.Where(v => v.IsSelected).Select(v => v.Value.ToString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var excluded = filter.AvailableValues.Where(v => v.IsExcluded).Select(v => v.Value.ToString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (included.Count == 0 && excluded.Count == 0)
                    return static _ => true;
                if (!IsCollectionPath(path))
                    return evt =>
                    {
                        var value = _propertyAccessor.GetValue(evt, path)?.ToString();
                        if (included.Count > 0 && (value == null || !included.Contains(value)))
                            return false;
                        return value == null || !excluded.Contains(value);
                    };
                return evt =>
                {
                    var matchedIncluded = false;
                    foreach (var raw in _propertyAccessor.GetValues(evt, path))
                    {
                        var value = raw?.ToString();
                        if (value == null) continue;
                        if (excluded.Contains(value)) return false;
                        if (included.Count > 0 && included.Contains(value)) matchedIncluded = true;
                    }
                    return included.Count == 0 || matchedIncluded;
                };
            }
            case FilterType.DateTimeRange:
            {
                // Границы приходят из TwoWay-биндинга TextBox → это может быть строка ЛИБО DateTime.
                // Приводим ОДИН раз здесь, а не парсим строку на каждом событии.
                var hasMin = TryCoerceDateTime(filter.CurrentMinValue, out var min);
                var hasMax = TryCoerceDateTime(filter.CurrentMaxValue, out var max);
                return evt =>
                {
                    if (_propertyAccessor.GetValue(evt, path) is not DateTime dt)
                        return false;
                    if (hasMin && dt < min) return false;
                    if (hasMax && dt > max) return false;
                    return true;
                };
            }
            case FilterType.NumericRange:
            {
                // Границы приходят из TwoWay-биндинга TextBox → могут быть строкой; состояние
                // дескриптора могло быть перезаписано значением другого типа. Коэрсим лениво
                // к типу ПЕРВОГО ЗНАЧЕНИЯ (данные гомогенны по полю), а не к типу MinValue:
                // несовпадение типов деградирует в «граница не задана», но не роняет конвейер
                // (int.CompareTo(long) → "Object must be of type Int32", прод-лог 2026-12-17).
                var rawMin = filter.CurrentMinValue;
                var rawMax = filter.CurrentMaxValue;
                IComparable? min = null;
                IComparable? max = null;
                var boundsReady = false;

                void CoerceOnce(IComparable sample)
                {
                    if (boundsReady) return;
                    min = CoerceComparable(rawMin, sample.GetType());
                    max = CoerceComparable(rawMax, sample.GetType());
                    boundsReady = true;
                }

                if (!IsCollectionPath(path))
                    return evt =>
                    {
                        if (_propertyAccessor.GetValue(evt, path) is not IComparable value)
                            return false;
                        CoerceOnce(value);
                        if (min != null && value.CompareTo(min) < 0) return false;
                        if (max != null && value.CompareTo(max) > 0) return false;
                        return true;
                    };
                // Путь коллекции: «совпал любой элемент» — как в enum/string/text-ветках выше
                // (GetValue вернул бы только первую строку таблицы).
                return evt => _propertyAccessor.GetValues(evt, path).Any(raw =>
                {
                    if (raw is not IComparable value)
                        return false;
                    CoerceOnce(value);
                    if (min != null && value.CompareTo(min) < 0) return false;
                    if (max != null && value.CompareTo(max) > 0) return false;
                    return true;
                });
            }
            case FilterType.TextSearch:
            {
                var query = filter.SearchText;
                if (string.IsNullOrWhiteSpace(query))
                    return static _ => true;
                if (!IsCollectionPath(path))
                    return evt =>
                    {
                        var value = _propertyAccessor.GetValue(evt, path)?.ToString();
                        return value != null && value.Contains(query, StringComparison.OrdinalIgnoreCase);
                    };
                return evt => _propertyAccessor.GetValues(evt, path)
                    .Any(v => v?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
            }
            default:
                return filter.FilterPredicate;
        }
    }

    /// <summary>
    /// Приводит границу числового диапазона к типу поля. Граница может прийти СТРОКОЙ из
    /// TwoWay-биндинга TextBox — тогда <c>value.CompareTo(bound)</c> бросил бы ArgumentException
    /// (напр. <c>int.CompareTo("100")</c>). Непарсимая граница → <c>null</c> (трактуем как «не задана»),
    /// чтобы один кривой ввод не ронял весь конвейер фильтров.
    /// </summary>
    private static IComparable? CoerceComparable(object? bound, Type? targetType)
    {
        if (bound is null || targetType is null)
            return null;
        if (bound.GetType() == targetType)
            return bound as IComparable;
        try
        {
            return Convert.ChangeType(bound, targetType, CultureInfo.CurrentCulture) as IComparable;
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Компаратор ключей мультиселекта: для строкового фильтра — OrdinalIgnoreCase (как при создании
    /// фильтра и в предикате), для остальных (enum) — по умолчанию (<c>null</c>).
    /// </summary>
    private static IEqualityComparer<object>? MultiSelectComparer(FilterType type) =>
        type == FilterType.StringMultiSelect ? ObjectOrdinalIgnoreCaseComparer.Instance : null;

    /// <summary>Сравнивает object-ключи как OrdinalIgnoreCase для строк (для остальных типов — по умолчанию).</summary>
    private sealed class ObjectOrdinalIgnoreCaseComparer : IEqualityComparer<object>
    {
        public static readonly ObjectOrdinalIgnoreCaseComparer Instance = new();

        public new bool Equals(object? x, object? y) =>
            x is string sx && y is string sy
                ? string.Equals(sx, sy, StringComparison.OrdinalIgnoreCase)
                : object.Equals(x, y);

        public int GetHashCode(object obj) =>
            obj is string s ? StringComparer.OrdinalIgnoreCase.GetHashCode(s) : obj.GetHashCode();
    }

    /// <summary>Приводит границу диапазона (DateTime, либо строка из TextBox) к <see cref="DateTime"/>.</summary>
    private static bool TryCoerceDateTime(object? boxed, out DateTime result)
    {
        switch (boxed)
        {
            case DateTime dt:
                result = dt;
                return true;
            case null:
                result = default;
                return false;
            default:
                // Явная культура (та же, что рендерит TextBox) — чтобы парсинг не зависел от культуры
                // потока; непарсимое → false (граница не применяется, без падения конвейера).
                return DateTime.TryParse(boxed.ToString(), CultureInfo.CurrentCulture, DateTimeStyles.None, out result);
        }
    }

    public FilterDescriptor CreateConfigurableClone(FilterDescriptor source)
    {
        var clone = new FilterDescriptor(
            source.Id,
            source.DisplayName,
            source.FilterType,
            source.PropertyPath,
            _ => true,
            source.Category,
            source.DisplayOrder)
        {
            MinValue = source.MinValue,
            MaxValue = source.MaxValue,
            CurrentMinValue = source.MinValue,
            CurrentMaxValue = source.MaxValue,
            SearchText = source.SearchText
        };

        foreach (var value in source.AvailableValues)
            clone.AvailableValues.Add(new FilterValueItem(value.Value, value.DisplayName, value.Count));

        clone.InitializeFilteredValues();

        // Предикат привязан к состоянию КОПИИ — та же логика, что у живых фильтров главной формы.
        switch (clone.FilterType)
        {
            case FilterType.EnumMultiSelect:
                clone.UpdatePredicate(evt => CheckEnumFilter(evt, clone.PropertyPath, clone.AvailableValues));
                break;

            case FilterType.StringMultiSelect:
                clone.UpdatePredicate(evt => CheckStringFilter(evt, clone.PropertyPath, clone.AvailableValues));
                break;

            case FilterType.NumericRange:
                clone.UpdatePredicate(evt =>
                {
                    // Путь коллекции — «совпал любой элемент» (та же семантика, что у живого фильтра
                    // и CompilePredicate); GetValue вернул бы только первую строку перф-таблицы.
                    return _propertyAccessor.GetValues(evt, clone.PropertyPath).Any(raw =>
                    {
                        if (raw is not IComparable value)
                            return false;

                        // Границы могут быть строкой из TextBox — приводим к типу значения, чтобы CompareTo не бросал.
                        var min = CoerceComparable(clone.CurrentMinValue, value.GetType());
                        var max = CoerceComparable(clone.CurrentMaxValue, value.GetType());

                        if (min != null && value.CompareTo(min) < 0)
                            return false;

                        if (max != null && value.CompareTo(max) > 0)
                            return false;

                        return true;
                    });
                });
                break;

            case FilterType.DateTimeRange:
                clone.UpdatePredicate(evt =>
                {
                    if (_propertyAccessor.GetValue(evt, clone.PropertyPath) is not DateTime dateTime)
                        return false;

                    if (DateTime.TryParse(clone.CurrentMinValue?.ToString(), out var min) && dateTime < min)
                        return false;

                    if (DateTime.TryParse(clone.CurrentMaxValue?.ToString(), out var max) && dateTime > max)
                        return false;

                    return true;
                });
                break;

            case FilterType.TextSearch:
                clone.UpdatePredicate(evt => CheckTextSearchFilter(evt, clone));
                break;
        }

        return clone;
    }

    private FilterDescriptor? CreateFieldFilter(DiscoveredField field, List<EventBase> events)
    {
        var filterId = _propertyAccessor.ToFilterId(field.PropertyPath);

        // Auto (явный или дефолт атрибута) — «автоматическое определение по типу свойства»:
        // резолвим по CLR-типу (карта в Enums/README.md §2), а не проваливаемся в _ => null,
        // из-за чего поле молча исчезало из секции фильтров. null (нет атрибута) сюда не доходит —
        // ветка оставлена как страховка.
        var filterType = field.FilterType is null or FilterType.Auto
            ? DetermineFilterType(field.PropertyType)
            : field.FilterType.Value;

        return filterType switch
        {
            FilterType.EnumMultiSelect => CreateEnumFilter(filterId, field, events),
            FilterType.StringMultiSelect => CreateStringFilter(filterId, field, events),
            FilterType.NumericRange => CreateNumericRangeFilter(filterId, field, events),
            FilterType.DateTimeRange => CreateDateTimeRangeFilter(filterId, field, events),
            // Boolean переиспользует путь мультиселекта: две галки (True/False). Дескриптор помечается
            // EnumMultiSelect, поэтому UpdateFilterValues и CreateConfigurableClone подхватывают его без
            // отдельных веток. Отдельный контрол-переключатель — при желании, отдельным заходом.
            FilterType.Boolean => CreateEnumFilter(filterId, field, events),
            FilterType.TextSearch => CreateTextSearchFilter(filterId, field),
            _ => null
        };
    }

    // Карта резолва Auto — Enums/README.md §2 в парсере; расширять в паре с таблицей
    // и тестами FilterTypeAutoResolutionTests.
    private FilterType DetermineFilterType(Type propertyType)
    {
        var underlyingType = Nullable.GetUnderlyingType(propertyType) ?? propertyType;

        if (underlyingType.IsEnum)
            return FilterType.EnumMultiSelect;

        if (underlyingType == typeof(string))
            return FilterType.StringMultiSelect;

        if (underlyingType == typeof(DateTime))
            return FilterType.DateTimeRange;

        if (underlyingType == typeof(bool))
            return FilterType.Boolean;

        if (IsNumericType(underlyingType))
            return FilterType.NumericRange;

        return FilterType.TextSearch;
    }

    private static bool IsNumericType(Type type)
    {
        return type == typeof(int) || type == typeof(long) ||
               type == typeof(decimal) || type == typeof(double) ||
               type == typeof(float) || type == typeof(short) ||
               type == typeof(byte) ||
               // Беззнаковые тоже числа: без этой строки uint/ulong/ushort/sbyte падают в
               // фолбэк TextSearch и «12» матчится подстрокой в 112 (CoerceComparable
               // понимает их через IConvertible, поэтому range работает).
               type == typeof(uint) || type == typeof(ulong) ||
               type == typeof(ushort) || type == typeof(sbyte);
    }

    #region Create Filters

    private FilterDescriptor CreateEnumFilter(string id, DiscoveredField field, List<EventBase> events)
    {
        var valueCounts = new Dictionary<object, int>();
        var isCollection = IsCollectionPath(field.PropertyPath);

        foreach (var evt in events)
        foreach (var value in EnumerateValues(evt, field.PropertyPath, isCollection))
        {
            valueCounts.TryGetValue(value!, out var count);
            valueCounts[value!] = count + 1;
        }

        var availableValues = new ObservableCollection<FilterValueItem>();
        foreach (var (value, count) in valueCounts.OrderBy(kv => kv.Key.ToString()))
        {
            var displayName = GetEnumDisplayName(value);
            availableValues.Add(new FilterValueItem(value, displayName, count));
        }

        var descriptor = new FilterDescriptor(
            id,
            field.DisplayName,
            FilterType.EnumMultiSelect,
            field.PropertyPath,
            evt => CheckEnumFilter(evt, field.PropertyPath, availableValues),
            field.Category,
            field.FilterDisplayOrder);

        foreach (var item in availableValues)
            descriptor.AvailableValues.Add(item);

        descriptor.InitializeFilteredValues();

        return descriptor;
    }
    
    private FilterDescriptor CreateStringFilter(string id, DiscoveredField field, List<EventBase> events)
    {
        var valueCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var isCollection = IsCollectionPath(field.PropertyPath);

        foreach (var evt in events)
        foreach (var raw in EnumerateValues(evt, field.PropertyPath, isCollection))
        {
            var value = raw?.ToString();
            if (!string.IsNullOrWhiteSpace(value))
            {
                valueCounts.TryGetValue(value, out var count);
                valueCounts[value] = count + 1;
            }
        }

        var availableValues = new ObservableCollection<FilterValueItem>();
        foreach (var (value, count) in valueCounts.OrderByDescending(kv => kv.Value).Take(100))
        {
            availableValues.Add(new FilterValueItem(value, value, count));
        }

        var descriptor = new FilterDescriptor(
            id,
            field.DisplayName,
            FilterType.StringMultiSelect,
            field.PropertyPath,
            evt => CheckStringFilter(evt, field.PropertyPath, availableValues),
            field.Category,
            field.FilterDisplayOrder);

        foreach (var item in availableValues)
            descriptor.AvailableValues.Add(item);

        descriptor.InitializeFilteredValues();
        
        return descriptor;
    }

    private FilterDescriptor CreateNumericRangeFilter(string id, DiscoveredField field, List<EventBase> events)
    {
        // Путь коллекции ("X[].Y") — значения ВСЕХ элементов: границы дескриптора и предикат
        // работают по семантике «совпал любой элемент», как enum/string-фильтры. GetValue вернул
        // бы только первую строку (min/max занижены, «Backout >= 1» не ловил бы вторую таблицу).
        // Скалярный путь даёт 0/1 значение — поведение прежнее.
        var isCollection = IsCollectionPath(field.PropertyPath);
        var values = new List<IComparable>();
        foreach (var evt in events)
        foreach (var raw in EnumerateValues(evt, field.PropertyPath, isCollection))
            if (raw is IComparable value)
                values.Add(value);

        if (values.Count == 0)
            return null!;

        var min = values.Min();
        var max = values.Max();

        var descriptor = new FilterDescriptor(
            id,
            field.DisplayName,
            FilterType.NumericRange,
            field.PropertyPath,
            evt => true,
            field.Category,
            field.FilterDisplayOrder)
        {
            MinValue = min,
            MaxValue = max,
            CurrentMinValue = min,
            CurrentMaxValue = max
        };

        descriptor.UpdatePredicate(evt =>
        {
            // Любой элемент в диапазоне → событие остаётся (для скалярного пути — то же самое,
            // просто 0/1 значение). Элементы вне диапазона пропускаются, не отсекают событие:
            // «у таблицы T1 Backout 0, у T2 5» при фильтре «>= 1» должно остаться.
            foreach (var raw in EnumerateValues(evt, descriptor.PropertyPath, isCollection))
            {
                if (raw is not IComparable value)
                    continue;

                // Границы могут быть строкой из TextBox — приводим к типу значения, чтобы CompareTo не бросал.
                var currentMin = CoerceComparable(descriptor.CurrentMinValue, value.GetType());
                var currentMax = CoerceComparable(descriptor.CurrentMaxValue, value.GetType());

                if (currentMin != null && value.CompareTo(currentMin) < 0)
                    continue;

                if (currentMax != null && value.CompareTo(currentMax) > 0)
                    continue;

                return true;
            }

            return false;
        });

        return descriptor;
    }

    private FilterDescriptor CreateDateTimeRangeFilter(string id, DiscoveredField field, List<EventBase> events)
    {
        var values = events
            .Select(evt => _propertyAccessor.GetValue(evt, field.PropertyPath))
            .Where(v => v != null)
            .Cast<DateTime>()
            .ToList();

        if (values.Count == 0)
            return null!;

        var min = values.Min();
        var max = values.Max();

        var descriptor = new FilterDescriptor(
            id,
            field.DisplayName,
            FilterType.DateTimeRange,
            field.PropertyPath,
            evt => false,
            field.Category,
            field.FilterDisplayOrder)
        {
            MinValue = min,
            MaxValue = max,
            CurrentMinValue = min,
            CurrentMaxValue = max
        };

        descriptor.UpdatePredicate(evt =>
        {
            var value = _propertyAccessor.GetValue(evt, descriptor.PropertyPath);
            if (value is not DateTime dateTime)
                return false;

            // Граница может быть DateTime либо строкой (TwoWay-биндинг TextBox). Не бросаем на
            // непарсимом значении — просто не ограничиваем по этой границе.
            if (TryCoerceDateTime(descriptor.CurrentMinValue, out var currentMin) && dateTime < currentMin)
                return false;

            if (TryCoerceDateTime(descriptor.CurrentMaxValue, out var currentMax) && dateTime > currentMax)
                return false;

            return true;
        });

        return descriptor;
    }

    // TextSearch: значения не перечисляем (высокая кардинальность — SQL, сообщения ошибок).
    // Предикат читает descriptor.SearchText вживую и матчит по подстроке (Contains).
    private FilterDescriptor CreateTextSearchFilter(string id, DiscoveredField field)
    {
        var descriptor = new FilterDescriptor(
            id,
            field.DisplayName,
            FilterType.TextSearch,
            field.PropertyPath,
            _ => true,
            field.Category,
            field.FilterDisplayOrder);

        descriptor.UpdatePredicate(evt => CheckTextSearchFilter(evt, descriptor));

        return descriptor;
    }

    #endregion

    #region Check Filters

    private bool CheckTextSearchFilter(EventBase evt, FilterDescriptor descriptor)
    {
        var query = descriptor.SearchText;
        if (string.IsNullOrWhiteSpace(query))
            return true; // пустой запрос ничего не отсекает

        // GetValues покрывает и скаляр (0/1 значение), и путь коллекции ("совпал любой элемент").
        return _propertyAccessor.GetValues(evt, descriptor.PropertyPath)
            .Any(v => v?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
    }

    private bool CheckEnumFilter(EventBase evt, string propertyPath, ObservableCollection<FilterValueItem> availableValues)
    {
        var included = availableValues.Where(v => v.IsSelected).Select(v => v.Value).ToHashSet();
        var excluded = availableValues.Where(v => v.IsExcluded).Select(v => v.Value).ToHashSet();

        if (included.Count == 0 && excluded.Count == 0)
            return true;

        var matchedIncluded = false;
        foreach (var value in _propertyAccessor.GetValues(evt, propertyPath))
        {
            if (value == null) continue;
            if (excluded.Contains(value)) return false;        // исключённое значение → скрыть
            if (included.Count > 0 && included.Contains(value)) matchedIncluded = true;
        }

        return included.Count == 0 || matchedIncluded;          // included задан → нужно совпадение
    }

    private bool CheckStringFilter(EventBase evt, string propertyPath, ObservableCollection<FilterValueItem> availableValues)
    {
        var included = availableValues.Where(v => v.IsSelected).Select(v => v.Value.ToString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = availableValues.Where(v => v.IsExcluded).Select(v => v.Value.ToString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (included.Count == 0 && excluded.Count == 0)
            return true;

        var matchedIncluded = false;
        foreach (var raw in _propertyAccessor.GetValues(evt, propertyPath))
        {
            var value = raw?.ToString();
            if (value == null) continue;
            if (excluded.Contains(value)) return false;
            if (included.Count > 0 && included.Contains(value)) matchedIncluded = true;
        }

        return included.Count == 0 || matchedIncluded;
    }

    /// <summary>Путь коллекции — тот, что содержит маркер элемента "[]" (напр. "Errors[].ErrorCode").</summary>
    private static bool IsCollectionPath(string propertyPath) =>
        propertyPath.Contains("[]", StringComparison.Ordinal);

    /// <summary>
    /// Значения поля для события: скалярный путь даёт 0/1 значение, путь коллекции — по значению на
    /// каждый элемент. Флаг <paramref name="isCollection"/> вычисляется один раз снаружи горячего цикла.
    /// </summary>
    private IEnumerable<object?> EnumerateValues(EventBase evt, string propertyPath, bool isCollection)
    {
        if (isCollection)
            return _propertyAccessor.GetValues(evt, propertyPath);

        var value = _propertyAccessor.GetValue(evt, propertyPath);
        return value is null ? Array.Empty<object?>() : new[] { value };
    }

    #endregion

    private string GetEnumDisplayName(object enumValue)
    {
        var type = enumValue.GetType();
        var memberInfo = type.GetMember(enumValue.ToString()!).FirstOrDefault();

        if (memberInfo != null)
        {
            var descAttr = memberInfo.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>();
            if (descAttr != null)
                return descAttr.Description;
        }

        return enumValue.ToString()!;
    }
}