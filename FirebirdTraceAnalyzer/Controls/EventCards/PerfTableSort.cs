namespace FirebirdTraceAnalyzer.Controls.EventCards;

/// <summary>
/// Сортировка таблицы производительности: чистый движок без состояния UI.
/// Устойчива к равным ключам — строки с одинаковыми значениями сохраняют порядок трейса.
/// </summary>
public static class PerfTableSort
{
    /// <summary>
    /// Применяет критерии по порядку (первый — главный). Пустой список критериев
    /// возвращает строки в исходном (трейсовом) порядке.
    /// </summary>
    public static IReadOnlyList<PerfTableRow> Apply(
        IReadOnlyList<PerfTableRow> rows,
        IReadOnlyList<PerfTableSortCriterion> criteria)
    {
        if (criteria.Count == 0 || rows.Count <= 1)
            return rows;

        // List.Sort нестабилен, поэтому в компаратор встроен tiebreak по исходному индексу.
        var indexed = new List<(PerfTableRow Row, int Index)>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            indexed.Add((rows[i], i));

        indexed.Sort((a, b) =>
        {
            foreach (var criterion in criteria)
            {
                var cmp = Compare(a.Row, b.Row, criterion.Column);
                if (cmp != 0)
                    return criterion.Descending ? -cmp : cmp;
            }

            return a.Index - b.Index;
        });

        return indexed.Select(x => x.Row).ToArray();
    }

    /// <summary>
    /// Конечный автомат критериев, повторяющий поведение утверждённого мокапа с одним
    /// дополнением: есть путь назад к трейсовому порядку.
    /// Обычный клик: по новой колонке — одиночная сортировка по возрастанию; по той же
    /// одиночной — по убыванию; третий клик (уже по убыванию) — сброс в трейсовый порядок;
    /// клик по любой колонке внутри множественной сортировки — сброс на одиночную по ней.
    /// Ctrl/Cmd+клик: по новой колонке — добавить в множественную по возрастанию; по
    /// существующей — переключить направление, а для уже убывающей — убрать её из сортировки
    /// (бейджи приоритета переупорядочиваются).
    /// </summary>
    public static IReadOnlyList<PerfTableSortCriterion> UpdateCriteria(
        IReadOnlyList<PerfTableSortCriterion> current,
        PerfTableColumn column,
        bool addModifier)
    {
        var list = current.ToList();
        var existing = list.FindIndex(c => c.Column == column);

        if (existing >= 0)
        {
            var criterion = list[existing];

            // По возрастанию → по убыванию (и одиночная, и множественная).
            if (!criterion.Descending)
            {
                list[existing] = criterion with { Descending = true };
                return list;
            }

            // Уже по убыванию: ctrl/cmd убирает колонку из сортировки в любом месте.
            if (addModifier)
            {
                list.RemoveAt(existing);
                return list;
            }

            // Обычный клик: по одиночному критерию — возврат к трейсовому порядку,
            // внутри множественной — сброс на одиночную сортировку по этой колонке.
            return list.Count == 1
                ? []
                : [new PerfTableSortCriterion(column, Descending: false)];
        }

        if (addModifier)
        {
            list.Add(new PerfTableSortCriterion(column, Descending: false));
            return list;
        }

        return [new PerfTableSortCriterion(column, Descending: false)];
    }

    private static int Compare(PerfTableRow a, PerfTableRow b, PerfTableColumn column) => column switch
    {
        PerfTableColumn.TableName => string.Compare(a.TableName, b.TableName, StringComparison.OrdinalIgnoreCase),
        PerfTableColumn.Natural => a.Natural.CompareTo(b.Natural),
        PerfTableColumn.Index => a.Index.CompareTo(b.Index),
        PerfTableColumn.Update => a.Update.CompareTo(b.Update),
        PerfTableColumn.Insert => a.Insert.CompareTo(b.Insert),
        PerfTableColumn.Delete => a.Delete.CompareTo(b.Delete),
        PerfTableColumn.Backout => a.Backout.CompareTo(b.Backout),
        PerfTableColumn.Purge => a.Purge.CompareTo(b.Purge),
        PerfTableColumn.Expunge => a.Expunge.CompareTo(b.Expunge),
        _ => 0
    };
}
