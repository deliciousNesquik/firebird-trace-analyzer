using Avalonia;
using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceAnalyzer.Controls.EventCards;

/// <summary>
/// Базовый класс finish-карточек (Statement/Procedure/Trigger + Failed*): все шесть событий
/// могут нести табличную статистику производительности, поэтому свойство блока таблицы живёт здесь.
/// Start/Restart события таблицы не имеют и наследуются напрямую от
/// <see cref="TransactionalEventCardBase"/>; компактные карточки блок не показывают вовсе.
/// </summary>
public abstract class FinishEventCardBase : TransactionalEventCardBase
{
    /// <summary>
    /// Табличная статистика производительности (finish-события). Null или без Items —
    /// блок таблицы на карточке скрыт целиком.
    /// </summary>
    public static readonly StyledProperty<PerformanceTable?> PerformanceTableProperty =
        AvaloniaProperty.Register<FinishEventCardBase, PerformanceTable?>(nameof(PerformanceTable));

    public PerformanceTable? PerformanceTable
    {
        get => GetValue(PerformanceTableProperty);
        set => SetValue(PerformanceTableProperty, value);
    }
}
