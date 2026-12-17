using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using FirebirdTraceParser.Models.ValueObjects;

namespace FirebirdTraceAnalyzer.Controls.EventCards;

/// <summary>
/// Блок таблицы производительности на finish-карточках (Statement/Procedure/Trigger + Failed*).
/// Дизайн утверждён по мокапу: строки и колонки без обводок, разделение — волосяная линия снизу;
/// нули приглушены, ненулевые Backout/Purge/Expunge — янтарные; сортировка кликом по заголовку
/// (Ctrl/Cmd+клик — множественная с приоритетом); лимит высоты — скролл внутри блока, шапка
/// закреплена вне ScrollViewer; сворачиваний нет. Нет данных — блок скрыт целиком.
/// Сортировка — состояние только этого экземпляра (просмотр), никогда не сохраняется.
/// </summary>
[TemplatePart("PART_Header", typeof(Grid))]
[TemplatePart("PART_Scroll", typeof(ScrollViewer))]
[TemplatePart("PART_Rows", typeof(ItemsControl))]
public class PerfTableBlock : TemplatedControl
{
    public static readonly StyledProperty<PerformanceTable?> PerformanceTableProperty =
        AvaloniaProperty.Register<PerfTableBlock, PerformanceTable?>(nameof(PerformanceTable));

    private const int ColumnCount = 9;

    private IReadOnlyList<PerfTableRow> _rows = [];
    private IReadOnlyList<PerfTableSortCriterion> _criteria = [];

    private ItemsControl? _rowsHost;
    private ScrollViewer? _scroll;
    private readonly List<Border> _subscribedCells = [];
    private readonly TextBlock?[] _arrows = new TextBlock[ColumnCount];
    private readonly Border?[] _priorityBadges = new Border[ColumnCount];
    private readonly TextBlock?[] _priorityTexts = new TextBlock[ColumnCount];

    static PerfTableBlock()
    {
        // Карточки без таблицы не поднимают property-changed (null равен дефолту) и доходит
        // только до OnApplyTemplate; MeasureCore проверяет IsVisible ДО ApplyTemplate, поэтому
        // без дефолта false невидимый блок оставлял бы пустую полосу в карточке до первой
        // перерисовки. Rebuild() возвращает true для карточек с данными.
        IsVisibleProperty.OverrideDefaultValue<PerfTableBlock>(false);
    }


    public PerformanceTable? PerformanceTable
    {
        get => GetValue(PerformanceTableProperty);
        set => SetValue(PerformanceTableProperty, value);
    }

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == PerformanceTableProperty)
            Rebuild();
    }

    /// <inheritdoc />
    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        // Шаблон может применяться повторно — отписать ячейки предыдущего применения.
        foreach (var cell in _subscribedCells)
            cell.PointerPressed -= OnHeaderPressed;
        _subscribedCells.Clear();

        _rowsHost = e.NameScope.Find<ItemsControl>("PART_Rows");
        _scroll = e.NameScope.Find<ScrollViewer>("PART_Scroll");
        for (var i = 0; i < ColumnCount; i++)
        {
            if (e.NameScope.Find<Border>($"PART_Cell{i}") is { } cell)
            {
                cell.PointerPressed += OnHeaderPressed;
                _subscribedCells.Add(cell);
            }
            _arrows[i] = e.NameScope.Find<TextBlock>($"PART_Arrow{i}");
            _priorityBadges[i] = e.NameScope.Find<Border>($"PART_Prio{i}");
            _priorityTexts[i] = e.NameScope.Find<TextBlock>($"PART_PrioText{i}");
        }

        // Значение могло прийти до применения шаблона (привязка при создании карточки).
        Rebuild();
    }

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        // Tag в шаблоне — строка-литерал; Ctrl на Windows/Linux и Cmd на macOS приходят
        // разными модификаторами, поэтому ловим оба.
        if (sender is not Border { Tag: string raw } cell || !int.TryParse(raw, out var column))
            return;

        // Сортирует только левая кнопка: правая/средняя не должны менять порядок.
        if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
            return;

        var multi = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        _criteria = PerfTableSort.UpdateCriteria(_criteria, (PerfTableColumn)column, multi);
        Rebuild();

        // После сортировки показываем список с начала, а не середину прежнего порядка.
        if (_scroll != null)
            _scroll.Offset = default;

        e.Handled = true;
    }

    private void Rebuild()
    {
        _rows = PerfTableRowFactory.FromPerformanceTable(PerformanceTable);

        // Нет данных — блок целиком скрыт, карточка выглядит как раньше.
        IsVisible = _rows.Count > 0;

        if (_rowsHost != null)
            _rowsHost.ItemsSource = PerfTableSort.Apply(_rows, _criteria);

        UpdateIndicators();
    }

    private void UpdateIndicators()
    {
        for (var i = 0; i < ColumnCount; i++)
        {
            var arrow = _arrows[i];
            var badge = _priorityBadges[i];
            var badgeText = _priorityTexts[i];
            if (arrow == null || badge == null || badgeText == null)
                continue; // шаблон ещё не применён

            PerfTableSortCriterion? found = null;
            var order = 0;
            for (var k = 0; k < _criteria.Count; k++)
            {
                if ((int)_criteria[k].Column != i)
                    continue;

                found = _criteria[k];
                order = k;
                break;
            }

            arrow.IsVisible = badge.IsVisible = found.HasValue;
            if (!found.HasValue)
                continue;

            arrow.Text = found.Value.Descending ? "▼" : "▲";
            badgeText.Text = (order + 1).ToString();
            badge.IsVisible = _criteria.Count > 1;
        }
    }
}
