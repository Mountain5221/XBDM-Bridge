using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Threading;

namespace XbdmBridge.App;

public partial class MainWindow : Window
{
    private readonly LiveTrafficViewModel _viewModel = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _closing;
    private bool _readyToClose;
    private readonly RecordingsView _recordings;
    private Workspace _workspace = Workspace.Proxy;
    private RetainedFilesView? _retainedFiles;
    private bool _catalogVisited;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel.TargetAddress = CaptureAddressPreference.Read();
        _viewModel.SaveFileCopies = FileCopyPreference.Read();
        App.FinalizeCaptureBeforeExit = _viewModel.FinalizeBeforeExit;
        DataContext = _viewModel;
        _recordings = new RecordingsView(_viewModel.SnapshotSession);
        _recordings.RetainedLibraryRequested += BrowseRetainedLibrary;
        _recordings.RetainedCatalogRequested += RefreshRetainedCatalog;
        RecordingsHost.Content = _recordings;
        ProxyTab.Checked += (_, _) => ShowWorkspace(Workspace.Proxy);
        RecordingsTab.Checked += OpenRecordingsWorkspace;
        RetainedFilesTab.Checked += async (_, _) =>
        {
            var library = GetRetainedLibrary();
            library.ShowCaptures();
            ShowWorkspace(Workspace.RetainedFiles);
            await library.RefreshAsync();
        };
        ReferenceTab.Checked += (_, _) => ShowWorkspace(Workspace.Reference);
        HelpTab.Checked += (_, _) => ShowWorkspace(Workspace.Help);
        HelpWorkspace.PracticeRequested += OpenPracticeFromHelp;
        SettingsTab.Checked += (_, _) =>
        {
            SettingsWorkspace.RefreshSavedChoice();
            ShowWorkspace(Workspace.Settings);
        };
        _refresh.Tick += (_, _) => _viewModel.Refresh();
        _refresh.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Keep native non-client behavior (Snap, resize, system menu, keyboard).
        // High contrast and older Windows use their native caption colors.
        if (SystemParameters.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
        var handle = new WindowInteropHelper(this).Handle;
        int dark = 1;
        if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) < 0)
            _ = DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        SetCaptionColor(handle, 34, "Edge");
        SetCaptionColor(handle, 35, "ShellChrome");
        SetCaptionColor(handle, 36, "ShellText");
    }

    private void SetCaptionColor(nint handle, int attribute, string resource)
    {
        if (TryFindResource(resource) is not SolidColorBrush brush) return;
        var color = brush.Color;
        int colorRef = color.R | (color.G << 8) | (color.B << 16);
        _ = DwmSetWindowAttribute(handle, attribute, ref colorRef, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    private void RememberConsoleAddress(object sender, KeyboardFocusChangedEventArgs e) =>
        CaptureAddressPreference.Save(_viewModel.TargetAddress);

    private void RememberFileCopies(object sender, RoutedEventArgs e)
    {
        FileCopyPreferenceWarning.Text = FileCopyPreference.Save(_viewModel.SaveFileCopies)
            ? ""
            : "Could not save this choice. It applies until you close the app. Verify the setting after restarting.";
    }

    private async void StartListener(object sender, RoutedEventArgs e)
    {
        if (_closing) return;
        ListenerCopy.Content = "Copy";
        JournalCopy.Content = "Copy recording path";
        await _viewModel.StartAsync();
        switch (_viewModel.InvalidSetupField)
        {
            case CaptureSetupField.ConsoleAddress:
                ConsoleAddress.Focus();
                break;
            case CaptureSetupField.ConsolePort:
                ConsolePort.Focus();
                break;
            case CaptureSetupField.ListenerPort:
                PortInput.Focus();
                break;
            case CaptureSetupField.ConnectionLimit:
                ConnectionLimit.Focus();
                break;
            default:
                if (_viewModel.IsRunning)
                {
                    StopCaptureButton.Focus();
                }
                break;
        }
    }

    private void CaptureSetupSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (CaptureActions is null) return;
        // Fixed field columns total 602 DIP. Allow room for both actions plus a gap.
        // Keep the same layout in stopped and active states; narrow windows get a separate action row.
        bool compact = e.NewSize.Width < 850;
        Grid.SetRow(CaptureActions, compact ? 4 : 2);
        Grid.SetColumn(CaptureActions, compact ? 0 : 10);
        Grid.SetColumnSpan(CaptureActions, compact ? 11 : 1);
        CaptureActions.Margin = compact ? new Thickness(0, 6, 0, 0) : new Thickness(0);
    }

    private async void StopOnly(object sender, RoutedEventArgs e)
    {
        if (_closing || !_viewModel.IsRunning) return;
        await _viewModel.StopAsync();
        if (!_closing && _workspace == Workspace.Proxy && _viewModel.CanStart)
            StartCaptureButton.Focus();
    }

    private async void StopListener(object sender, RoutedEventArgs e)
    {
        if (_closing || !_viewModel.IsRunning) return;
        if (await _viewModel.StopAsync() is { } path && !_closing)
            await ReviewRecordingAsync(path);
    }

    private async void ReviewLastRecording(object sender, RoutedEventArgs e)
    {
        if (_viewModel.LastRecordingPath is { } path)
            await ReviewRecordingAsync(path);
    }

    private async Task ReviewRecordingAsync(string path)
    {
        if (!await _recordings.OpenStoppedRecordingAsync(path) || _closing) return;
        RecordingsTab.IsChecked = true;
        _recordings.FocusRecording();
    }

    private void CopyListener(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.IsRunning) return;
        try
        {
            Clipboard.SetText(_viewModel.ListenerEndpoint);
            ListenerCopy.Content = "Copied";
        }
        catch (ExternalException)
        {
            MessageBox.Show(this, "The clipboard is busy. Try copying the local endpoint again.",
                "XBDM Bridge", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void CopyJournalPath(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_viewModel.JournalLocation)) return;
        try
        {
            Clipboard.SetText(_viewModel.JournalLocation);
            JournalCopy.Content = "Recording path copied";
        }
        catch (ExternalException)
        {
            MessageBox.Show(this, "The clipboard is busy. Try copying the recording path again.",
                "XBDM Bridge", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void CancelRetention(object sender, RoutedEventArgs e) => _viewModel.CancelFileRetention();
    private void AddMarker(object sender, RoutedEventArgs e) => _viewModel.Mark();
    private void BeginInvestigation(object sender, RoutedEventArgs e) => _viewModel.BeginInvestigation();
    private void FinishInvestigation(object sender, RoutedEventArgs e) => _viewModel.FinishInvestigation();

    private async void OpenRecordingsWorkspace(object sender, RoutedEventArgs e)
    {
        ShowWorkspace(Workspace.Recordings);
        if (_catalogVisited) return;
        _catalogVisited = true;
        await _recordings.RefreshCatalogWhenVisibleAsync();
    }

    private RetainedFilesView GetRetainedLibrary()
    {
        if (_retainedFiles is not null) return _retainedFiles;
        var library = new RetainedFilesView();
        library.CatalogChanged += _recordings.UpdateRetainedCatalog;
        library.ReturnToRequests += restoreFocus =>
        {
            RecordingsTab.IsChecked = true;
            Dispatcher.InvokeAsync(restoreFocus, DispatcherPriority.Input);
        };
        RetainedFilesHost.Content = _retainedFiles = library;
        return library;
    }

    private async void RefreshRetainedCatalog() => await GetRetainedLibrary().RefreshAsync();

    private void BrowseRetainedLibrary(RetainedRequestLink link)
    {
        RetainedFilesTab.IsChecked = true;
        GetRetainedLibrary().ShowRequest(link);
    }

    private async void OpenPracticeFromHelp(object? sender, EventArgs e)
    {
        if (_closing) return;
        HelpWorkspace.SetPracticeBusy(true);
        try
        {
            var started = await _recordings.CreatePracticeAsync(() =>
            {
                // The existing practice operation refreshes the catalog itself.
                _catalogVisited = true;
                RecordingsTab.IsChecked = true;
            });
            if (!started) HelpWorkspace.SetPracticeMessage("Save or discard your notes first, then open practice again.");
        }
        finally
        {
            if (!_closing) HelpWorkspace.SetPracticeBusy(false);
        }
    }

    private void ShowWorkspace(Workspace workspace)
    {
        _workspace = workspace;
        ProxyWorkspace.Visibility = workspace == Workspace.Proxy ? Visibility.Visible : Visibility.Collapsed;
        RecordingsHost.Visibility = workspace == Workspace.Recordings ? Visibility.Visible : Visibility.Collapsed;
        RetainedFilesHost.Visibility = workspace == Workspace.RetainedFiles ? Visibility.Visible : Visibility.Collapsed;
        ReferenceWorkspace.Visibility = workspace == Workspace.Reference ? Visibility.Visible : Visibility.Collapsed;
        HelpWorkspace.Visibility = workspace == Workspace.Help ? Visibility.Visible : Visibility.Collapsed;
        SettingsWorkspace.Visibility = workspace == Workspace.Settings ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement ActiveWorkspaceScope() => _workspace switch
    {
        Workspace.Recordings => RecordingsHost,
        Workspace.RetainedFiles => RetainedFilesHost,
        Workspace.Reference => ReferenceWorkspace,
        Workspace.Help => HelpWorkspace,
        Workspace.Settings => SettingsWorkspace,
        _ => ProxyWorkspace
    };

    private void NavigationKeyDown(object sender, KeyEventArgs e)
    {
        // Keep radio-button arrow navigation intact. Forward Tab re-enters the
        // current workspace at its last valid logical focus when available.
        if (e.Key != Key.Tab || Keyboard.Modifiers != ModifierKeys.None) return;
        var scope = ActiveWorkspaceScope();
        if (FocusManager.GetFocusedElement(scope) is UIElement { IsVisible: true, IsEnabled: true, Focusable: true } element &&
            element.Focus())
        {
            e.Handled = true;
            return;
        }
        if (scope.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))) e.Handled = true;
    }

    private enum Workspace { Proxy, Recordings, RetainedFiles, Reference, Help, Settings }

    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (_readyToClose) return;
        e.Cancel = true;
        if (_closing) return;
        if (!_recordings.ConfirmDiscardDrafts()) return;
        _closing = true;
        CaptureAddressPreference.Save(_viewModel.TargetAddress);
        _recordings.StopWork();
        _retainedFiles?.StopWork();
        _refresh.Stop();
        _viewModel.CancelFileRetention();
        await _viewModel.StopAsync(retainFiles: false);
        _readyToClose = true;
        // The stop can complete before the first Closing event unwinds.
        _ = Dispatcher.InvokeAsync(Close);
    }
}
