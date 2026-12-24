using System.Drawing;
using System.Runtime.InteropServices;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace TerminalManager;

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Bounds Monitor, Work;
        internal uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        internal Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetMonitorInfo(nint monitor, MonitorInfo* info);

    internal static unsafe void SetSidebarBounds(nint window, nint parameter, int width)
    {
        const uint NearestMonitor = 2;
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (!GetMonitorInfo(MonitorFromWindow(window, NearestMonitor), &info))
        {
            return;
        }

        // WM_GETMINMAXINFO uses monitor-relative coordinates including the invisible
        // resize frame. Change only maximized bounds, not normal resizing or restore.
        var limits = (MinMaxInfo*)parameter;
        var frame = limits->MaxPosition;
        var work = info.Work;
        limits->MaxPosition = new Point(work.Left - info.Monitor.Left + frame.X, work.Top - info.Monitor.Top + frame.Y);
        limits->MaxSize = new Point(Math.Min(width, work.Right - work.Left - 2 * frame.X),
            work.Bottom - work.Top - 2 * frame.Y);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AttachConsole(uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool FreeConsole();

    [LibraryImport("kernel32.dll")]
    internal static partial nint GetConsoleWindow();

    internal static unsafe string GetConsoleTitle()
    {
        const int capacity = 32768;
        fixed (char* title = new char[capacity])
        {
            return new string(title, 0, Math.Clamp(GetConsoleTitle(title, capacity), 0, capacity));
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetConsoleTitleW")]
    private static unsafe partial int GetConsoleTitle(char* title, int length);

    [LibraryImport("user32.dll")]
    internal static partial nint GetAncestor(nint window, uint flags);

    internal static unsafe string GetClassName(nint window)
    {
        const int capacity = 128;
        char* name = stackalloc char[capacity];
        return new string(name, 0, GetClassName(window, name, capacity));
    }

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint window, char* name, int length);

    [LibraryImport("user32.dll", EntryPoint = "SetPropW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetProp(nint window, string key, nint value);

    [LibraryImport("user32.dll", EntryPoint = "GetPropW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint GetProp(nint window, string key);

    [LibraryImport("user32.dll", EntryPoint = "RemovePropW", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint RemoveProp(nint window, string key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShowWindowAsync(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
}
