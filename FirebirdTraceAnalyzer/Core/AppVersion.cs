using System.Reflection;

namespace FirebirdTraceAnalyzer.Core;


public static class AppVersion
{
    /// <summary>
    /// Информационная версия сборки из <see cref="AssemblyInformationalVersionAttribute"/>
    /// (заполняется MinVer из git-тега vX.Y.Z; локальные сборки без тега получают
    /// предрелизный суффикс и build-metadata вида «1.18.1-alpha.0.3+&lt;sha&gt;»).
    /// </summary>
    private static readonly string? s_informationalVersion = Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

    /// <summary>
    /// Gets the application version embedded in the assembly. It is derived from the <see cref="AssemblyInformationalVersionAttribute"/>
    /// (populated by MinVer from the git tag vX.Y.Z), with the build metadata following the '+' character stripped off.
    /// </summary>
    public static string Current { get; } = Resolve();

    /// <summary>
    /// Короткий хеш коммита (7 символов) из build-metadata — для показа в «О программе».
    /// null на релизных сборках: MinVer на теге vX.Y.Z build-metadata не добавляет.
    /// </summary>
    public static string? Commit { get; } = Shorten(ParseFullCommit(s_informationalVersion));

    /// <summary>
    /// Полный хеш коммита из build-metadata — для ссылки на GitHub и проверки существования
    /// коммита в репозитории. null на релизных сборках.
    /// </summary>
    public static string? CommitFull { get; } = ParseFullCommit(s_informationalVersion);

    private static string Resolve()
    {
        if (string.IsNullOrWhiteSpace(s_informationalVersion))
            return Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";

        // return string before '+' (build-metadata) if present, otherwise return the whole string
        // "1.5.8+build.324.sha.f122c1d" this example would return "1.5.8"
        var indexOfPlus = s_informationalVersion.IndexOf('+');
        return indexOfPlus >= 0 ? s_informationalVersion[..indexOfPlus] : s_informationalVersion;
    }

    /// <summary>Достаёт build-metadata после «+» целиком; null если её нет.</summary>
    public static string? ParseFullCommit(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
            return null;

        var indexOfPlus = informationalVersion.IndexOf('+');
        if (indexOfPlus < 0)
            return null;

        var metadata = informationalVersion[(indexOfPlus + 1)..];
        return metadata.Length == 0 ? null : metadata;
    }

    /// <summary>Короткий (7 символов) хеш коммита из build-metadata; null если её нет.</summary>
    public static string? ParseCommit(string? informationalVersion) =>
        Shorten(ParseFullCommit(informationalVersion));

    private static string? Shorten(string? fullCommit) =>
        fullCommit is null ? null : fullCommit[..Math.Min(7, fullCommit.Length)];
}
