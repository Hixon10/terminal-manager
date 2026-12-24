using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace TerminalManager;

internal sealed record TerminalTab(string Id, string Title, bool Selected);

internal static class TabReader
{
    internal static IReadOnlyList<TerminalTab> Read(nint handle)
    {
        try
        {
            var root = AutomationElement.FromHandle(handle);
            var tabs = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            var result = new List<TerminalTab>(tabs.Count);
            foreach (AutomationElement tab in tabs)
            {
                result.Add(new TerminalTab(string.Join('.', tab.GetRuntimeId()), tab.Current.Name,
                    tab.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty) is true));
            }

            return result;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
            or COMException or UnauthorizedAccessException or ArgumentException)
        {
            // A tab or the whole window can disappear during a UI Automation query.
            return [];
        }
    }
}
