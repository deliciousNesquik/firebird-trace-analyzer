using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FirebirdTraceAnalyzer.Interfaces.Dialogs;
using FirebirdTraceAnalyzer.Interfaces.Window;
using FirebirdTraceAnalyzer.Services;
using NLog;

namespace FirebirdTraceAnalyzer.ViewModels;

/// <summary>
/// Уведомление при старте: прошлый запуск завершился фатально (см. <see cref="CrashReportStore"/>).
/// Показывает версию, время и тип исключения; кнопки открывают лог и папку логов. Закрытие
/// («Понятно» или Esc) трактуется как «прочитано» — отчёт гасит вызывающий код после закрытия.
/// </summary>
public partial class CrashNoticeViewModel : ViewModelBase, IDialogViewModel
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>Диалог просит закрыться. Аргумент всегда null — исходов у уведомления нет.</summary>
    public event EventHandler<object?>? CloseRequested;

    [ObservableProperty]
    private string _version = string.Empty;

    [ObservableProperty]
    private string _time = string.Empty;

    [ObservableProperty]
    private string _exceptionType = string.Empty;

    [ObservableProperty]
    private string _message = string.Empty;

    private string _logFilePath = string.Empty;
    private IFileDialogService? _fileDialogService;

    /// <summary>
    /// Заполняет карточку из crash-отчёта. <paramref name="logFilePath"/> — путь лога упавшего
    /// запуска (или актуальный, если тот ротирован); резолвит вызывающий код, не этот VM.
    /// </summary>
    public void Initialize(CrashReportInfo report, string logFilePath, IFileDialogService? fileDialogService)
    {
        Version = report.Version;
        Time = report.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        ExceptionType = report.ExceptionType;
        Message = report.Message;
        _logFilePath = logFilePath;
        _fileDialogService = fileDialogService;

        Logger.Info("Crash notice shown: {File} ({Type})", report.FileName, report.ExceptionType);
    }

    [RelayCommand]
    private Task OpenLogAsync()
        => _fileDialogService?.OpenInTextEditorAsync(_logFilePath) ?? Task.CompletedTask;

    [RelayCommand]
    private Task OpenLogFolderAsync()
        => _fileDialogService?.RevealInFileManagerAsync(_logFilePath) ?? Task.CompletedTask;

    [RelayCommand]
    private void Dismiss()
    {
        Logger.Info("Crash notice dismissed by user");
        CloseRequested?.Invoke(this, null);
    }
}
