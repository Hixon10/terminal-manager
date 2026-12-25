using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace TerminalManager;

internal enum Shell
{
    WindowsPowerShell,
    CommandPrompt,
}

internal sealed class WindowsTerminal : IDisposable
{
    private const string WindowClass = "CASCADIA_HOSTING_WINDOW_CLASS";
    private const string AppId = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";
    private const string PowerShellProfile = "{61c54bbd-c2c6-5271-96e7-009a87ff44bf}";
    private const string CommandPromptProfile = "{0caa0dad-35be-5f56-a8ff-afceeeaa6101}";
    private const int Restore = 9;
    private const uint CloseMessage = 0x0010;
    private const uint RootOwner = 3;
    private readonly string marker = "TerminalManager." + Guid.NewGuid().ToString("N");

    internal WindowsTerminal(nint handle)
    {
        if (Native.GetClassName(handle) != WindowClass)
        {
            throw new InvalidDataException("Windows Terminal did not report a usable window.");
        }

        Handle = handle;
        // HWNDs can be reused, even by another window of the same Terminal process.
        if (!Native.SetProp(handle, marker, 1))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    internal nint Handle { get; }

    internal bool IsOpen => Native.GetProp(Handle, marker) == 1;

    internal bool IsForeground => IsOpen && Native.GetAncestor(Native.GetForegroundWindow(), RootOwner) == Handle;

    internal static List<nint> FindOpenWindows()
    {
        var handles = new List<nint>();
        if (!Native.EnumWindows((window, _) =>
        {
            if ((Native.IsWindowVisible(window) || Native.IsIconic(window)) && Native.GetClassName(window) == WindowClass)
            {
                handles.Add(window);
            }

            return true;
        }, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return handles;
    }

    internal static async Task<WindowsTerminal> OpenAsync(Shell shell, CancellationToken cancellationToken)
    {
        var probe = await WindowProbe.LocateAsync(nonce => Launch(shell, nonce), cancellationToken)
            .ConfigureAwait(false);
        return new WindowsTerminal((nint)probe.Handle);
    }

    internal bool Activate()
    {
        if (!IsOpen)
        {
            return false;
        }

        if (Native.IsIconic(Handle) || !Native.IsWindowVisible(Handle))
        {
            Native.ShowWindowAsync(Handle, Restore);
        }

        return Native.SetForegroundWindow(Handle);
    }

    internal bool RequestClose() => IsOpen && Native.PostMessage(Handle, CloseMessage, 0, 0);

    public void Dispose()
    {
        Native.RemoveProp(Handle, marker);
    }

    private static void Launch(Shell shell, string nonce)
    {
        // Activate the packaged app through Windows, not as a child of the manager.
        // Only the one-time probe token is passed; activity names never enter a command.
        string exe = Environment.ProcessPath!;
        string command = shell == Shell.CommandPrompt
            ? $"-p {CommandPromptProfile} cmd.exe /k \"{exe}\" --probe {nonce}"
            : $"-p {PowerShellProfile} powershell.exe -NoExit -Command \"& '{exe.Replace("'", "''", StringComparison.Ordinal)}' --probe {nonce}\"";
        var type = Type.GetTypeFromCLSID(new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"), throwOnError: true)!;
        var launcher = (IApplicationActivationManager)Activator.CreateInstance(type)!;
        try
        {
            launcher.ActivateApplication(AppId, $"-w new --maximized new-tab --reloadEnvironment {command}", 0);
        }
        finally
        {
            Marshal.ReleaseComObject(launcher);
        }
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        uint ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options);
    }
}
