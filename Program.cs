using System;
using Avalonia;
using FrogHub.Services;

namespace FrogHub;

internal static class Program
{
    internal static SingleInstanceIpcService? IpcService { get; private set; }
    internal static string[] StartupArgs { get; private set; } = [];

    [STAThread]
    public static void Main(string[] args)
    {
        StartupArgs = args;

        var ipc = new SingleInstanceIpcService();
        if (!ipc.TryAcquirePrimary())
        {
            var cmd = SingleInstanceIpcService.BuildCommandFromArgs(args);
            SingleInstanceIpcService.TrySendCommandToExistingInstance(cmd);
            ipc.Dispose();
            return;
        }

        IpcService = ipc;
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            IpcService?.Dispose();
            IpcService = null;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
