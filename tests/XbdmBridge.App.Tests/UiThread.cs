using System.Windows.Threading;

namespace XbdmBridge.App.Tests;

/// <summary>
/// Runs a test body on a dedicated STA dispatcher thread, as the desktop app runs its view models.
/// Awaits inside the body resume on that thread, so collection-view thread affinity holds.
/// </summary>
internal static class UiThread
{
    public static Task Run(Action body) => Run(() => { body(); return Task.CompletedTask; });

    public static Task Run(Func<Task> body)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await body();
                    result.SetResult();
                }
                catch (Exception ex) { result.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "XbdmBridge.App.Tests UI" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }
}
