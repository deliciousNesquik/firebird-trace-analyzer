using FirebirdTraceAnalyzer.Controls.EventCards;
using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Логика блока таблицы производительности на finish-карточках: фабрика строк из модели парсера,
/// движок сортировки (одиночная/множественная, устойчивость к равным ключам) и конечный автомат
/// критериев (клик / ctrl+клик), как в утверждённом мокапе.
/// </summary>
public sealed class PerfTableLogicTests
{
    private static PerformanceTable Table(params PerformanceTableItem[] items) => new() { Items = items };

    private static PerformanceTableItem Item(string name, int nat = 0, int idx = 0, int upd = 0,
        int ins = 0, int del = 0, int back = 0, int purge = 0, int exp = 0) =>
        new()
        {
            TableName = name, NaturalCount = nat, IndexCount = idx, UpdateCount = upd,
            InsertCount = ins, DeleteCount = del, BackoutCount = back, PurgeCount = purge,
            ExpungeCount = exp
        };

    // ---- фабрика строк ----

    [Fact]
    public void FromPerformanceTable_NullTable_ReturnsEmpty()
    {
        Assert.Empty(PerfTableRowFactory.FromPerformanceTable(null));
    }

    [Fact]
    public void FromPerformanceTable_NullItems_ReturnsEmpty()
    {
        Assert.Empty(PerfTableRowFactory.FromPerformanceTable(new PerformanceTable { Items = null }));
    }

    [Fact]
    public void FromPerformanceTable_EmptyItems_ReturnsEmpty()
    {
        Assert.Empty(PerfTableRowFactory.FromPerformanceTable(Table()));
    }

    [Fact]
    public void FromPerformanceTable_MapsAllCounters()
    {
        var rows = PerfTableRowFactory.FromPerformanceTable(Table(
            Item("DOCS", nat: 4, idx: 6128, upd: 7, ins: 8, del: 9, back: 1, purge: 2, exp: 3)));

        var row = Assert.Single(rows);
        Assert.Equal("DOCS", row.TableName);
        Assert.Equal(4, row.Natural);
        Assert.Equal(6128, row.Index);
        Assert.Equal(7, row.Update);
        Assert.Equal(8, row.Insert);
        Assert.Equal(9, row.Delete);
        Assert.Equal(1, row.Backout);
        Assert.Equal(2, row.Purge);
        Assert.Equal(3, row.Expunge);
    }

    // ---- сортировка ----

    private static readonly PerfTableRow[] Sample =
    [
        new("DOCS", 4, 6128, 0, 0, 0, 0, 0, 0),
        new("CLIENTS", 1, 217, 0, 0, 0, 0, 0, 0),
        new("ACCOUNTS", 0, 77, 15, 0, 0, 17, 0, 0),
        new("DOCPAY", 0, 12, 3, 0, 0, 0, 0, 0),
    ];

    private static PerfTableRow Row(string name, params int[] rest) => new(name,
        rest[0], rest[1], rest[2], rest[3], rest[4], rest[5], rest[6], rest[7]);

    [Fact]
    public void Apply_EmptyCriteria_KeepsTraceOrder()
    {
        var sorted = PerfTableSort.Apply(Sample, []);
        Assert.Equal(Sample, sorted);
    }

    [Fact]
    public void Apply_SingleColumnAscending_SortsNumerically()
    {
        var sorted = PerfTableSort.Apply(Sample, [new PerfTableSortCriterion(PerfTableColumn.Index, Descending: false)]);
        Assert.Equal(new[] { "DOCPAY", "ACCOUNTS", "CLIENTS", "DOCS" }, sorted.Select(r => r.TableName));
    }

