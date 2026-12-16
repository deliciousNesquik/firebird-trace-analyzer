using Avalonia.Platform.Storage;
using FirebirdTraceAnalyzer.Interfaces.Window;
using FirebirdTraceAnalyzer.Services;
using FirebirdTraceAnalyzer.ViewModels;

namespace FirebirdTraceAnalyzer.Tests;

/// <summary>
/// Уведомление о crash-отчёте: заполнение полей из отчёта, команды открытия лога/папки,
/// закрытие поднимает CloseRequested. Без реального файлового диалога — фейк-сервис.
/// </summary>
public sealed class CrashNoticeViewModelTests
{
    private static CrashReportInfo SampleReport(string logPath = "/tmp/app.log")
        => new("crash-20261215-160200000-00ff.txt", "1.19.0", DateTimeOffset.Now,
            "System.InvalidOperationException", "boom", logPath);

    private static CrashNoticeViewModel NewVm(CrashReportInfo report, string logPath, FakeFileDialogService? dialogService = null)
    {
        var vm = new CrashNoticeViewModel();
        vm.Initialize(report, logPath, dialogService);
        return vm;
    }

    [Fact]
    public void Initialize_FillsFieldsFromReport()
    {
        var report = SampleReport();
        var vm = NewVm(report, report.LogPath);

        Assert.Equal("1.19.0", vm.Version);
        Assert.Equal("System.InvalidOperationException", vm.ExceptionType);
        Assert.Equal("boom", vm.Message);
        Assert.Equal(report.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), vm.Time);
    }

    [Fact]
    public void Dismiss_RaisesCloseRequestedWithNull()
    {
        var vm = NewVm(SampleReport(), "/tmp/app.log");
        object? argument = "not-null";
        vm.CloseRequested += (_, args) => argument = args;

        vm.DismissCommand.Execute(null);

        Assert.Null(argument);
    }

    [Fact]
    public async Task OpenLog_UsesResolvedLogPath()
    {
        var fake = new FakeFileDialogService();
        var vm = NewVm(SampleReport("/rotated/old-app.log"), "/current/app.log", fake);

        await vm.OpenLogCommand.ExecuteAsync(null);

        Assert.Equal(["/current/app.log"], fake.OpenedTextFiles);
        Assert.Empty(fake.Revealed);
    }

    [Fact]
    public async Task OpenLogFolder_RevealsLogPath()
    {
        var fake = new FakeFileDialogService();
        var vm = NewVm(SampleReport("/current/app.log"), "/current/app.log", fake);

        await vm.OpenLogFolderCommand.ExecuteAsync(null);

        Assert.Equal(["/current/app.log"], fake.Revealed);
        Assert.Empty(fake.OpenedTextFiles);
    }

    [Fact]
    public async Task Commands_WithoutDialogService_NoOp()
    {
        var vm = NewVm(SampleReport(), "/tmp/app.log");

        await vm.OpenLogCommand.ExecuteAsync(null);
        await vm.OpenLogFolderCommand.ExecuteAsync(null);
    }

    private sealed class FakeFileDialogService : IFileDialogService
    {
        public List<string> OpenedTextFiles { get; } = [];
        public List<string> Revealed { get; } = [];

        public Task<IReadOnlyList<IStorageFile>> PickTraceFilesAsync()
            => Task.FromResult<IReadOnlyList<IStorageFile>>([]);

        public Task<bool> RevealInFileManagerAsync(string filePath)
        {
            Revealed.Add(filePath);
            return Task.FromResult(true);
        }

        public Task<bool> OpenInTextEditorAsync(string filePath)
        {
            OpenedTextFiles.Add(filePath);
            return Task.FromResult(true);
        }

        public Task<string?> PickJsonToSaveAsync(string suggestedName) => Task.FromResult<string?>(null);

        public Task<string?> PickJsonToOpenAsync() => Task.FromResult<string?>(null);

        public Task<string?> PickPluginPackageAsync() => Task.FromResult<string?>(null);
    }
}
