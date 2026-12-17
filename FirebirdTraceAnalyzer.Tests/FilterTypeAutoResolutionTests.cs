using FirebirdTraceAnalyzer.Services;
using FirebirdTraceAnalyzer.Services.EventProperties;
using FirebirdTraceAnalyzer.Services.Filtering;
using FirebirdTraceParser.Attributes;
using FirebirdTraceParser.Enums;
using FirebirdTraceParser.Models.Enums;
using FirebirdTraceParser.Models.Events;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Контракт FilterType.Auto: «автоматическое определение по типу свойства» — карта резолва
/// CLR-тип → фильтр (см. Enums/README.md §2). Раньше Auto проваливался в _ => null в
/// CreateFieldFilter и поле МОЛЧА исчезало из секции фильтров (воспроизведено на PerformanceInfo:
/// явный NumericRange → Auto — секция пропала). Auto — и явный, и дефолт атрибута — обязан
/// резолвиться, а не терять поле.
///
/// Данные в событиях обязаны быть непустыми: range-фильтр строится только если в видимом наборе
/// есть хотя бы одно non-null значение (иначе CreateNumericRangeFilter возвращает null) — это
/// существующий data-dependent контракт, пинится отдельным тестом ниже.
///
/// Что Auto НЕ делает (гид, Enums/README.md): статусные int-коды (ErrorCode) и
/// идентификаторы/порты/PID ставят явный EnumMultiSelect/StringMultiSelect; длинные тексты
/// (SQL) — явный TextSearch; кардинальность Auto не учитывает (тип фильтра обязан быть
/// детерминированным от файла к файлу).
/// </summary>
public sealed class FilterTypeAutoResolutionTests
{
    private enum TestKind { Plan, Run, Done }

    private sealed class AutoEvent : EventBase
    {
        [FilterableField("Duration", Category = "Test", FilterType = FilterType.Auto)]
        public long? DurationMs { get; init; }

        [FilterableField("Label", Category = "Test", FilterType = FilterType.Auto)]
        public string? Label { get; init; }

        [FilterableField("Flag", Category = "Test", FilterType = FilterType.Auto)]
        public bool? Flag { get; init; }

        [FilterableField("Ratio", Category = "Test", FilterType = FilterType.Auto)]
        public decimal Ratio { get; init; }

        [FilterableField("Unsigned", Category = "Test", FilterType = FilterType.Auto)]
        public uint UnsignedCount { get; init; }

        [FilterableField("When", Category = "Test", FilterType = FilterType.Auto)]
        public DateTime When { get; init; }

        [FilterableField("Kind", Category = "Test", FilterType = FilterType.Auto)]
        public TestKind Kind { get; init; }

        [FilterableField("External Id", Category = "Test", FilterType = FilterType.Auto)]
        public Guid ExternalId { get; init; }

        [FilterableField("Count", Category = "Test")] // дефолт атрибута = Auto
        public int Count { get; init; }
    }

    private static EventBase Evt(
        long? durationMs = 10,
        string? label = "alpha",
        bool? flag = true,
        uint unsigned = 5) => new AutoEvent
    {
        Timestamp = new DateTime(2026, 12, 17, 10, 0, 0),
        TraceId = 1,
        HexTraceId = "0x01",
        EventType = EventType.TraceInit,
        DurationMs = durationMs,
        Label = label,
        Flag = flag,
        Ratio = 0.5m,
        UnsignedCount = unsigned,
        When = new DateTime(2026, 12, 17, 11, 0, 0),
        Kind = TestKind.Run,
        ExternalId = Guid.NewGuid(),
        Count = 7
    };

    private static FilterDescriptor? Find(IReadOnlyList<FilterDescriptor> filters, string path) =>
        filters.FirstOrDefault(f => f.PropertyPath == path);

    [Fact]
    public void AutoOnNullableLong_ResolvesToNumericRange()
    {
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(), Evt(90)]), "DurationMs");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.NumericRange, descriptor!.FilterType);
        Assert.Equal(10L, descriptor.MinValue); // границы вычислены из данных, не пустышка
    }

    [Fact]
    public void AutoNullableWithNoData_RangeNotBuilt()
    {
        // Пин существующего контракта (верен и до, и после фикса): нет ни одного non-null
        // значения в наборе — range-фильтра нет. Защита от «улучшения» строить пустой диапазон.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(durationMs: null)]), "DurationMs");

        Assert.Null(descriptor);
    }

    [Fact]
    public void AutoOnString_ResolvesToStringMultiSelect_WithScannedValues()
    {
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(), Evt(label: "beta")]), "Label");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.StringMultiSelect, descriptor!.FilterType);
        Assert.Equal(2, descriptor.AvailableValues.Count);
        Assert.Contains(descriptor.AvailableValues, v => v.Value as string == "alpha");
        Assert.Contains(descriptor.AvailableValues, v => v.Value as string == "beta");
    }

    [Fact]
    public void AutoOnBool_CreatesMultiSelectWithBothOptions()
    {
        // Boolean переиспользует путь мультиселекта (дескриптор помечается EnumMultiSelect,
        // значения True/False) — пинимаем содержимое, а не только факт появления.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(), Evt(flag: false)]), "Flag");

        Assert.NotNull(descriptor);
        Assert.Equal(2, descriptor!.AvailableValues.Count);
    }

    [Fact]
    public void AutoOnDecimal_ResolvesToNumericRange()
    {
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt()]), "Ratio");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.NumericRange, descriptor!.FilterType);
    }

    [Fact]
    public void AutoOnUnsigned_ResolvesToNumericRange()
    {
        // uint/ulong/ushort/sbyte — числа: без строки в IsNumericType они падают в фолбэк
        // TextSearch и «12» матчится подстрокой в 112.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(), Evt(unsigned: 7)]), "UnsignedCount");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.NumericRange, descriptor!.FilterType);
        Assert.Equal(5u, descriptor.MinValue);
    }

    [Fact]
    public void AutoOnDateTime_ResolvesToDateTimeRange()
    {
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt()]), "When");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.DateTimeRange, descriptor!.FilterType);
    }

    [Fact]
    public void AutoOnEnum_ResolvesToEnumMultiSelect()
    {
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt()]), "Kind");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.EnumMultiSelect, descriptor!.FilterType);
    }

    [Fact]
    public void AutoOnUnknownType_Guid_ResolvesToTextSearchFallback()
    {
        // Тип вне карты (Guid) — безопасный фолбэк TextSearch, поле не теряется.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt()]), "ExternalId");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.TextSearch, descriptor!.FilterType);
    }

    [Fact]
    public void AttributeDefault_Auto_ResolvesByPropertyType()
    {
        // Дефолт атрибута — Auto: аннотация без явного типа не должна молча терять поле.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());

        var descriptor = Find(svc.GetAvailableFilters([Evt(), Evt(unsigned: 7)]), "Count");

        Assert.NotNull(descriptor);
        Assert.Equal(FilterType.NumericRange, descriptor!.FilterType);
        Assert.Equal(7, descriptor.MinValue);
    }
}
