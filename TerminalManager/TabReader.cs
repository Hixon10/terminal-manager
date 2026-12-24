using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace TerminalManager;

internal sealed record TerminalTab(string Id, string Title, bool Selected, TabLocation? Location);

internal static class TabReader
{
    internal static IReadOnlyList<TerminalTab> Read(nint handle, IReadOnlyList<TerminalTab> previous,
        IReadOnlyDictionary<string, string?> copilotFolders, bool preview)
    {
        try
        {
            var root = AutomationElement.FromHandle(handle);
            var tabs = ReadHeaders(root);
            var result = new List<TerminalTab>(tabs.Count);
            foreach (AutomationElement tab in tabs)
            {
                string id = string.Join('.', tab.GetRuntimeId());
                bool selected = tabs.Count == 1 || tab.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty) is true;
                var location = previous.FirstOrDefault(item => item.Id == id)?.Location;
                if (!copilotFolders.TryGetValue(id, out string? folder) && selected)
                {
                    folder = ReadShellFolder(root);
                    if (folder is not null && tabs.Count > 1 &&
                        tab.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is not true)
                    {
                        // The user switched tabs between reading the headers and the prompt.
                        return [];
                    }
                }

                // Windows Terminal exposes the text of only the selected tab. Keep
                // the last prompt for background tabs and while a command is running.
                folder ??= location?.Folder;
                if (folder is not null && (selected || preview || folder != location?.Folder))
                {
                    location = TabLocation.Read(folder);
                }

                result.Add(new TerminalTab(id, tab.Cached.Name, selected, location));
            }

            return result;
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            // A tab or the whole window can disappear during a UI Automation query.
            return [];
        }
    }

    private static AutomationElementCollection ReadHeaders(AutomationElement root)
    {
        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        cache.Add(SelectionItemPattern.IsSelectedProperty);
        using var scope = cache.Activate();
        return root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
    }

    private static string? ReadShellFolder(AutomationElement root)
    {
        try
        {
            var terminal = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty, "TermControl"));
            if (terminal is null || !terminal.TryGetCurrentPattern(TextPattern.Pattern, out object pattern))
            {
                return null;
            }

            var caret = ((TextPattern)pattern).GetSelection().FirstOrDefault();
            const TextPatternRangeEndpoint start = TextPatternRangeEndpoint.Start;
            const TextPatternRangeEndpoint end = TextPatternRangeEndpoint.End;
            if (caret is null || caret.CompareEndpoints(start, caret, end) != 0)
            {
                return null;
            }

            // Only inspect the path before '>' on the current PS or cmd prompt.
            caret.ExpandToEnclosingUnit(TextUnit.Line);
            string prefix = caret.GetText(3);
            bool powerShell = prefix == "PS ";
            if (!powerShell && !IsDrivePath(prefix))
            {
                return null;
            }

            var delimiter = caret.FindText(">", backward: false, ignoreCase: false);
            if (delimiter is null)
            {
                return null;
            }

            caret.MoveEndpointByRange(end, delimiter, start);
            string prompt = caret.GetText(-1);
            string folder = powerShell ? prompt[3..] : prompt;
            return IsDrivePath(folder) ? folder : null;
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            return null;
        }
    }

    private static bool IsDrivePath(string value) =>
        value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] == '\\';

    private static bool Unavailable(Exception ex) => ex is ElementNotAvailableException or InvalidOperationException
        or COMException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
