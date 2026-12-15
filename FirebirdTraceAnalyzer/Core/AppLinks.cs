namespace FirebirdTraceAnalyzer.Core;

/// <summary>
/// Все внешние ссылки приложения в одном месте: окошко «О программе», проверка обновлений и
/// проверка существования коммита берут координаты отсюда, а не держат свои константы.
/// </summary>
public static class AppLinks
{
    /// <summary>Репозиторий на GitHub.</summary>
    public const string RepoUrl = "https://github.com/deliciousNesquik/firebird-trace-analyzer";

    /// <summary>Сайт документации (GitHub Pages, деплой из docs/).</summary>
    public const string DocsUrl = "https://deliciousnesquik.github.io/firebird-trace-analyzer/";

    /// <summary>GitHub API: последний релиз (pre-release и черновики исключает сам GitHub).</summary>
    public const string ApiLatestRelease =
        "https://api.github.com/repos/deliciousNesquik/firebird-trace-analyzer/releases/latest";

    /// <summary>GitHub API: поиск коммита по sha (короткому или полному).</summary>
    public const string ApiCommitsBase =
        "https://api.github.com/repos/deliciousNesquik/firebird-trace-analyzer/commits";
}
