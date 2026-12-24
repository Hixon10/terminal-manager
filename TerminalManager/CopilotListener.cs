using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace TerminalManager;

internal sealed class CopilotListener(IReadOnlyCollection<TerminalEntry> entries)
{
    private const string PipeName = "TerminalManager.Copilot.v1";

    // The listener runs on the dispatcher. Each connection lives exactly as long
    // as its CLI extension, including when the shell or CLI exits unexpectedly.
    internal async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var pipe = await AcceptAsync(cancellationToken).ConfigureAwait(true);
            _ = MonitorAsync(pipe, cancellationToken);
        }
    }

    private static async Task<NamedPipeServerStream> AcceptAsync(CancellationToken cancellationToken)
    {
        // Node's net.Socket closes its writable side on EOF. An input-only Windows
        // pipe gives it EOF immediately after the header, before any status changes.
        var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try
        {
            await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task MonitorAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        await using var connection = pipe.ConfigureAwait(true);
        try
        {
            var header = new byte[5];
            await pipe.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(true);
            uint processId = BinaryPrimitives.ReadUInt32LittleEndian(header);
            if (entries.Count == 0 || processId is 0 or uint.MaxValue || header[4] > (byte)ActivityStatus.Blocked)
            {
                return;
            }

            var location = await WindowProbe.LocateCopilotAsync(processId, cancellationToken).ConfigureAwait(true);
            var entry = entries.FirstOrDefault(item =>
                item.Terminal.Handle == (nint)location.Handle && item.Terminal.IsOpen);
            if (entry is null)
            {
                return;
            }

            var activity = new CopilotActivity(location.Title, (ActivityStatus)header[4]);
            entry.Connect(activity);
            try
            {
                await entry.RefreshTabsAsync().ConfigureAwait(true);
                var status = new byte[1];
                while (await pipe.ReadAsync(status, cancellationToken).ConfigureAwait(true) != 0 &&
                    status[0] <= (byte)ActivityStatus.Blocked)
                {
                    activity.Status = (ActivityStatus)status[0];
                    entry.UpdateStatus();
                }
            }
            finally
            {
                entry.Disconnect(activity);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or Win32Exception
            or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // A disconnected or unidentifiable client has no persistent status.
        }
    }
}
