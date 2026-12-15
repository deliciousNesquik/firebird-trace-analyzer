using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FirebirdTraceAnalyzer.Core;
using FirebirdTraceAnalyzer.Interfaces;
using FirebirdTraceAnalyzer.Interfaces.Dialogs;
using FirebirdTraceAnalyzer.Localization;
using NLog;

namespace FirebirdTraceAnalyzer.ViewModels;

/// <summary>Состояние проверки обновлений при открытии диалога «О программе».</summary>
public enum AboutUpdateState
{
    /// <summary>Проверка выполняется (строка статуса пуста).</summary>
    Checking,

    /// <summary>Ответ получен: установленная версия — последняя.</summary>
    UpToDate,

    /// <summary>Доступна более новая версия.</summary>
    Available,

    /// <summary>Проверить не удалось (сеть, API) — строка статуса пуста, тихая деградация.</summary>
    Failed
}

/// <summary>
/// Диалог «О программе»: логотип, название, описание, версия/коммит, копирайт, строка статуса
/// обновлений и ссылки на документацию и репозиторий. Без кнопки закрытия — закрывается
/// Esc/кликом по фону (<see cref="UserControls.DialogHost"/>), как нативные About-панели.
/// <para>
/// Версия — ссылка на релизы GitHub (релизная сборка → страница тега vX.Y.Z, dev-сборка →
/// список релизов). Коммит становится ссылкой только если он есть в репозитории на GitHub
/// (проверка через <see cref="IUpdateCheckService"/> при открытии); локальный коммит
/// показывается обычным текстом. Там же проверяется последняя версия: под парой
/// версия/коммит появляется «You have the latest version» или «Version X available» с
/// ссылкой Download; при неудаче строки нет. Все проверки запускает
/// <see cref="StartBackgroundChecks"/> при открытии диалога — HTTP в VM нет.
/// </para>
/// </summary>
public partial class AboutDialogViewModel : ViewModelBase, IDialogViewModel
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly IUpdateCheckService? _updateCheckService;

    public string AppName { get; } = "Firebird Trace Analyzer";

    /// <summary>Версия для показа и сравнения; в тестах инжектится явно — реальная зависит от сборки.</summary>
    public string Version { get; }

    /// <summary>Короткий хеш коммита; на релизных сборках MinVer не кладёт его в сборку.</summary>
    public string? Commit { get; } = AppVersion.Commit;

    /// <summary>Полный хеш коммита — для проверки на GitHub и ссылки на коммит.</summary>
    public string? CommitFull { get; } = AppVersion.CommitFull;

    public bool HasCommit => Commit is not null;

    /// <summary>Коммит есть в репозитории на GitHub (проверено асинхронно при открытии).</summary>
    [ObservableProperty]
    private bool _hasRemoteCommit;

    public bool ShowCommitAsLink => HasCommit && HasRemoteCommit;

    public bool ShowCommitAsText => HasCommit && !HasRemoteCommit;

    /// <summary>
    /// Ссылка на релизы: релизная сборка (без '-' в версии) → страница тега, dev → список релизов.
    /// </summary>
    public string ReleasesUrl { get; }

    public string? CommitUrl => HasRemoteCommit && CommitFull is not null
        ? $"{AppLinks.RepoUrl}/commit/{CommitFull}"
        : null;

    public string Description { get; } = Loc.Tr("About.Description");

    public string Copyright { get; } = Loc.Tr("About.Copyright");

    public string DocsLabel { get; } = Loc.Tr("About.Docs");

    public string GitHubLabel { get; } = Loc.Tr("About.GitHub");

    /// <summary>Состояние проверки обновлений (запускается при открытии диалога).</summary>
    [ObservableProperty]
    private AboutUpdateState _updateState = AboutUpdateState.Checking;

    [ObservableProperty]
    private string? _latestVersion;

    [ObservableProperty]
    private string? _releaseUrl;

    public bool IsUpToDate => UpdateState == AboutUpdateState.UpToDate;

    public bool IsUpdateAvailable => UpdateState == AboutUpdateState.Available;

    /// <summary>«Version {0} available» с подставленной версией последнего релиза.</summary>
    public string UpdateAvailableText => string.Format(Loc.Tr("About.UpdateAvailable"), LatestVersion);

    public event EventHandler<object?>? CloseRequested;

    public AboutDialogViewModel(IUpdateCheckService? updateCheckService = null, string? version = null)
    {
        _updateCheckService = updateCheckService;
        Version = version ?? AppVersion.Current;
        ReleasesUrl = Version.Contains('-')
            ? $"{AppLinks.RepoUrl}/releases"
            : $"{AppLinks.RepoUrl}/releases/tag/v{Version}";
    }

    partial void OnHasRemoteCommitChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowCommitAsLink));
        OnPropertyChanged(nameof(ShowCommitAsText));
        OnPropertyChanged(nameof(CommitUrl));
    }

    partial void OnUpdateStateChanged(AboutUpdateState value)
    {
        OnPropertyChanged(nameof(IsUpToDate));
        OnPropertyChanged(nameof(IsUpdateAvailable));
    }

    // Строка «Version {0} available» собирается из LatestVersion: без этого уведомления binding
    // увидел бы getter один раз при открытии диалога (LatestVersion ещё null) — «Version available».
    partial void OnLatestVersionChanged(string? value) =>
        OnPropertyChanged(nameof(UpdateAvailableText));

    /// <summary>
    /// Фоновые проверки при открытии диалога: коммит на GitHub (подсветка строки коммита) и
    /// последняя версия (строка статуса). Возвращает управление сразу (NavigationService ждёт
    /// configure до показа диалога — сеть не должна его задерживать); общий Task — шов для
    /// детерминированного ожидания в тестах.
    /// </summary>
    public Task? BackgroundChecks { get; private set; }

    public Task StartBackgroundChecks()
    {
        BackgroundChecks = Task.WhenAll(CheckRemoteCommitAsync(), CheckForUpdatesAsync());
        return Task.CompletedTask;
    }

    /// <summary>
    /// Автоматическая проверка последней версии через GitHub Releases (при каждом открытии
    /// диалога). Результат — строка статуса: UpToDate/Available; сеть/API не ответили → Failed,
    /// строка просто не показывается (тихая деградация).
    /// </summary>
    private async Task CheckForUpdatesAsync()
    {
        if (_updateCheckService is null)
            return;

        UpdateState = AboutUpdateState.Checking;
        var stopwatch = Stopwatch.StartNew();

        var result = await _updateCheckService.CheckLatestAsync();
        if (!result.Success)
        {
            UpdateState = AboutUpdateState.Failed;
            Logger.Debug("About: update check failed — status line hidden ({Elapsed} ms)",
                stopwatch.ElapsedMilliseconds);
            return;
        }

        ReleaseUrl = result.ReleaseUrl;
        LatestVersion = result.LatestVersion;
        UpdateState = SemVerLite.IsNewer(result.LatestVersion, Version)
            ? AboutUpdateState.Available
            : AboutUpdateState.UpToDate;

        Logger.Info("About: update check — latest {Latest}, current {Current} → {State} ({Elapsed} ms)",
            result.LatestVersion, Version, UpdateState, stopwatch.ElapsedMilliseconds);
    }

    /// <summary>Подсветка коммита: есть ли он в репозитории на GitHub (HTTP в VM нет).</summary>
    private async Task CheckRemoteCommitAsync()
    {
        if (CommitFull is null || _updateCheckService is null)
            return;

        var stopwatch = Stopwatch.StartNew();
        HasRemoteCommit = await _updateCheckService.CommitExistsAsync(CommitFull);
        if (HasRemoteCommit)
            Logger.Debug("About: commit {Commit} found on GitHub — shown as link ({Elapsed} ms)",
                Commit, stopwatch.ElapsedMilliseconds);
        else
            Logger.Debug("About: commit {Commit} not confirmed on GitHub — plain text ({Elapsed} ms)",
                Commit, stopwatch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Запасной путь закрытия (обычно диалог закрывает DialogHost по Esc/клику по фону,
    /// событие остаётся неиспользованным — команда его расходует и доступна на будущее).
    /// </summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, null);

    [RelayCommand]
    private void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to open URL: {Url}", url);
        }
    }
}
