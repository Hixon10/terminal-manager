using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TerminalManager;

internal sealed partial class MainWindow : Window, IDisposable
{
    private readonly ObservableCollection<TerminalEntry> entries = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private TerminalEntry? renameTarget;
    private TerminalEntry? insertAfter;
    private TerminalEntry? pressed;
    private Point dragStart;

    internal MainWindow()
    {
        InitializeComponent();
        Windows.ItemsSource = entries;
        timer.Tick += RefreshWindows;
        SetEditor();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled)
        {
            return;
        }

        Editor.Focus();
        timer.Start();
        var listener = new CopilotListener(entries);
        try
        {
            await listener.ListenAsync(lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError("Cannot listen for Copilot status. " + ex.Message);
        }
    }

    public void Dispose()
    {
        timer.Stop();
        lifetime.Cancel();
        lifetime.Dispose();
        foreach (var entry in entries)
        {
            entry.Terminal.Dispose();
        }
    }

    internal void ShowManager()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndDrag();
            SetEditor();
            e.Handled = true;
        }
    }

    private async void EditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SubmitAsync(Shell.WindowsPowerShell).ConfigureAwait(true);
        }
    }

    private void SetEditor(TerminalEntry? rename = null, TerminalEntry? after = null)
    {
        if (!EditorBar.IsEnabled)
        {
            return;
        }

        renameTarget = rename;
        insertAfter = after;
        Cancel.Visibility = Visibility.Visible;
        SyncResult.Visibility = Visibility.Collapsed;
        ErrorMessage.Visibility = Visibility.Collapsed;
        EditHint.Visibility = rename is null && after is null ? Visibility.Collapsed : Visibility.Visible;
        EditMessage.Text = rename is not null ? "Rename window" : $"New window after {after?.DisplayTitle}";
        Editor.Text = rename?.Title ?? string.Empty;
        Submit.Content = rename is null ? "\uE710" : "\uE73E";
        string action = rename is null ? "New Windows PowerShell window (Ctrl+T)" : "Save name";
        Submit.ToolTip = action;
        System.Windows.Automation.AutomationProperties.SetName(Submit, action);
        ShellButton.Visibility = rename is null ? Visibility.Visible : Visibility.Collapsed;
        Editor.Focus();
        Editor.SelectAll();
    }

    private void NewAfter(object sender, RoutedEventArgs e) => SetEditor(after: Entry(sender));

    private void Rename(object sender, RoutedEventArgs e) => SetEditor(rename: Entry(sender));

    private void CancelEdit(object sender, RoutedEventArgs e) => SetEditor();

    private void ShowShellMenu(object sender, RoutedEventArgs e)
    {
        ShellButton.ContextMenu.PlacementTarget = ShellButton;
        ShellButton.ContextMenu.IsOpen = true;
    }

    private async void SubmitDefault(object sender, RoutedEventArgs e) =>
        await SubmitAsync(Shell.WindowsPowerShell).ConfigureAwait(true);

    private async void SubmitCommandPrompt(object sender, RoutedEventArgs e) =>
        await SubmitAsync(Shell.CommandPrompt).ConfigureAwait(true);

    private async void SyncWindows(object sender, RoutedEventArgs e)
    {
        SyncResult.Visibility = Visibility.Collapsed;
        ErrorMessage.Visibility = Visibility.Collapsed;
        List<nint> handles;
        try
        {
            handles = WindowsTerminal.FindOpenWindows();
        }
        catch (Win32Exception ex)
        {
            ShowError("Cannot find Windows Terminal windows. " + ex.Message);
            return;
        }

        var refreshes = new List<Task>();
        int skipped = 0;
        foreach (nint handle in handles)
        {
            if (entries.Any(item => item.Terminal.Handle == handle && item.Terminal.IsOpen))
            {
                continue;
            }

            WindowsTerminal? terminal = null;
            try
            {
                terminal = new WindowsTerminal(handle);
                string name = Native.GetWindowTitle(handle).Trim();
                if (!terminal.IsOpen)
                {
                    skipped++;
                    continue;
                }

                var entry = new TerminalEntry(terminal, name);
                entries.Add(entry);
                terminal = null;
                refreshes.Add(entry.RefreshTabsAsync());
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
            {
                // A window may have closed or be running as administrator.
                skipped++;
            }
            finally
            {
                terminal?.Dispose();
            }
        }

        SyncResult.Text = refreshes.Count switch
        {
            0 => "No new windows added.",
            1 => "Added 1 window.",
            _ => $"Added {refreshes.Count} windows.",
        };
        if (skipped != 0)
        {
            SyncResult.Text += $" Unavailable or elevated: {skipped}.";
        }

        SyncResult.Visibility = Visibility.Visible;
        await Task.WhenAll(refreshes).ConfigureAwait(true);
    }

    private async Task SubmitAsync(Shell shell)
    {
        if (!EditorBar.IsEnabled)
        {
            return;
        }

        string name = Editor.Text.Trim();
        if (renameTarget is not null)
        {
            renameTarget.Rename(name);
            SetEditor();
            return;
        }

        var after = insertAfter;
        var created = DateTimeOffset.Now;
        EditorBar.IsEnabled = false;
        Cancel.Visibility = Visibility.Collapsed;
        SyncResult.Visibility = Visibility.Collapsed;
        ErrorMessage.Visibility = Visibility.Collapsed;
        EditMessage.Text = "Opening Windows Terminal...";
        EditHint.Visibility = Visibility.Visible;
        WindowsTerminal? terminal = null;
        try
        {
            terminal = await WindowsTerminal.OpenAsync(shell, lifetime.Token).ConfigureAwait(true);
            if (lifetime.IsCancellationRequested)
            {
                return;
            }

            var entry = new TerminalEntry(terminal, name, created);
            int anchor = after is null ? -1 : entries.IndexOf(after);
            int index = anchor < 0 ? entries.Count : anchor + 1;
            entries.Insert(index, entry);
            terminal = null; // Ownership passed to the list until this window is removed.
            EditorBar.IsEnabled = true;
            SetEditor();
            await entry.RefreshTabsAsync().ConfigureAwait(true);
            await Dispatcher.InvokeAsync(() =>
                (Windows.ItemContainerGenerator.ContainerFromItem(entry) as FrameworkElement)?.BringIntoView(),
                DispatcherPriority.Loaded);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or COMException or
            IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            EditorBar.IsEnabled = true;
            SetEditor(after: after is not null && entries.Contains(after) ? after : null);
            Editor.Text = name;
            Editor.SelectAll();
            ShowError(ex is OperationCanceledException
                ? "Could not identify the new terminal. Any window that opened was left alone."
                : "Cannot open Windows Terminal. " + ex.Message);
        }
        finally
        {
            terminal?.Dispose();
        }
    }

    private void ShowError(string message)
    {
        ErrorMessage.Text = message;
        ErrorMessage.Visibility = Visibility.Visible;
    }

    private static TerminalEntry Entry(object sender) => (TerminalEntry)((FrameworkElement)sender).DataContext;

    private void ActivateTerminal(object sender, RoutedEventArgs e)
    {
        ErrorMessage.Visibility = Visibility.Collapsed;
        if (!Entry(sender).Terminal.Activate())
        {
            ShowError("Windows could not bring this terminal to the foreground.");
        }
    }

    private void CloseTerminal(object sender, RoutedEventArgs e)
    {
        var terminal = Entry(sender).Terminal;
        terminal.Activate();
        if (!terminal.RequestClose() && terminal.IsOpen)
        {
            ShowError("Windows could not send the close request.");
        }
    }

    private async void ActivateTab(object sender, RoutedEventArgs e) =>
        await InvokeTabAsync(sender, close: false).ConfigureAwait(true);

    private async void CloseTab(object sender, RoutedEventArgs e) =>
        await InvokeTabAsync(sender, close: true).ConfigureAwait(true);

    private async Task InvokeTabAsync(object sender, bool close)
    {
        ErrorMessage.Visibility = Visibility.Collapsed;
        var tab = (TabEntry)((FrameworkElement)sender).DataContext;
        var entry = tab.Window;
        string id = tab.Id;
        bool activationFailed = !close && !entry.Terminal.Activate();
        nint manager = close ? new WindowInteropHelper(this).Handle : 0;
        bool keepVisible = close && !Topmost && Native.GetForegroundWindow() == manager;
        bool invoked;
        try
        {
            // Keep Terminal from flashing over the manager during its native focus change.
            if (keepVisible)
            {
                Topmost = true;
            }

            invoked = await Task.Run(() => TabReader.TryInvoke(entry.Terminal, id, close, manager)).ConfigureAwait(true);
        }
        finally
        {
            if (keepVisible)
            {
                Topmost = false;
            }
        }

        await entry.RefreshTabsAsync().ConfigureAwait(true);
        if (!invoked && entry.Terminal.IsOpen && entry.Tabs.Contains(tab))
        {
            ShowError(close ? "Windows Terminal could not close this tab." : "Windows Terminal could not select this tab.");
        }
        else if (activationFailed && entry.Terminal.IsOpen)
        {
            ShowError("Windows could not bring this terminal to the foreground.");
        }
    }

    private async void RefreshWindows(object? sender, EventArgs e)
    {
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (entry.Terminal.IsOpen)
            {
                continue;
            }

            if (entry == pressed)
            {
                EndDrag();
            }

            if (entry == renameTarget || entry == insertAfter)
            {
                SetEditor();
            }

            entries.RemoveAt(i);
            entry.Terminal.Dispose();
        }

        await Task.WhenAll(entries.Select(entry => entry.RefreshTabsAsync())).ConfigureAwait(true);
    }

    private void PositionPreview(object sender, ToolTipEventArgs e)
    {
        var row = (FrameworkElement)sender;
        var tooltip = (ToolTip)row.ToolTip;
        double space = WindowState == WindowState.Maximized ? ActualWidth - row.ActualWidth - 48 : 640;
        bool below = space < 300;
        tooltip.Placement = below ? PlacementMode.Bottom : PlacementMode.Right;
        tooltip.HorizontalOffset = below ? 0 : 6;
        tooltip.MaxWidth = below ? row.ActualWidth : Math.Min(640, space);
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        pressed = Entry(sender);
        dragStart = e.GetPosition(Scroller);
    }

    private void DragWindow(object sender, MouseEventArgs e)
    {
        if (pressed is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Point point = e.GetPosition(Scroller);
        if (!pressed.Moving)
        {
            if (Math.Abs(point.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance ||
                !Scroller.CaptureMouse())
            {
                return;
            }

            pressed.Moving = true;
            Scroller.Cursor = Cursors.SizeNS;
        }

        if (point.Y < 18)
        {
            Scroller.LineUp();
        }
        else if (point.Y > Scroller.ActualHeight - 18)
        {
            Scroller.LineDown();
        }

        int current = entries.IndexOf(pressed);
        // Wrapped names and paths give rows different heights. Count the other
        // rows whose midpoint the pointer has passed.
        int next = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (i == current)
            {
                continue;
            }

            if (Windows.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement row ||
                e.GetPosition(row).Y < row.ActualHeight / 2)
            {
                break;
            }

            next++;
        }

        if (current >= 0 && current != next)
        {
            entries.Move(current, next);
        }
    }

    private void FinishDrag(object sender, MouseButtonEventArgs e)
    {
        if (pressed?.Moving == true)
        {
            e.Handled = true;
        }

        EndDrag();
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == Scroller)
        {
            EndDrag();
        }
    }

    private void EndDrag()
    {
        if (pressed is not null)
        {
            pressed.Moving = false;
            pressed = null;
        }

        Scroller.Cursor = null;
        if (Scroller.IsMouseCaptured)
        {
            Scroller.ReleaseMouseCapture();
        }
    }
}
