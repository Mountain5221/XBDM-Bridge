using System.Runtime.InteropServices;
using XbdmBridge.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
using var terminate = OperatingSystem.IsLinux()
    ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
    {
        context.Cancel = true;
        stop.Cancel();
    })
    : null;
return CliEntry.Run(args, Console.Out, Console.Error, stop.Token);
