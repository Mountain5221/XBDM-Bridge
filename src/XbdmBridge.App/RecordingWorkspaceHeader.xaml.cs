using System.Windows.Automation;
using System.Windows.Controls;

namespace XbdmBridge.App;

/// <summary>Shared presentation only; each existing reader owns its capabilities and navigation.</summary>
public partial class RecordingWorkspaceHeader : UserControl
{
    public RecordingWorkspaceHeader() => InitializeComponent();

    internal void DescribeAvailability(string message, string? transactionReason, string? filesReason)
    {
        Availability.Text = message;
        DescribeUnavailable(TransactionsTab, transactionReason);
        DescribeUnavailable(FilesTab, filesReason);
    }

    private static void DescribeUnavailable(Button button, string? reason)
    {
        button.ToolTip = reason;
        AutomationProperties.SetHelpText(button, reason ?? "");
    }
}
