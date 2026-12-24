using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace TerminalManager;

// A short-lived copy of the executable locates the console. The GUI never attaches
// to a console, so it cannot receive its Ctrl+C, logoff or close notifications.
internal sealed record WindowProbe(long Handle, string Title)
{
    private const string Prefix = "TerminalManager.Probe.";
    private const uint ParentProcess = uint.MaxValue;
    private const uint RootOwner = 3;

    internal static async Task<WindowProbe> LocateAsync(Action<string> start, CancellationToken cancellationToken)
    {
        string nonce = Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(Prefix + nonce, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        start(nonce);
        await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<WindowProbe>(pipe, cancellationToken: timeout.Token)
            .ConfigureAwait(false) ?? throw new InvalidDataException();
    }

    internal static Task<WindowProbe> LocateCopilotAsync(uint processId, CancellationToken cancellationToken) =>
        LocateAsync(nonce =>
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--probe", nonce, processId.ToString(CultureInfo.InvariantCulture) },
            });
        }, cancellationToken);

    internal static int Report(string[] args)
    {
        uint processId = ParentProcess;
        if (args.Length is not (2 or 3) || args[0] != "--probe" || !Guid.TryParseExact(args[1], "N", out _) ||
            (args.Length == 3 && !uint.TryParse(args[2], CultureInfo.InvariantCulture, out processId)))
        {
            return 1;
        }

        try
        {
            var report = ReadConsole(processId);
            using var pipe = new NamedPipeClientStream(".", Prefix + args[1], PipeDirection.Out);
            pipe.Connect(1000);
            JsonSerializer.Serialize(pipe, report);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private static WindowProbe ReadConsole(uint processId)
    {
        if (!Native.AttachConsole(processId))
        {
            return new(0, string.Empty);
        }

        try
        {
            nint owner = Native.GetAncestor(Native.GetConsoleWindow(), RootOwner);
            if (processId == ParentProcess)
            {
                return new(owner, string.Empty);
            }

            return new(owner, Native.GetConsoleTitle());
        }
        finally
        {
            Native.FreeConsole();
        }
    }
}
