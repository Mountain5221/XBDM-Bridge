using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class App : Application
{
    private static readonly TimeSpan FinalizeTimeout = TimeSpan.FromSeconds(5);
    private readonly UnhandledErrorReporter _errors = UnhandledErrorReporter.ForCurrentUser();

    /// <summary>Set by the main window: finishes an active recording before the app ends after an unhandled error.
    /// Read from any thread, so it does not go through <see cref="Application.MainWindow"/>.</summary>
    internal static Func<TimeSpan, bool>? FinalizeCaptureBeforeExit { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnProcessUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try { _ = AppResearchPaths.Discover(); }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            MessageBox.Show("Cannot read the desktop storage choice. No fallback root was selected.\n" +
                Path.Combine(AppContext.BaseDirectory, XbdmBridge.Core.ResearchStorage.SettingsName) +
                "\nCorrect or rename this settings file to restore defaults.\n" + ex.Message,
                "XBDM Bridge storage settings", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        base.OnStartup(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var window = MainWindow;
        e.Handled = _errors.HandleUiError(e.Exception, window is { IsLoaded: true }, text =>
            MessageBox.Show(window, text, "XBDM Bridge unexpected error", MessageBoxButton.OK, MessageBoxImage.Error));
        // The app is about to end: give an active recording its end record first.
        if (!e.Handled) FinalizeCaptureBeforeExit?.Invoke(FinalizeTimeout);
    }

    private void OnProcessUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _errors.Record(e.IsTerminating ? "Background thread (terminating)" : "Background thread",
            e.ExceptionObject as Exception ??
            new InvalidOperationException($"Non-exception object thrown: {e.ExceptionObject}"));
        if (e.IsTerminating) FinalizeCaptureBeforeExit?.Invoke(FinalizeTimeout);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        _errors.Record("Unobserved task", e.Exception);
}
