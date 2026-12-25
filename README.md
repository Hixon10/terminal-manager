# Terminal Manager

A light WPF sidebar for new and existing Windows Terminal windows. Requires
Windows 11, the stable Microsoft Windows Terminal app, and the .NET 11 SDK
with the Windows desktop runtime. Open TerminalManager.slnx in Rider to edit it.

<img width="704" height="443" alt="Terminal manager" src="https://github.com/user-attachments/assets/6cd7ed6e-a93a-476f-a884-8f8aa8083355" />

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
2. Click a window header to bring it forward without changing tabs. The read-only timestamp beside the name shows when the window was **Created** or **Synced**. The gray line below shows the active tab's folder and Git branch, for example **(Q:\src\terminal-manager - develop)**.
3. Create and reorder tabs in Windows Terminal. The indented rows follow its tab order and titles. Each shows its own status, folder, branch and Copilot model when available. The highlighted **Active tab** is the one selected in that window. Click any row to switch directly to that tab.
4. Drag a window header to move the whole group. Right-click it to rename just your label, insert a window after it, or close it. **Esc** cancels editing.
5. The **X** on a tab closes just that tab; the one on a header closes the window. Both use Windows Terminal's normal close behavior. If you cancel a confirmation, the row stays.
6. The manager starts maximized. The list grows to fit names and paths on the left, leaving a blank light background on the right. Longer text wraps. Scroll through the groups without moving the new-window controls. Restore the window to resize it normally.

Windows launches Terminal separately with a fresh environment. A short-lived
helper identifies the exact window, then exits. Closing the manager does not
close any terminals. Labels, ordering and tracked windows are memory-only:
reopening the manager starts an empty list.

## Sync open windows

Click **Sync** to add existing Windows Terminal windows, including minimized
windows and ones left open when the manager exited. New groups appear at the
bottom with the current window title as their initial label. Sync skips windows
already listed, preserving their labels and order. Windows that closed during
discovery or are inaccessible (for example, elevated) may be skipped.

Sync does not launch, restore or switch terminals. Running commands keep going.
Use it again after restarting the manager; it cannot reopen closed terminals or
recover previous manager labels.

Windows Terminal exposes which tab is selected, but not each shell's working
directory. The manager recognizes the standard PowerShell and Command Prompt
prompts and remembers each tab's last observed folder while a command runs or
the tab is in the background. After Sync, a background shell's folder may be
blank until you select that tab. Custom prompts that hide the path may leave it
unavailable. The manager reads local Git HEAD files, including linked worktrees.
Outside Git or in detached HEAD state it shows just the folder.

## Copilot CLI status

The installer adds a user extension under
%COPILOT_HOME%\extensions\terminal-manager (by default
%USERPROFILE%\.copilot\extensions\terminal-manager). To skip it, use
**.\Install.ps1 -WithoutCopilot**. The installer does not change CLI settings or approvals.

In any Windows Terminal tab, start **copilot --experimental** and approve the
**terminal-manager** extension if prompted. If experimental features are
already enabled, start Copilot normally. Use **/extensions** to check its status.

The extension tracks activity even when the manager is closed. It reconnects
automatically and reports current state once you add the window with **Sync**.
Sessions started without the updated extension cannot report missed events;
start new Copilot sessions with it enabled for reliable status.

Red means a question or approval is pending. Otherwise, green means at least
one Copilot session is working. Gray means no reported work, including shells
without the extension. Each window shows the highest-priority status across
its tabs: blocked, then running, then idle. The extension sends the CLI process
ID and status bytes through a local, current-user pipe. Only for a tracked
window does the manager request the session ID, folder, model and reasoning
effort. These stay in memory. The extension never sends prompts, tool arguments
or output. The model badge includes the effort when set and shows the model ID
instead of the display name if the model catalog is unavailable.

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

The desktop check requires Git, Node.js, a published build, an interactive desktop
and no running manager. It opens real shell tabs, checks selection, closing,
folders and branches, and uses a simulated Copilot session to check Sync and
reconnection after terminating its own manager process. Sync lists other open
terminals too; the check only closes its own windows. Run **.\Tests\Desktop.ps1 -ManyTabs**
to also check scrolling and tab selection with five windows of six tabs each.
