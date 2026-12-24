# Terminal Manager

A light WPF sidebar for the Windows Terminal windows you open from it. Requires
Windows 11, the stable Microsoft Windows Terminal app, and the .NET 11 SDK
with the Windows desktop runtime. Open TerminalManager.slnx in Rider to edit it.

<img width="647" height="457" alt="terminal-manager-ui" src="https://github.com/user-attachments/assets/50bfff4f-fbe2-47ca-a175-b313ee0a1915" />

---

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
2. Click a window header to bring it forward without changing tabs. The gray line shows the active tab's folder and Git branch, for example **(Q:\src\terminal-manager - develop)**. Hover for the creation time and tab summary.
3. Create and reorder tabs in Windows Terminal. The indented rows follow its tab order and titles. Each shows its own status, folder, branch and Copilot model when available. The highlighted **Active tab** is the one selected in that window. Click any row to switch directly to that tab.
4. Drag a window header to move the whole group. Right-click it to rename just your label, insert a window after it, or close it. **Esc** cancels editing.
5. The **X** on a tab closes just that tab; the one on a header closes the window. Both use Windows Terminal's normal close behavior. If you cancel a confirmation, the row stays.
6. The manager starts maximized. The list grows to fit names and paths on the left, leaving a blank light background on the right. Longer text wraps. Scroll through the groups without moving the new-window controls. Restore the window to resize it normally.

Windows launches Terminal separately with a fresh environment. A short-lived
helper identifies the exact window, then exits. Closing the manager does not
close any terminals. Labels, ordering and tracked windows are memory-only:
reopening the manager starts an empty list.

Windows Terminal exposes which tab is selected, but not each shell's working
directory. The manager recognizes the standard PowerShell and Command Prompt
prompts and remembers each tab's last observed folder while a command runs or
the tab is in the background. Custom prompts that hide the path may leave it
unavailable. The manager reads local Git HEAD files, including linked worktrees.
Outside Git or in detached HEAD state it shows just the folder.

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
without the extension. Each window shows the highest-priority status across
its tabs: blocked, then running, then idle. The extension sends the CLI process
ID and status bytes through a local, current-user pipe. For a managed window it
also reports the session folder and selected model at startup and when they
change, never prompts, tool arguments or output. If the model catalog is
unavailable, the badge shows the model ID instead of the display name.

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

The desktop check requires Git, a published build, an interactive desktop and no
running manager. It opens real shell tabs, checks selection, closing, folder and
branch changes, sends simulated Copilot statuses and models, and terminates its
own manager process to check shell independence. Run **.\Tests\Desktop.ps1 -ManyTabs**
to also check scrolling and tab selection with five windows of six tabs each.
