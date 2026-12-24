using System.Windows;

namespace TerminalManager;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0)
        {
            return WindowProbe.Report(args);
        }

        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Local\TerminalManager.Show", out bool firstInstance);
        if (!firstInstance)
        {
            activation.Set();
            return 0;
        }

        var application = new Application();
        using var window = new MainWindow();
        var wait = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => window.Dispatcher.InvokeAsync(window.ShowManager), null, Timeout.Infinite, false);
        try
        {
            return application.Run(window);
        }
        finally
        {
            wait.Unregister(null);
        }
    }
}
