using FirebirdTraceParser.Attributes;
using FirebirdTraceParser.Enums;
using FirebirdTraceParser.Models.Enums;

namespace FirebirdTraceParser.Models.Events;

/// <summary> Базовая модель события трассировки Firebird. </summary>
public class EventBase
{
    /// <summary>Время события в формате ISO 8601</summary>
    [SortableField("Time", Category = "General", IsDefault = true)]
    [FilterableField("Time", Category = "General", FilterType = FilterType.DateTimeRange)]
    public required DateTime Timestamp { get; init; }
    
    /// <summary>Идентификатор trace‑сессии (decimal)</summary>
    [SortableField("Trace ID", Category = "General")]
    [FilterableField("Trace ID", Category = "General", FilterType =  FilterType.StringMultiSelect)]
    public required int TraceId { get; init; }
    
    /// <summary>Идентификатор trace‑сессии (hexadecimal)</summary>
    [SortableField("Hex Trace ID", Category = "General")]
    [FilterableField("Hex Trace ID", Category = "General", FilterType =  FilterType.StringMultiSelect)]
    public required string HexTraceId { get; init; }
    
    /// <summary>Тип события трассировки</summary>
    [SortableField("Type", Category = "General")]
    [FilterableField("Type", Category = "General", FilterType =  FilterType.EnumMultiSelect)]
    public required EventType EventType { get; init; }

    /// <summary>
    /// Длительность жизненного цикла: для <see cref="Events.TraceFinishEvent"/> — время жизни серверного
    /// процесса в trace‑сессии (null, если его начало не видно в логе), для <see cref="Events.DetachDatabaseEvent"/> —
    /// время жизни подключения (пара может лежать в разных файлах); для остальных событий null.
    /// Производное поле — считается пост-проходом по общему списку всех загруженных файлов
    /// (см. DurationPostProcessor) и не персистится. В миллисекундах (long), чтобы конвертер
    /// отображения принимал int/long — как ExecuteMs.
    /// Объявлено на <see cref="EventBase"/> намеренно: сортировки берутся из ПЕРЕСЕЧЕНИЯ полей всех
    /// типов набора, поэтому общее поле доступно для сортировки и в смешанном логе.
    /// </summary>
    [SortableField("Session / Connection Duration", Category = "General")]
    public long? Duration { get; set; }

    /// <summary>
    /// Происхождение SQL-высказывания (<see cref="StatementKind"/>); null — событие не является
    /// statement (attach/detach, процедура, триггер, ошибка, init/fini). Производное поле — чистая
    /// функция текста Sql, считается лениво (см. StatementEventBase.Kind) и не персистится:
    /// одинаково для событий из парсера и из стора. Пост-проход не нужен — классификация зависит
    /// только от одного события. Объявлено на <see cref="EventBase"/> намеренно: фильтры берутся
    /// из ПЕРЕСЕЧЕНИЯ полей всех типов набора, поэтому фильтр доступен и в смешанном логе.
    /// Семантика фильтра для null — как у любого поля: исключение их не скрывает, включение —
    /// скрывает.
    /// </summary>
    [SortableField("Statement Kind", Category = "Statements")]
    [FilterableField("Statement Kind", Category = "Statements", FilterType = FilterType.EnumMultiSelect)]
    public StatementKind? StatementKind => this is StatementEventBase s ? s.Kind : null;
}