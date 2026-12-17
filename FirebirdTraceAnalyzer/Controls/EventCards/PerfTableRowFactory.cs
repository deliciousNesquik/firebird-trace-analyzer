using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceAnalyzer.Controls.EventCards;

/// <summary>
/// Собирает презентационные строки блока из модели парсера. Пустые входы (нет таблицы,
/// нет Items, пустой список) дают пустой набор — блок тогда вообще не рендерится.
/// </summary>
public static class PerfTableRowFactory
{
    public static IReadOnlyList<PerfTableRow> FromPerformanceTable(PerformanceTable? table)
    {
        var items = table?.Items;
        if (items is null || items.Count == 0)
            return [];

        var rows = new List<PerfTableRow>(items.Count);
        foreach (var item in items)
        {
            rows.Add(new PerfTableRow(
                item.TableName,
                item.NaturalCount,
                item.IndexCount,
                item.UpdateCount,
                item.InsertCount,
                item.DeleteCount,
                item.BackoutCount,
                item.PurgeCount,
                item.ExpungeCount));
        }

        return rows;
    }
}
