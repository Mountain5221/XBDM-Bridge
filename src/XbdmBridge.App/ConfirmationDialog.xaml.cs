using System.Windows;

namespace XbdmBridge.App;

/// <summary>A themed confirmation whose buttons name the action, replacing OK/Cancel message boxes.</summary>
public partial class ConfirmationDialog : Window
{
    private ConfirmationDialog(string title, string heading, string message, string confirm)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = heading;
        Message.Text = message;
        ConfirmButton.Content = confirm;
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;

    internal static bool Ask(Window? owner, string title, string heading, string message, string confirm)
    {
        var dialog = new ConfirmationDialog(title, heading, message, confirm);
        if (owner is not null) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }
}
