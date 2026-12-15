using Avalonia.Controls;

namespace FirebirdTraceAnalyzer.Views;

/// <summary>Диалог «О программе» (in-window overlay). Резолвится из <c>AboutDialogViewModel</c> через <c>ViewLocator</c>.</summary>
public partial class AboutDialogView : UserControl
{
    public AboutDialogView()
    {
        InitializeComponent();
    }
}
