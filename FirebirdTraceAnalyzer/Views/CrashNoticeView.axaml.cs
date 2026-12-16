using Avalonia.Controls;

namespace FirebirdTraceAnalyzer.Views;

/// <summary>
/// Встраиваемый вид уведомления о фатальном завершении прошлого запуска (показывается
/// в <c>DialogHost</c>). Резолвится из <c>CrashNoticeViewModel</c> через <c>ViewLocator</c>.
/// </summary>
public partial class CrashNoticeView : UserControl
{
    public CrashNoticeView()
    {
        InitializeComponent();
    }
}
