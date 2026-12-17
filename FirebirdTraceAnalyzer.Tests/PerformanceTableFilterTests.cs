using FirebirdTraceAnalyzer.Services;
using FirebirdTraceAnalyzer.Services.EventProperties;
using FirebirdTraceAnalyzer.Services.Filtering;
using FirebirdTraceParser.Attributes;
using FirebirdTraceParser.Enums;
using FirebirdTraceParser.Models.Enums;
using FirebirdTraceParser.Models.Events;
using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Фильтрация по полям перф-таблицы (PerformanceTableItem): пути вида
/// PerformanceTable.Items[].BackoutCount — коллекция parser-моделей, семантика
/// «совпал любой элемент» (как Errors[].ErrorCode).
///
/// Пины двух контрактов, без которых аннотации дают неверный фильтр:
/// 1. Границы range-фильтра считаются по ВСЕМ элементам всех событий (не по первой строке
///    таблицы — иначе min/max занижены до первого скана значений).
/// 2. Предикат range-фильтра — any-element: событие остаётся, если ХОТЬ У ОДНОЙ таблицы
///    значение в диапазоне. GetValue на []-пути возвращает первый элемент — для предиката
///    это неверная семантика.
/// </summary>
public sealed class PerformanceTableFilterTests
{
    private static EventBase Finish(params (string table, int backout)[] rows) => new StatementFinishEvent
    {
        Timestamp = new DateTime(2026, 12, 17, 10, 0, 0),
        TraceId = 1,
        HexTraceId = "0x01",
        EventType = EventType.ExecuteStatementFinish,
        Attachment = new AttachmentInfo
        {
            DatabasePath = "/db.fdb", AttachmentId = 1, User = "SYSDBA",
            Role = "RDB$ADMIN", Charset = "UTF8", Protocol = "TCPv4",
            Address = "localhost", Port = 3050
        },
        Transaction = null,
        StatementId = 1,
        Sql = "select 1 from RDB$DATABASE",
        Parameters = Array.Empty<SqlParameters>(),
        Performance = new PerformanceInfo
            { ExecuteMs = 1, FetchCount = 0, ReadCount = 0, WriteCount = 0, MarkCount = 0 },
        PerformanceTable = new PerformanceTable
        {
            Items = rows.Select(r => new PerformanceTableItem
            {
                TableName = r.table, NaturalCount = 0, IndexCount = 0,
                UpdateCount = 0, InsertCount = 0, DeleteCount = 0,
                BackoutCount = r.backout, PurgeCount = 0, ExpungeCount = 0
            }).ToList()
        }
    };

    private static FilterDescriptor? Find(IReadOnlyList<FilterDescriptor> filters, string path) =>
        filters.FirstOrDefault(f => f.PropertyPath == path);

    // — Цикл 1: аннотации на PerformanceTableItem открывают поля перф-таблицы в панели фильтров —

    [Fact]
    public void TableItemCounts_AreDiscoverableAsNumericRangeFilters()
    {
        var fields = new FieldDiscoveryService().GetFieldsForType(typeof(StatementFinishEvent));

        var backout = fields.FirstOrDefault(f => f.PropertyPath == "PerformanceTable.Items[].BackoutCount");
        var purge = fields.FirstOrDefault(f => f.PropertyPath == "PerformanceTable.Items[].PurgeCount");

        Assert.NotNull(backout);
        Assert.True(backout!.IsFilterable);
        Assert.Equal(FilterType.NumericRange, backout.FilterType);

        Assert.NotNull(purge);
        Assert.True(purge!.IsFilterable);
        Assert.Equal(FilterType.NumericRange, purge.FilterType);
    }

    [Fact]
    public void TableItemName_IsDiscoverableAsStringMultiSelectFilter()
    {
        var fields = new FieldDiscoveryService().GetFieldsForType(typeof(StatementFinishEvent));

        var tableName = fields.FirstOrDefault(f => f.PropertyPath == "PerformanceTable.Items[].TableName");

        Assert.NotNull(tableName);
        Assert.True(tableName!.IsFilterable);
        Assert.Equal(FilterType.StringMultiSelect, tableName.FilterType);
    }

    // — Цикл 2: any-element семантика range-фильтра на путях коллекции —

