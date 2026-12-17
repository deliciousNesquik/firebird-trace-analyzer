namespace FirebirdTraceAnalyzer.Controls.EventCards;

/// <summary>Колонки таблицы производительности; порядок enum'а = порядок колонок в сетке.</summary>
public enum PerfTableColumn
{
    TableName,
    Natural,
    Index,
    Update,
    Insert,
    Delete,
    Backout,
    Purge,
    Expunge
}

/// <summary>Строка таблицы производительности — презентационный снимок счётчиков одной таблицы.</summary>
public sealed record PerfTableRow(
    string TableName,
    int Natural,
    int Index,
    int Update,
    int Insert,
    int Delete,
    int Backout,
    int Purge,
    int Expunge);

/// <summary>Критерий сортировки: колонка и направление.</summary>
public readonly record struct PerfTableSortCriterion(PerfTableColumn Column, bool Descending);