    [Fact]
    public void Apply_SingleColumnDescending_ReversesOrder()
    {
        var sorted = PerfTableSort.Apply(Sample, [new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true)]);
        Assert.Equal(new[] { "DOCS", "CLIENTS", "ACCOUNTS", "DOCPAY" }, sorted.Select(r => r.TableName));
    }

    [Fact]
    public void Apply_EqualKeys_PreserveTraceOrder()
    {
        // Natural asc: два нуля (ACCOUNTS, DOCPAY) остаются в исходном порядке — сортировка устойчивая.
        var sorted = PerfTableSort.Apply(Sample, [new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: false)]);
        Assert.Equal(new[] { "ACCOUNTS", "DOCPAY", "CLIENTS", "DOCS" }, sorted.Select(r => r.TableName));
    }

    [Fact]
    public void Apply_MultiColumn_PrimaryThenTiebreak()
    {
        var rows = new[]
        {
            Row("B", 5, 10, 0, 0, 0, 0, 0, 0),
            Row("A", 5, 20, 0, 0, 0, 0, 0, 0),
            Row("C", 1, 99, 0, 0, 0, 0, 0, 0),
        };

        var sorted = PerfTableSort.Apply(rows,
        [
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: true),   // 5,5,1
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),     // внутри 5: 20, 10
        ]);

        Assert.Equal(new[] { "A", "B", "C" }, sorted.Select(r => r.TableName));
    }

    [Fact]
    public void Apply_TableNameSortsCaseInsensitively()
    {
        var rows = new[] { Row("docs", 0, 0, 0, 0, 0, 0, 0, 0), Row("CLIENTS", 0, 0, 0, 0, 0, 0, 0, 0), Row("DOCS", 0, 0, 0, 0, 0, 0, 0, 0) };

        var sorted = PerfTableSort.Apply(rows, [new PerfTableSortCriterion(PerfTableColumn.TableName, Descending: false)]);

        // «DOCS» и «docs» при OrdinalIgnoreCase равны — устойчивость сохраняет трейсовый порядок.
        Assert.Equal(new[] { "CLIENTS", "docs", "DOCS" }, sorted.Select(r => r.TableName));
    }

    // ---- конечный автомат критериев (клик / ctrl+клик) ----

    [Fact]
    public void UpdateCriteria_PlainClickOnEmpty_AddsColumnAscending()
    {
        var next = PerfTableSort.UpdateCriteria([], PerfTableColumn.Index, addModifier: false);

        Assert.Equal([new PerfTableSortCriterion(PerfTableColumn.Index, Descending: false)], next);
    }

    [Fact]
    public void UpdateCriteria_PlainClickOnSameSingleColumn_TogglesDirection()
    {
        var current = new[] { new PerfTableSortCriterion(PerfTableColumn.Index, Descending: false) };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Index, addModifier: false);

        Assert.Equal([new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true)], next);
    }

    [Fact]
    public void UpdateCriteria_PlainClickOnOtherColumn_ResetsToSingleNewAscending()
    {
        var current = new[]
        {
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: false),
        };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.TableName, addModifier: false);

        Assert.Equal([new PerfTableSortCriterion(PerfTableColumn.TableName, Descending: false)], next);
    }

    [Fact]
    public void UpdateCriteria_ModifierClickOnNewColumn_AppendsWithPriority()
    {
        var current = new[] { new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true) };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Natural, addModifier: true);

        Assert.Equal(
        [
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: false),
        ], next);
    }

    [Fact]
    public void UpdateCriteria_ModifierClickOnExistingColumn_TogglesDirectionKeepsPriority()
    {
        var current = new[]
        {
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: false),
        };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Natural, addModifier: true);

        Assert.Equal(
        [
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: true),
        ], next);
    }

    [Fact]
    public void UpdateCriteria_DescendingSingle_PlainClick_ClearsToTraceOrder()
    {
        // Третий клик по той же колонке (asc → desc) возвращает исходный порядок трейса.
        var current = new[] { new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true) };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Index, addModifier: false);

        Assert.Empty(next);
    }

    [Fact]
    public void UpdateCriteria_ModifierClickOnDescendingColumn_RemovesItFromMultiSort()
    {
        var current = new[]
        {
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: true),
        };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Natural, addModifier: true);

        Assert.Equal([new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true)], next);
    }

    [Fact]
    public void UpdateCriteria_PlainClickOnColumnInsideMultiSort_ResetsToSingleAscending()
    {
        var current = new[]
        {
            new PerfTableSortCriterion(PerfTableColumn.Index, Descending: true),
            new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: true),
        };

        var next = PerfTableSort.UpdateCriteria(current, PerfTableColumn.Natural, addModifier: false);

        Assert.Equal([new PerfTableSortCriterion(PerfTableColumn.Natural, Descending: false)], next);
    }
}
