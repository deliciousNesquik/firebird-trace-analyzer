using FirebirdTraceParser.Attributes;
using FirebirdTraceParser.Classification;
using FirebirdTraceParser.Enums;
using FirebirdTraceParser.Models.Enums;
using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceParser.Models.Events;

/// <summary>
/// Базовый класс для событий SQL statement.
/// </summary>
public class StatementEventBase : EventBase
{
    private const sbyte KindNotComputed = -1;
    private sbyte _kind = KindNotComputed;

    public required AttachmentInfo Attachment { get; init; }
    public required TransactionInfo? Transaction { get; init; }

    [SortableField("Statement ID", Category = "Statements")]
    [FilterableField("Statement ID", Category = "Statements", FilterType =  FilterType.StringMultiSelect)]
    public long? StatementId { get; init; }
    [FilterableField("SQL", Category = "Statements", FilterType = FilterType.TextSearch)]
    public required string Sql { get; init; }
    public required IReadOnlyList<SqlParameters> Parameters { get; init; }

    /// <summary>
    /// Классификация <see cref="Sql"/> (наружу отдаётся как <see cref="EventBase.StatementKind"/>).
    /// Считается лениво и мемоизируется: классификация — чистая функция неизменяемого
    /// <see cref="Sql"/>, поэтому одновременный вызов из фонового конвейера фильтров и из UI
    /// безопасен — оба потока запишут одно и то же значение. Без мемоизации нельзя: скан значений
    /// фильтров читает поле у каждого события на каждом прогоне конвейера.
    /// </summary>
    internal StatementKind Kind
    {
        get
        {
            var cached = _kind;
            if (cached == KindNotComputed)
            {
                cached = (sbyte)StatementClassifier.Classify(Sql);
                _kind = cached;
            }

            return (StatementKind)cached;
        }
    }
}

/// <summary>
/// Событие начала выполнения statement.
/// </summary>
public sealed class StatementStartEvent : StatementEventBase;


public sealed class StatementRestartEvent : StatementEventBase
{
    public required int? RestartCount { get; init; } 
}

/// <summary>
/// Событие завершения выполнения statement.
/// </summary>
public sealed class StatementFinishEvent : StatementEventBase
{
    public required PerformanceInfo Performance { get; init; }
    public PerformanceTable? PerformanceTable { get; init; }
}

public sealed class FailedStatementFinishEvent : StatementEventBase
{
    public required PerformanceInfo Performance { get; init; }
    public PerformanceTable? PerformanceTable { get; init; }
}