using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace TerminalManager;

internal sealed class CopilotListener(ObservableCollection<TerminalEntry> entries)
{
    private const string PipeName = "TerminalManager.Copilot.v1";
    private const byte FolderMessage = 0xFF;
    private const byte ModelMessage = 0xFE;
    private const byte SessionIdMessage = 0xFD;
    private const byte EffortMessage = 0xFC;
    private static readonly SemaphoreSlim ProbeSlots = new(4);

    // The listener and the window collection both run on the dispatcher.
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
            if (processId is 0 or uint.MaxValue || header[4] > (byte)ActivityStatus.Blocked)
            {
                return;
            }

            WindowProbe location;
            TerminalEntry? entry;
            while (true)
            {
                nint handle = 0;
                if (entries.Count != 0)
                {
                    location = await ProbeAsync(processId, cancellationToken).ConfigureAwait(true);
                    handle = (nint)location.Handle;
                    if (handle == 0)
                    {
                        return;
                    }

                    entry = entries.FirstOrDefault(item => item.Terminal.Handle == handle && item.Terminal.IsOpen);
                    if (entry is not null)
                    {
                        break;
                    }
                }

                if (!await WaitForWindowAsync(pipe, header.AsMemory(4), handle, cancellationToken).ConfigureAwait(true))
                {
                    return;
                }
            }

            var activity = new CopilotActivity(location.Title, (ActivityStatus)header[4]);
            entry.Connect(activity);
            try
            {
                // Ask only for managed windows. Older extensions expect the folder request first.
                byte[] requests = [FolderMessage, ModelMessage, SessionIdMessage, EffortMessage];
                await pipe.WriteAsync(requests, cancellationToken).ConfigureAwait(true);
                await entry.RefreshTabsAsync().ConfigureAwait(true);
                var message = new byte[1];
                while (await pipe.ReadAsync(message, cancellationToken).ConfigureAwait(true) != 0)
                {
                    switch (message[0])
                    {
                        case FolderMessage:
                            string folder = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                            activity.Folder = Path.IsPathFullyQualified(folder) ? folder : null;
                            continue;
                        case SessionIdMessage:
                            activity.SessionId = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                            continue;
                        case ModelMessage:
                            activity.Model = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                            break;
                        case EffortMessage:
                            activity.ReasoningEffort = await ReadTextAsync(pipe, cancellationToken).ConfigureAwait(true);
                            break;
                        case <= (byte)ActivityStatus.Blocked:
                            activity.Status = (ActivityStatus)message[0];
                            break;
                        default:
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

    // Sync can wake dozens of sessions at once. Each probe starts a short-lived process.
    private static async Task<WindowProbe> ProbeAsync(uint processId, CancellationToken cancellationToken)
    {
        await ProbeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await WindowProbe.LocateCopilotAsync(processId, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ProbeSlots.Release();
        }
    }

    // Keep an untracked CLI connected without launching a new console probe on
    // every retry. Until its window is added, only the latest status byte matters.
    private async Task<bool> WaitForWindowAsync(NamedPipeServerStream pipe, Memory<byte> status, nint handle,
        CancellationToken cancellationToken)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void OnChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (args.Action == NotifyCollectionChangedAction.Add &&
                (handle == 0 || entries.Any(item => item.Terminal.Handle == handle)))
            {
                waiting.Cancel();
            }
        }

        entries.CollectionChanged += OnChanged;
        try
        {
            while (await pipe.ReadAsync(status, waiting.Token).ConfigureAwait(true) != 0)
            {
                if (status.Span[0] > (byte)ActivityStatus.Blocked)
                {
                    return false;
                }
            }

            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return true;
        }
        finally
        {
            entries.CollectionChanged -= OnChanged;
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
