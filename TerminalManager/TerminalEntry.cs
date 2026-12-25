using System.Collections.ObjectModel;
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

internal sealed class TabEntry(TerminalEntry window, TerminalTab tab) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    internal TerminalEntry Window { get; } = window;

    internal string Id => tab.Id;

    public string Title => tab.Title;

    public bool Selected => tab.Selected;

    public string Location => tab.Location?.Label ?? string.Empty;

    public ActivityStatus Status { get; private set; }

    public string Model { get; private set; } = string.Empty;

    public string Description => $"{Model} {Location}".Trim();

    internal void Update(TerminalTab snapshot, IEnumerable<CopilotActivity> activities)
    {
        var sessions = activities.Where(activity => activity.TabId == Id).ToArray();
        var status = TerminalEntry.EffectiveStatus(sessions);
        string model = string.Join(", ", sessions.Select(session => session.ModelLabel)
            .Where(name => name.Length != 0).Distinct(StringComparer.Ordinal));
        if (tab == snapshot && Status == status && Model == model)
        {
            return;
        }

        tab = snapshot;
        Status = status;
        Model = model;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

internal sealed class CopilotActivity(string initialTitle, ActivityStatus status)
{
    internal ActivityStatus Status { get; set; } = status;

    internal string? Folder { get; set; }

    internal string? SessionId { get; set; }

    internal string Model { get; set; } = string.Empty;

    internal string ReasoningEffort { get; set; } = string.Empty;

    internal string ModelLabel => Model.Length == 0 || ReasoningEffort.Length == 0 ? Model : $"{Model} ({ReasoningEffort})";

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

internal sealed class TerminalEntry(WindowsTerminal terminal, string title, DateTimeOffset? created = null)
    : INotifyPropertyChanged
{
    private readonly List<CopilotActivity> activities = [];
    private IReadOnlyList<TerminalTab> snapshot = [];
    private bool refreshing;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal WindowsTerminal Terminal { get; } = terminal;

    internal string Title { get; private set; } = title;

    public string DisplayTitle => Title.Length == 0 ? "Untitled window" : Title;

    public TabLocation? SelectedLocation { get; private set; }

    public string TimeLabel { get; } = created is { } started
        ? $"Created {started.LocalDateTime:yyyy-MM-dd HH:mm}"
        : $"Synced {DateTime.Now:yyyy-MM-dd HH:mm}";

    public ActivityStatus Status { get; private set; }

    public ObservableCollection<TabEntry> Tabs { get; } = [];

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
            // A CLI connecting mid-read may belong to a tab missing from this snapshot.
            var connections = activities.ToArray();
            var folders = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var activity in connections)
            {
                if (activity.TabId is not null && (activity.Folder is not null || !folders.ContainsKey(activity.TabId)))
                {
                    folders[activity.TabId] = activity.Folder;
                }
            }

            var current = await Task.Run(() => TabReader.Read(Terminal.Handle, snapshot, folders)).ConfigureAwait(true);
            if (current.Count != 0)
            {
                snapshot = current;
                var location = snapshot.FirstOrDefault(tab => tab.Selected)?.Location;
                if (SelectedLocation != location)
                {
                    SelectedLocation = location;
                    Notify(nameof(SelectedLocation));
                }

                foreach (var activity in connections)
                {
                    activity.Bind(snapshot);
                }
            }

            string message = snapshot.Count == 0 ? "Tab details unavailable" : string.Empty;
            if (PreviewMessage != message)
            {
                PreviewMessage = message;
                Notify(nameof(PreviewMessage));
            }

            UpdateActivity();
        }
        finally
        {
            refreshing = false;
        }
    }

    internal void Connect(CopilotActivity activity)
    {
        activities.Add(activity);
        UpdateActivity();
    }

    internal void Disconnect(CopilotActivity activity)
    {
        activities.Remove(activity);
        UpdateActivity();
    }

    internal void UpdateActivity()
    {
        var status = EffectiveStatus(activities);
        if (Status != status)
        {
            Status = status;
            Notify(nameof(Status));
        }

        // Retain each button across title and activity changes, including during a click.
        for (int i = 0; i < snapshot.Count; i++)
        {
            var tab = snapshot[i];
            var row = Tabs.FirstOrDefault(item => item.Id == tab.Id);
            if (row is null)
            {
                row = new TabEntry(this, tab);
                Tabs.Insert(i, row);
            }
            else if (Tabs[i] != row)
            {
                Tabs.Move(Tabs.IndexOf(row), i);
            }

            row.Update(tab, activities);
        }

        while (Tabs.Count > snapshot.Count)
        {
            Tabs.RemoveAt(Tabs.Count - 1);
        }
    }

    internal static ActivityStatus EffectiveStatus(IEnumerable<CopilotActivity> sources) =>
        sources.Select(activity => activity.Status).DefaultIfEmpty().Max();

    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
