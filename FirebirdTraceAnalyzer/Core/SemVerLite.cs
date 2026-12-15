namespace FirebirdTraceAnalyzer.Core;

/// <summary>
/// Минимальное сравнение версий SemVer-формата MinVer («X.Y.Z», «X.Y.Z-суффикс.N», возможен
/// префикс 'v' из git-тега и build-metadata после '+'). Только то, что нужно проверке
/// обновлений: «новее ли candidate, чем текущая». Зависимость-пакет (Semver) ради одного
/// сравнения не берём — NuGetAudit в CI держит дерево зависимостей строгим.
/// </summary>
public static class SemVerLite
{
    /// <summary>Сравнивает две версии по правилам SemVer; результат &gt; 0 — left новее.</summary>
    public static int Compare(string? left, string? right)
    {
        var (lCore, lPre) = Parse(left);
        var (rCore, rPre) = Parse(right);

        for (var i = 0; i < 3; i++)
        {
            var core = lCore[i].CompareTo(rCore[i]);
            if (core != 0)
                return core;
        }

        // Ядро равно: версия БЕЗ pre-release новее версии С pre-release (SemVer §11.4).
        if (lPre.Length == 0 && rPre.Length == 0)
            return 0;
        if (lPre.Length == 0)
            return 1;
        if (rPre.Length == 0)
            return -1;

        // Обе с pre-release: идентификаторы сравниваются попятно, слева направо.
        // Число против числа — численно; число всегда младше строки; меньше полей — старее.
        for (var i = 0; i < Math.Max(lPre.Length, rPre.Length); i++)
        {
            if (i >= lPre.Length)
                return -1;
            if (i >= rPre.Length)
                return 1;

            var lIsNum = int.TryParse(lPre[i], out var lNum);
            var rIsNum = int.TryParse(rPre[i], out var rNum);
            var c = (lIsNum, rIsNum) switch
            {
                (true, true) => lNum.CompareTo(rNum),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(lPre[i], rPre[i]),
            };
            if (c != 0)
                return c;
        }

        return 0;
    }

    /// <summary>true, если candidate строго новее current.</summary>
    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;

    private static (int[] Core, string[] Pre) Parse(string? version)
    {
        var core = new[] { 0, 0, 0 };
        if (string.IsNullOrWhiteSpace(version))
            return (core, []);

        var v = version.Trim();
        if (v.StartsWith('v') || v.StartsWith('V'))
            v = v[1..];

        var plus = v.IndexOf('+');
        if (plus >= 0)
            v = v[..plus];

        string[] pre = [];
        var dash = v.IndexOf('-');
        if (dash >= 0)
        {
            pre = v[(dash + 1)..].Split('.');
            v = v[..dash];
        }

        var parts = v.Split('.');
        for (var i = 0; i < Math.Min(3, parts.Length); i++)
            core[i] = int.TryParse(parts[i], out var n) ? n : 0;

        return (core, pre);
    }
}
