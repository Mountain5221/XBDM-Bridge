using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class SettingsView : UserControl
{
    private ResearchStorageChoice? _savedChoice;

    public SettingsView()
    {
        InitializeComponent();
        AboutVersion.Text = AppVersion.Describe();
        ActivePath.Text = AppResearchPaths.Discover().Root;
    }

    internal void RefreshSavedChoice()
    {
        try
        {
            var choice = AppResearchPaths.NextChoice();
            ShowSavedLocation(choice, AppResearchPaths.ResolveNext(choice).Root);
            if (_savedChoice is null || (choice != _savedChoice && EditedChoice() == _savedChoice))
            {
                DefaultMode.IsChecked = choice.Mode == "default";
                PortableMode.IsChecked = choice.Mode == "portable";
                CustomMode.IsChecked = choice.Mode == "custom";
                CustomPath.Text = choice.Folder ?? "";
            }
            _savedChoice = choice;
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            NextPath.Text = "Unavailable";
            NextPath.Visibility = Visibility.Visible;
            SavedSummary.Text = "Saved location unavailable.";
            Status.Text = "Could not read the saved storage choice. " + ex.Message;
        }
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose local research storage folder", Multiselect = false };
        if (Window.GetWindow(this) is not { } owner || dialog.ShowDialog(owner) != true) return;
        CustomPath.Text = dialog.FolderName;
        CustomMode.IsChecked = true;
    }

    private void OpenData(object sender, RoutedEventArgs e)
    {
        try { AppResearchPaths.OpenFolder(AppResearchPaths.Discover().Root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { Status.Text = ex.Message; }
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var choice = EditedChoice();
            var next = AppResearchPaths.ResolveNext(choice);
            AppResearchPaths.SaveNext(choice);
            _savedChoice = choice;
            ShowSavedLocation(choice, next.Root);
            Status.Text = "Saved. Restart XBDM Bridge to use this location.";
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        { Status.Text = "Could not save the storage choice. " + ex.Message; }
    }

    private void ShowSavedLocation(ResearchStorageChoice choice, string root)
    {
        NextPath.Text = root;
        var same = string.Equals(ActivePath.Text, root, StringComparison.OrdinalIgnoreCase);
        NextPath.Visibility = same ? Visibility.Collapsed : Visibility.Visible;
        var mode = choice.Mode switch
        {
            "default" => "Default",
            "portable" => "Portable",
            "custom" => "Custom local folder",
            _ => choice.Mode
        };
        SavedSummary.Text = mode + (same ? " · Same location as active storage" : " · Different location from active storage");
    }

    private ResearchStorageChoice EditedChoice() => PortableMode.IsChecked == true ? new("portable") :
        CustomMode.IsChecked == true ? new("custom", CustomPath.Text.Trim()) : new("default");
}