    [Fact]
    public void NumericRangeOnCollection_InitialBoundsOverAllElements()
    {
        // События: A — таблицы с Backout {0, 5}, B — {2}. Границы дескриптора обязаны
        // покрыть ВСЕ элементы (0..5), а не только первую строку каждой таблицы (0..2).
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var filters = svc.GetAvailableFilters([Finish(("T1", 0), ("T2", 5)), Finish(("T1", 2))]);

        var descriptor = Find(filters, "PerformanceTable.Items[].BackoutCount");

        Assert.NotNull(descriptor);
        Assert.Equal(0, Assert.IsType<int>(descriptor!.MinValue));
        Assert.Equal(5, Assert.IsType<int>(descriptor.MaxValue));
    }

    [Fact]
    public void NumericRangeOnCollection_AnyElementInRangeKeepsEvent()
    {
        // Фильтр Backout >= 1: событие A ({0, 5}) остаётся — у второй таблицы 5 в диапазоне;
        // B ({0}) и событие без перф-таблицы — отбрасываются.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var withBackout = Finish(("T1", 0), ("T2", 5));
        var without = Finish(("T1", 0));
        var noTable = new StatementFinishEvent
        {
            Timestamp = new DateTime(2026, 12, 17, 10, 0, 0),
            TraceId = 1, HexTraceId = "0x01", EventType = EventType.ExecuteStatementFinish,
            Attachment = new AttachmentInfo
            {
                DatabasePath = "/db.fdb", AttachmentId = 1, User = "SYSDBA",
                Role = "RDB$ADMIN", Charset = "UTF8", Protocol = "TCPv4",
                Address = "localhost", Port = 3050
            },
            Transaction = null,
            StatementId = 2,
            Sql = "select 2 from RDB$DATABASE",
            Parameters = Array.Empty<SqlParameters>(),
            Performance = new PerformanceInfo
                { ExecuteMs = 1, FetchCount = 0, ReadCount = 0, WriteCount = 0, MarkCount = 0 },
            PerformanceTable = null
        };

        var filters = svc.GetAvailableFilters([withBackout, without, noTable]);
        var descriptor = Find(filters, "PerformanceTable.Items[].BackoutCount");
        Assert.NotNull(descriptor);

        descriptor!.IsActive = true;
        descriptor.CurrentMinValue = 1;

        var result = svc.ApplyFilters([withBackout, without, noTable], [descriptor]).ToList();

        var kept = Assert.Single(result);
        Assert.Same(withBackout, kept);
    }

    [Fact]
    public void ConfigurableClone_NumericRangeOnCollection_AnyElementInRange()
    {
        // Клон для дизайнера отчётов несёт СОБСТВЕННЫЙ предикат (CreateConfigurableClone) —
        // он обязан повторять any-element семантику, а не проверять первую строку таблицы.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var withBackout = Finish(("T1", 0), ("T2", 5));
        var without = Finish(("T1", 0));

        var source = Find(svc.GetAvailableFilters([withBackout, without]), "PerformanceTable.Items[].BackoutCount");
        Assert.NotNull(source);

        var clone = svc.CreateConfigurableClone(source!);
        clone.CurrentMinValue = 1;

        Assert.True(clone.FilterPredicate(withBackout)); // у T2 Backout 5 — в диапазоне
        Assert.False(clone.FilterPredicate(without));    // только 0 — вне диапазона
    }

    [Fact]
    public void NumericRangeOnCollection_StringBoundsFromTextBox_DoesNotThrow()
    {
        // Точный UI-сценарий: From/To приходят из TwoWay-биндинга TextBox СТРОКАМИ ("15"/"20"),
        // MinValue/MaxValue — int из скана. ApplyFilters обязан коэрсить границы, а не бросать
        // ArgumentException "Object must be of type Int32" (int.CompareTo("15")).
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var withBackout = Finish(("T1", 15), ("T2", 3));
        var without = Finish(("T1", 0));

        var descriptor = Find(svc.GetAvailableFilters([withBackout, without]), "PerformanceTable.Items[].BackoutCount");
        Assert.NotNull(descriptor);

        descriptor!.IsActive = true;
        descriptor.CurrentMinValue = "15"; // строка из TextBox, не int
        descriptor.CurrentMaxValue = "20";

        var result = svc.ApplyFilters([withBackout, without], [descriptor]).ToList();

        var kept = Assert.Single(result);
        Assert.Same(withBackout, kept);
    }

