using FirebirdTraceAnalyzer.Core;
using FirebirdTraceAnalyzer.Interfaces;
using FirebirdTraceAnalyzer.ViewModels;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// State machine диалога «О программе»: переходы проверки обновлений (Available/UpToDate/Failed)
/// и уведомления свойств, от которых зависит view (без них строка «Version available» отрисовывается
/// с пустым номером). Проверки коммита и версии идут через фейковый сервис — сеть в тестах нет.
/// </summary>
public sealed class AboutDialogViewModelTests
{
    /// <summary>Фейк сервиса: ответ CheckLatestAsync выдаётся вручную через Completion.</summary>
    private sealed class FakeUpdateCheckService : IUpdateCheckService
    {
        public TaskCompletionSource<UpdateCheckResult> Completion { get; } = new();

        public Task<UpdateCheckResult> CheckLatestAsync(CancellationToken cancellationToken = default) =>
            Completion.Task;

        public Task<bool> CommitExistsAsync(string fullSha, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private const string CurrentVersion = "1.18.0";

    private static AboutDialogViewModel CreateVm(FakeUpdateCheckService service, out List<string?> changed)
    {
        var vm = new AboutDialogViewModel(service, CurrentVersion);
        var list = new List<string?>();
        vm.PropertyChanged += (_, e) => list.Add(e.PropertyName);
        changed = list;
        return vm;
    }

    [Fact]
    public async Task Check_NewerRelease_StateAvailable_AndNotifiesUpdateAvailableText()
    {
        var svc = new FakeUpdateCheckService();
        var vm = CreateVm(svc, out var changed);

        _ = vm.StartBackgroundChecks();
        svc.Completion.SetResult(new UpdateCheckResult(true, "1.19.0", "https://example.invalid/release"));
        await vm.BackgroundChecks!;

        Assert.Equal(AboutUpdateState.Available, vm.UpdateState);
        Assert.True(vm.IsUpdateAvailable);
        Assert.False(vm.IsUpToDate);
        Assert.Equal("1.19.0", vm.LatestVersion);
        Assert.Equal("https://example.invalid/release", vm.ReleaseUrl);
        // HIGH-1 регресс: без уведомления UpdateAvailableText строка рисуется «Version available».
        Assert.Contains(nameof(AboutDialogViewModel.UpdateAvailableText), changed);
        Assert.Contains(nameof(AboutDialogViewModel.IsUpdateAvailable), changed);
    }

    [Fact]
    public async Task Check_OlderRelease_StateUpToDate()
    {
        var svc = new FakeUpdateCheckService();
        var vm = CreateVm(svc, out _);

        _ = vm.StartBackgroundChecks();
        svc.Completion.SetResult(new UpdateCheckResult(true, "1.0.0", null));
        await vm.BackgroundChecks!;

        Assert.Equal(AboutUpdateState.UpToDate, vm.UpdateState);
        Assert.True(vm.IsUpToDate);
        Assert.False(vm.IsUpdateAvailable);
    }

    [Fact]
    public async Task Check_FailedResult_StateFailed_NoVisibleStatus()
    {
        var svc = new FakeUpdateCheckService();
        var vm = new AboutDialogViewModel(svc, CurrentVersion);

        _ = vm.StartBackgroundChecks();
        svc.Completion.SetResult(new UpdateCheckResult(false, null, null));
        await vm.BackgroundChecks!;

        Assert.Equal(AboutUpdateState.Failed, vm.UpdateState);
        Assert.False(vm.IsUpToDate);
        Assert.False(vm.IsUpdateAvailable);
    }

    [Fact]
    public void StartBackgroundChecks_ReturnsImmediately_ForUiPath()
    {
        // NavigationService ждёт configure ДО показа диалога: метод обязан вернуть completed task,
        // даже если проверки ещё идут.
        var vm = new AboutDialogViewModel(new FakeUpdateCheckService(), CurrentVersion);

        var returned = vm.StartBackgroundChecks();

        Assert.True(returned.IsCompletedSuccessfully);
        Assert.NotNull(vm.BackgroundChecks);
    }

    [Fact]
    public void HasRemoteCommit_Change_NotifiesComputedCommitProperties()
    {
        var svc = new FakeUpdateCheckService();
        var vm = new AboutDialogViewModel(svc, CurrentVersion);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.HasRemoteCommit = true;

        Assert.Contains(nameof(AboutDialogViewModel.ShowCommitAsLink), changed);
        Assert.Contains(nameof(AboutDialogViewModel.ShowCommitAsText), changed);
        Assert.Contains(nameof(AboutDialogViewModel.CommitUrl), changed);
    }
}
