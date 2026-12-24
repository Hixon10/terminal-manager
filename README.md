# Terminal Manager

A light WPF sidebar for the Windows Terminal windows you open from it. Requires
Windows 11, the stable Microsoft Windows Terminal app, and the .NET 11 SDK
with the Windows desktop runtime. Open TerminalManager.slnx in Rider to edit it.

## Start

From PowerShell in Q:\src\terminal-manager:

~~~powershell
.\Build.ps1
.\Install.ps1
~~~

Open **Terminal Manager** from Start and pin it to the taskbar if desired.
To try the app without installing anything, run
~~~powershell
.\internalstate\app\TerminalManager.exe
~~~

1. In the manager, press **Ctrl+T**, optionally type a label, and press **Enter** or click **+** for Windows PowerShell. The arrow also offers Command Prompt. New terminals open maximized.
2. Create more tabs in Windows Terminal as usual. Click a manager row to restore and activate its window. Hover for the local creation time, current tab titles and statuses.
3. Drag a row to reorder it. Right-click to rename, insert a window after it, or close it. **Esc** cancels editing.
4. The close button asks Windows Terminal to close normally. If Terminal asks for confirmation and you cancel, the row stays.
5. The manager starts maximized. The list stays narrow on the left, with a blank light background covering the rest of the desktop. Restore the window to resize it normally.

Windows launches Terminal separately with a fresh environment. A short-lived
helper identifies the exact window, then exits. Closing the manager does not
close any terminals. Labels, ordering and tracked windows are memory-only:
reopening the manager starts an empty list.

## Copilot CLI status

The installer adds a user extension under
%COPILOT_HOME%\extensions\terminal-manager (by default
%USERPROFILE%\.copilot\extensions\terminal-manager). To skip it, use
**.\Install.ps1 -WithoutCopilot**. The installer does not change CLI settings or approvals.

In a managed tab, start **copilot --experimental** and approve the
**terminal-manager** extension if prompted. If experimental features are
already enabled, start Copilot normally. Use **/extensions** to check its status.

Red means a question or approval is pending. Otherwise, green means at least
one Copilot session is working. Gray means no reported work, including shells
without the extension. The extension sends only the CLI process ID and status
bytes through a local, current-user pipe, never prompts, tool arguments or output.

The manager reads tab labels through Windows UI Automation. It matches a new
CLI session to a tab by console title, using the selected tab to break ties,
then follows the tab's UI Automation identity. Identical titles during a tab
switch can make the individual match ambiguous. The window status is computed
from the window handle independently of that match.

## Remove or rebuild

Close the manager first. Unpin it manually if pinned.

~~~powershell
.\Uninstall.ps1
.\Clean.ps1
~~~

Uninstall removes the Start shortcut and the installed extension files. Clean
removes build outputs under internalstate. To rebuild, run the two Start commands again.

## Development checks

~~~powershell
dotnet format .\TerminalManager.slnx --verify-no-changes
node --test .\Tests\Copilot.test.mjs
.\Tests\Desktop.ps1
~~~

The desktop check requires a published build, an interactive desktop and no
running manager. It opens real test windows, sends simulated Copilot statuses
and terminates its own manager process to check shell independence.
