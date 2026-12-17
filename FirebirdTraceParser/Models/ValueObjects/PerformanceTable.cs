using FirebirdTraceParser.Attributes;
using FirebirdTraceParser.Enums;

namespace FirebirdTraceParser.Models.ValueObjects;

/// <summary>
/// Статистика по одной таблице. Поля открыты для фильтрации: пути вида
/// PerformanceTable.Items[].X (коллекция parser-моделей, семантика «совпал любой элемент»),
/// панель фильтров показывает их, когда все видимые события — с перф-таблицей.
/// </summary>
public sealed record PerformanceTableItem
{
    [FilterableField("Table", Category = "Performance", FilterType = FilterType.StringMultiSelect)]
    public required string TableName { get; init; }

    [FilterableField("Natural Reads", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int NaturalCount { get; init; }

    [FilterableField("Index Reads", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int IndexCount { get; init; }

    [FilterableField("Updates", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int UpdateCount { get; init; }

    [FilterableField("Inserts", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int InsertCount { get; init; }

    [FilterableField("Deletes", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int DeleteCount { get; init; }

    [FilterableField("Backouts", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int BackoutCount { get; init; }

    [FilterableField("Purges", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int PurgeCount { get; init; }

    [FilterableField("Expunges", Category = "Performance", FilterType = FilterType.NumericRange)]
    public required int ExpungeCount { get; init; }
}

/// <summary>
/// Таблица статистики производительности.
/// </summary>
public sealed record PerformanceTable
{
    /// <summary>Список статистик по таблицам</summary>
    public IReadOnlyList<PerformanceTableItem>? Items { get; init; }
}