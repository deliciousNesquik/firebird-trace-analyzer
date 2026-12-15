namespace FirebirdTraceAnalyzer.Interfaces;

/// <summary>Результат проверки GitHub Releases на наличие более новой версии.</summary>
/// <param name="Success">Запрос прошёл и ответ разобран; иначе остальные поля пусты.</param>
/// <param name="LatestVersion">Версия последнего релиза (без префикса 'v'), или null при неудаче.</param>
/// <param name="ReleaseUrl">Ссылка на страницу релиза (html_url), или null при неудаче.</param>
public sealed record UpdateCheckResult(bool Success, string? LatestVersion, string? ReleaseUrl);

/// <summary>GitHub API: последний релиз и существование коммита. Оба метода не бросают исключений.</summary>
public interface IUpdateCheckService
{
    /// <summary>
    /// Запрашивает последний релиз через GitHub API (/releases/latest — pre-release и черновики
    /// исключает сам GitHub). Любая неудача (сеть, таймаут, лимит API) → Success=false.
    /// </summary>
    Task<UpdateCheckResult> CheckLatestAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Проверяет, есть ли коммит в репозитории на GitHub (GET /commits/{sha}). 200 → true;
    /// 404/422/офлайн/лимит → false. Используется для подсветки коммита в «О программе».
    /// </summary>
    Task<bool> CommitExistsAsync(string fullSha, CancellationToken cancellationToken = default);
}