    [Fact]
    public void FullPipeline_TwoApplies_StringBounds_NoCrash()
    {
        // Точный сценарий владельца: применение 1 — Type=EXECUTE_STATEMENT_FINISH на мешанне,
        // регенерация фильтров на отфильтрованном списке + скан/применение значений,
        // применение 2 — Backouts со СТРОКОВЫМИ границами "15"/"20" из TextBox.
        // Раньше здесь падало: ArgumentException "Object must be of type Int32" (CompilePredicate:320).
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var all = new EventBase[]
        {
            Init(), Finish(("T1", 0), ("T2", 20)), Finish(("T3", 5)), Finish(("T4", 15))
        };

        // Применение 1: Type
        var snapA = svc.GetAvailableFilters(all);
        var typeFilter = snapA.First(f => f.PropertyPath == "EventType");
        typeFilter.IsActive = true;
        typeFilter.AvailableValues
            .First(v => v.Value is EventType et && et == EventType.ExecuteStatementFinish)
            .IsSelected = true;

        var filtered = svc.ApplyFilters(all, snapA).ToList();
        Assert.Equal(3, filtered.Count); // 3 финиша, Init отсеян

        // Регенерация + скан + применение значений (как в хвосте пайплайна)
        var snapB = svc.GetAvailableFilters(filtered);
        svc.ApplyFilterValues(snapB, svc.ScanFilterValues(filtered, snapB));

        // Применение 2: Backouts, границы — строки из TextBox
        var backouts = snapB.First(f => f.PropertyPath == "PerformanceTable.Items[].BackoutCount");
        backouts.IsActive = true;
        backouts.CurrentMinValue = "15"; // string, не int — как даёт TwoWay TextBox
        backouts.CurrentMaxValue = "20";

        var exception = Record.Exception(() => svc.ApplyFilters(filtered, snapB).ToList());

        Assert.Null(exception);
    }

    private static EventBase Init() => new TraceInitEvent
    {
        Timestamp = new DateTime(2026, 12, 17, 10, 0, 0),
        TraceId = 1, HexTraceId = "0x01", EventType = EventType.TraceInit,
        Session = new TraceSessionInfo { SessionId = 100 }
    };

    [Fact]
    public void NumericRangeOnCollection_BoundTypeMismatch_DoesNotCrash()
    {
        // Репродукция продового крэша "Object must be of type Int32" (CompilePredicate:320):
        // состояние дескриптора, где MinValue и CurrentMinValue — ОДИН НЕ-int тип (fast-path
        // CoerceComparable вернул границу как есть, и int.CompareTo(long) бросил). Приложение
        // попало в это состояние между применениями фильтров; источник перезаписи не установлен,
        // поэтому шов обязан быть устойчивым к ЛЮБОМУ типу границ: коэрс к типу элемента.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var kept = Finish(("T1", 15), ("T2", 3));
        var dropped = Finish(("T1", 0));

        var descriptor = Find(svc.GetAvailableFilters([kept, dropped]), "PerformanceTable.Items[].BackoutCount");
        Assert.NotNull(descriptor);

        descriptor!.IsActive = true;
        descriptor.MinValue = 15L;        // чужой тип (long вместо int данных)
        descriptor.MaxValue = 20L;
        descriptor.CurrentMinValue = 15L; // тот же тип → fast-path CoerceComparable
        descriptor.CurrentMaxValue = 20L;

        var filters = new[] { descriptor };
        var ex = Record.Exception(() => svc.ApplyFilters(new EventBase[] { kept, dropped }, filters).ToList());

        Assert.Null(ex);
        // Не просто «не упало»: long-граница коэрсится к int элемента, фильтр работает.
        var result = svc.ApplyFilters(new EventBase[] { kept, dropped }, filters).ToList();
        var keptEvent = Assert.Single(result);
        Assert.Same(kept, keptEvent);
    }

    [Fact]
    public void TableNameOnCollection_AnyElementMatchesSelection()
    {
        // Пин: мультиколект по TableName уже any-element (как Errors[].ErrorCode) —
        // выбор "A" сервисным предикатом оставляет событие с таблицами {A, B} и отбрасывает {C}.
        var svc = new FilteringService(new EventPropertyAccessor(), new FieldDiscoveryService());
        var withA = Finish(("A", 0), ("B", 0));
        var withC = Finish(("C", 0));

        var filters = svc.GetAvailableFilters([withA, withC]);
        var descriptor = Find(filters, "PerformanceTable.Items[].TableName");
        Assert.NotNull(descriptor);

        descriptor!.IsActive = true;
        descriptor.AvailableValues.First(v => (string)v.Value == "A").IsSelected = true;

        var result = svc.ApplyFilters([withA, withC], [descriptor]).ToList();

        var kept = Assert.Single(result);
        Assert.Same(withA, kept);
    }
}
