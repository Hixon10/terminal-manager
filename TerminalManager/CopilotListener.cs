using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace TerminalManager;

internal sealed class CopilotListener(IReadOnlyCollection<TerminalEntry> entries)
{
    private const string PipeName = "TerminalManager.Copilot.v1";
    private const byte FolderMessage = 0xFF;
    private const byte ModelMessage = 0xFE;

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
                // Ask only for managed windows. Older extensions expect the folder request first.
                byte[] requests = [FolderMessage, ModelMessage];
                await pipe.WriteAsync(requests, cancellationToken).ConfigureAwait(true);
                await entry.RefreshTabsAsync().ConfigureAwait(true);
                var message = new byte[1];
                while (await pipe.ReadAsync(message, cancellationToken).ConfigureAwait(true) != 0)
                {
                    if (message[0] == FolderMessage)
                    {
                        string folder = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                        activity.Folder = Path.IsPathFullyQualified(folder) ? folder : null;
                        continue;
                    }

                    if (message[0] == ModelMessage)
                    {
                        activity.Model = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                    }
                    else if (message[0] <= (byte)ActivityStatus.Blocked)
                    {
                        activity.Status = (ActivityStatus)message[0];
                    }
                    else
                    {
                        return;
                    }

                    entry.UpdateActivity();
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

    private static async Task<string> ReadTextAsync(Stream pipe, CancellationToken cancellationToken)
    {
        var length = new byte[2];
        await pipe.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        var bytes = new byte[BinaryPrimitives.ReadUInt16LittleEndian(length)];
        await pipe.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return Encoding.Unicode.GetString(bytes);
    }
}
