using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TerminalManager;

// These values also define the one-byte status sent by the CLI extension.
internal enum ActivityStatus : byte
{
    Idle,
    Running,
    Blocked,
}

internal sealed record TabPreview(string Title, ActivityStatus Status);

internal sealed class CopilotActivity(string initialTitle, ActivityStatus status)
{
    internal ActivityStatus Status { get; set; } = status;

    internal string? TabId { get; private set; }

    internal void Bind(IReadOnlyList<TerminalTab> tabs)
    {
        if (TabId is not null || tabs.Count == 0)
        {
            return;
        }

        // Match the console title at connection time, then keep the UIA identity
        // across Copilot title changes, tab switches and tab reordering.
        if (tabs.Count == 1)
        {
            TabId = tabs[0].Id;
            return;
        }

        var matches = tabs.Where(tab => tab.Title == initialTitle).ToArray();
        TabId = matches.Length == 1 ? matches[0].Id :
            tabs.FirstOrDefault(tab => tab.Selected && (matches.Length == 0 || tab.Title == initialTitle))?.Id;
    }
}

internal sealed class TerminalEntry(WindowsTerminal terminal, string title, DateTimeOffset created)
    : INotifyPropertyChanged
{
    private readonly List<CopilotActivity> activities = [];
    private IReadOnlyList<TerminalTab> tabs = [];
    private bool refreshing;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal WindowsTerminal Terminal { get; } = terminal;

    internal string Title { get; private set; } = title;

    public string DisplayTitle => Title.Length == 0 ? "Untitled window" : Title;

    public DateTime Created { get; } = created.LocalDateTime;

    public ActivityStatus Status { get; private set; }

    public IReadOnlyList<TabPreview> Preview { get; private set; } = [];

    public string PreviewMessage { get; private set; } = "Reading tabs...";

    public bool Moving
    {
        get;
        set
        {
            field = value;
            Notify();
        }
    }

    internal void Rename(string name)
    {
        Title = name;
        Notify(nameof(DisplayTitle));
    }

    internal async Task RefreshTabsAsync()
    {
        if (refreshing || !Terminal.IsOpen)
        {
            return;
        }

        refreshing = true;
        try
        {
            var snapshot = await Task.Run(() => TabReader.Read(Terminal.Handle)).ConfigureAwait(true);
            if (snapshot.Count != 0)
            {
                tabs = snapshot;
                foreach (var activity in activities)
                {
                    activity.Bind(tabs);
                }
            }

            PreviewMessage = tabs.Count == 0 ? "Tab details unavailable" : string.Empty;
            Notify(nameof(PreviewMessage));
            UpdateStatus();
        }
        finally
        {
            refreshing = false;
        }
    }

    internal void Connect(CopilotActivity activity)
    {
        activities.Add(activity);
        UpdateStatus();
    }

    internal void Disconnect(CopilotActivity activity)
    {
        activities.Remove(activity);
        UpdateStatus();
    }

    internal void UpdateStatus()
    {
        var status = EffectiveStatus(activities);
        if (Status != status)
        {
            Status = status;
            Notify(nameof(Status));
        }

        var preview = tabs.Select(tab => new TabPreview(tab.Title,
            EffectiveStatus(activities.Where(activity => activity.TabId == tab.Id)))).ToArray();
        if (!Preview.SequenceEqual(preview))
        {
            Preview = preview;
            Notify(nameof(Preview));
        }
    }

    internal static ActivityStatus EffectiveStatus(IEnumerable<CopilotActivity> sources) =>
        sources.Select(activity => activity.Status).DefaultIfEmpty().Max();

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
