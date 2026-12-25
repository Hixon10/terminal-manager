using namespace System.Windows.Automation
using namespace System.IO.Pipes

param([switch] $ManyTabs)

# Run explicitly on an interactive Windows desktop after Build.ps1.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type -Name Windows -Namespace DesktopTest -MemberDefinition @'
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
'@
$exe = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\internalstate\app\TerminalManager.exe')).Path
if (Get-Process -Name TerminalManager -ErrorAction SilentlyContinue) { throw 'Close Terminal Manager before running this test.' }

function Wait-For($description, [scriptblock] $condition) {
    $end = [DateTime]::UtcNow.AddSeconds(16)
    do {
        $result = & $condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $end)
    throw "Timed out: $description"
}

function Find-Control($property, $value, $root = $ui) {
    $root.FindFirst([TreeScope]::Descendants, [PropertyCondition]::new($property, $value))
}

function Invoke-Control($element) {
    $element.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}

function Find-Row($name) {
    Find-Control ([AutomationElement]::NameProperty) $name
}

function Expect-WindowTime($name, $kind) {
    [void](Wait-For "$kind time inside the window header" {
        $header = Find-Row $name
        $time = Find-Control ([AutomationElement]::AutomationIdProperty) 'WindowTime' $header
        $time -and $time.Current.Name -match "^$kind \d{4}-\d{2}-\d{2} \d{2}:\d{2}$" -and
            $time.Current.BoundingRectangle.Width -gt 0 -and $header.Current.BoundingRectangle.Contains($time.Current.BoundingRectangle)
    })
}

function Open-TestWindow($name, [string] $shell) {
    $editor = Find-Control ([AutomationElement]::AutomationIdProperty) 'Editor'
    $editor.GetCurrentPattern([ValuePattern]::Pattern).SetValue($name)
    $before = @(Get-Process -Name $shell -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    if ($shell -eq 'cmd') {
        Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'ShellButton')
        $menuItem = Wait-For 'Command Prompt menu item' {
            $condition = [PropertyCondition]::new([AutomationElement]::ProcessIdProperty, $manager.Id)
            foreach ($window in [AutomationElement]::RootElement.FindAll([TreeScope]::Children, $condition)) {
                $item = Find-Control ([AutomationElement]::NameProperty) 'Command Prompt' $window
                if ($item) { return $item }
            }
        }
        Invoke-Control $menuItem
    } else {
        Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'Submit')
    }

    # Only consider shells created by this launch, not other terminals on the desktop.
    $shellProcessId = Wait-For "$shell startup" {
        $filter = "Name='$shell.exe' AND CommandLine LIKE '%TerminalManager.exe%--probe%'"
        $candidate = @(Get-CimInstance Win32_Process -Filter $filter -Property ProcessId, CommandLine |
            Where-Object { $_.ProcessId -notin $before -and $_.CommandLine.Contains($exe) })
        if ($candidate.Count -eq 1) { $candidate[0].ProcessId }
    }
    $hwnd = Register-TestWindow $shellProcessId
    [void](Wait-For "maximized $shell window" { [DesktopTest.Windows]::IsZoomed($hwnd) })
    $label = if ($name) { $name } else { 'Untitled window' }
    [void](Wait-For "list entry for $label" {
        $errorLabel = Find-Control ([AutomationElement]::AutomationIdProperty) 'ErrorMessage'
        if ($errorLabel -and $errorLabel.Current.Name) { throw $errorLabel.Current.Name }
        Find-Row $label
    })
    return $shellProcessId
}

function Register-TestWindow($shellProcessId) {
    $nonce = [guid]::NewGuid().ToString('N')
    $server = [NamedPipeServerStream]::new("TerminalManager.Probe.$nonce", 'In', 1, 'Byte', 'Asynchronous, CurrentUserOnly')
    try {
        $wait = $server.WaitForConnectionAsync()
        $helper = Start-Process -FilePath $exe -ArgumentList '--probe', $nonce, $shellProcessId -PassThru
        if (-not $wait.Wait(5000)) { throw 'Probe did not identify the test shell.' }
        $location = [IO.StreamReader]::new($server).ReadToEnd() | ConvertFrom-Json
        if (-not $helper.WaitForExit(3000)) { throw 'Probe did not exit.' }
    } finally { $server.Dispose() }
    $hwnd = [IntPtr]$location.Handle
    if (-not $hwnd -or [AutomationElement]::FromHandle($hwnd).Current.ClassName -ne 'CASCADIA_HOSTING_WINDOW_CLASS') {
        throw 'Test shell is not in Windows Terminal.'
    }
    $script:owned[$shellProcessId] = $hwnd
    return $hwnd
}

function Connect-Status([uint32] $shellProcessId, [byte] $state) {
    # Match the duplex connection opened by Node's net.createConnection.
    $client = [NamedPipeClientStream]::new('.', 'TerminalManager.Copilot.v1', 'InOut', 'Asynchronous')
    $client.Connect(2000)
    $client.Write([BitConverter]::GetBytes($shellProcessId), 0, 4)
    $client.WriteByte($state)
    $request = [byte[]]::new(1)
    foreach ($kind in 0xFF, 0xFE, 0xFD, 0xFC) {
        $read = $client.ReadAsync($request, 0, 1)
        if (-not $read.Wait(5000) -or $read.Result -ne 1 -or $request[0] -ne $kind) {
            $client.Dispose()
            throw "Missing managed session request: $kind"
        }
    }
    return $client
}

function Expect-Status($state, $name = $title) {
    [void](Wait-For "$state for $name" { (Find-Row $name).Current.ItemStatus -eq $state })
}

function Send-Detail($client, [byte] $kind, [string] $value) {
    $bytes = [Text.Encoding]::Unicode.GetBytes($value)
    $client.WriteByte($kind)
    $client.Write([BitConverter]::GetBytes([uint16]$bytes.Length), 0, 2)
    $client.Write($bytes, 0, $bytes.Length)
}

function Expect-Location($label) {
    [void](Wait-For "selected tab location $label" { (Find-Row $title).Current.HelpText -eq $label })
}

function Get-TabButtons($name, $id = 'OpenTab') {
    $group = Find-Row "Tabs in $name"
    if ($group) {
        $group.FindAll([TreeScope]::Descendants, [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $id))
    }
}

function New-TestTab($terminal) {
    $count = $terminal.FindAll([TreeScope]::Descendants, $tabItem).Count
    Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'NewTabButton' $terminal)
    Wait-For 'new tab in test window' {
        $tabs = $terminal.FindAll([TreeScope]::Descendants, $tabItem)
        if ($tabs.Count -eq $count + 1) { $tabs[$count] }
    }
}

function Minimize-TestWindow($window) {
    # Native tab selection can finish activating the window after UIA returns.
    [void](Wait-For 'stable minimized window before the manager action' {
        [void][DesktopTest.Windows]::ShowWindow($window, 6)
        Start-Sleep -Milliseconds 300
        [DesktopTest.Windows]::IsIconic($window)
    })
}

function Close-TestTab($index) {
    $button = @(Get-TabButtons $title 'CloseTab')[$index]
    [void][DesktopTest.Windows]::SetForegroundWindow($handle)
    if ([DesktopTest.Windows]::GetForegroundWindow() -ne $handle) { $ui.SetFocus() }
    [void](Wait-For 'manager in front before closing a tab' { [DesktopTest.Windows]::GetForegroundWindow() -eq $handle })
    $point = [System.Drawing.Point]::new($work.Left + $work.Width / 2, $work.Top + $work.Height / 2)
    Invoke-Control $button
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        $visible = [DesktopTest.Windows]::GetAncestor([DesktopTest.Windows]::WindowFromPoint($point), 2)
        if ($visible -eq $window) { throw 'The terminal appeared over the manager while closing a tab.' }
        Start-Sleep -Milliseconds 10
    } while ($watch.ElapsedMilliseconds -lt 500)
    if ([DesktopTest.Windows]::GetForegroundWindow() -ne $handle) {
        throw 'Closing a tab took focus away from Terminal Manager.'
    }
}

function Test-TabSwitch($window, $client, $firstLabel) {
    $terminal = [AutomationElement]::FromHandle($window)
    $first = $terminal.FindFirst([TreeScope]::Descendants, $tabItem)
    Send-Detail $client 0xFE 'First Model'
    $client.WriteByte(1)
    $second = New-TestTab $terminal
    try {
        [void](Wait-For 'ordered tab rows with distinct selection, models, folders and statuses' {
            $label = (Find-Row $title).Current.HelpText
            $rows = @(Get-TabButtons $title)
            $rows.Count -eq 2 -and $label -and $label -ne $firstLabel -and
                $rows[0].Current.Name -eq $first.Current.Name -and $rows[1].Current.Name -eq $second.Current.Name -and
                $rows[0].Current.ItemType -eq 'Tab' -and $rows[1].Current.ItemType -eq 'Active tab' -and
                $rows[0].Current.ItemStatus -eq 'Running' -and $rows[1].Current.ItemStatus -eq 'Idle' -and
                $rows[0].Current.HelpText -eq "First Model $firstLabel" -and $rows[1].Current.HelpText -eq $label
        })
        Send-Detail $client 0xFE 'Second Model'
        $client.WriteByte(2)
        Expect-Status 'Blocked'
        [void](Wait-For 'model and blocker follow the background tab' {
            $rows = @(Get-TabButtons $title)
            $rows[0].Current.HelpText -eq "Second Model $firstLabel" -and $rows[0].Current.ItemStatus -eq 'Blocked' -and
                $rows[1].Current.ItemStatus -eq 'Idle'
        })
        Invoke-Control (Find-Row $title)
        [void](Wait-For 'window header preserves native selection' {
            $second.GetCurrentPattern([SelectionItemPattern]::Pattern).Current.IsSelected
        })
        Minimize-TestWindow $window
        Invoke-Control (@(Get-TabButtons $title)[0])
        [void](Wait-For 'manager restores the window and selects the first native tab' {
            -not [DesktopTest.Windows]::IsIconic($window) -and $first.GetCurrentPattern([SelectionItemPattern]::Pattern).Current.IsSelected -and
                @(Get-TabButtons $title)[0].Current.ItemType -eq 'Active tab'
        })
        Expect-Location $firstLabel
        $third = New-TestTab $terminal
        [void](Wait-For 'three tabs in the group' { @(Get-TabButtons $title).Count -eq 3 })
        Close-TestTab 1
        [void](Wait-For 'closing the middle tab preserves the other tabs and their order' {
            $tabs = $terminal.FindAll([TreeScope]::Descendants, $tabItem)
            $rows = @(Get-TabButtons $title)
            $tabs.Count -eq 2 -and [Automation]::Compare($first, $tabs[0]) -and [Automation]::Compare($third, $tabs[1]) -and
                $rows.Count -eq 2 -and $rows[0].Current.ItemStatus -eq 'Blocked' -and $rows[1].Current.ItemType -eq 'Active tab'
        })
        Minimize-TestWindow $window
        Close-TestTab 1
        [void](Wait-For 'only the first tab remains' { @(Get-TabButtons $title).Count -eq 1 })
        if (-not [DesktopTest.Windows]::IsIconic($window)) { throw 'Closing a tab restored a minimized terminal.' }
        [void][DesktopTest.Windows]::ShowWindow($window, 9)
        $third = New-TestTab $terminal
        [void](Wait-For 'new tab visible before external close' { @(Get-TabButtons $title).Count -eq 2 })
        $first.GetCurrentPattern([SelectionItemPattern]::Pattern).Select()
        Expect-Location $firstLabel
    } finally {
        foreach ($tab in $terminal.FindAll([TreeScope]::Descendants, $tabItem)) {
            if ([Automation]::Compare($second, $tab) -or ($third -and [Automation]::Compare($third, $tab))) {
                Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'CloseButton' $tab)
            }
        }
    }
    [void](Wait-For 'externally closed tab leaves the manager' { @(Get-TabButtons $title).Count -eq 1 })
    $client.WriteByte(0)
    Write-Host 'PASS: live tab rows, model changes, per-tab status, selection and bidirectional tab close'
}

function Test-Scrolling {
    $extra = [Collections.Generic.List[AutomationElement]]::new()
    try {
        foreach ($i in 1..5) {
            $name = "Activity $i"
            $id = Open-TestWindow $name 'powershell'
            $terminal = [AutomationElement]::FromHandle($owned[$id])
            foreach ($j in 2..6) {
                $extra.Add((New-TestTab $terminal))
            }
            [void](Wait-For "six tab rows in $name" { @(Get-TabButtons $name).Count -eq 6 })
        }

        # Force overflow even on a tall monitor.
        [void][DesktopTest.Windows]::ShowWindow($handle, 9)
        $scroll = $list.GetCurrentPattern([ScrollPattern]::Pattern)
        [void](Wait-For 'vertical overflow without horizontal scrolling' {
            -not [DesktopTest.Windows]::IsZoomed($handle) -and $scroll.Current.VerticallyScrollable -and
                -not $scroll.Current.HorizontallyScrollable
        })
        $editor = Find-Control ([AutomationElement]::AutomationIdProperty) 'Editor'
        $top = $editor.Current.BoundingRectangle.Top
        $scroll.SetScrollPercent(-1, 0)
        [void](Wait-For 'first group at the top' {
            $row = (Find-Row 'Activity 1').Current.BoundingRectangle
            $row.Top -ge $list.Current.BoundingRectangle.Top -and $row.Bottom -le $list.Current.BoundingRectangle.Bottom
        })
        $scroll.SetScrollPercent(-1, 100)
        [void](Wait-For 'last tab fully visible with the editor still fixed' {
            $row = @(Get-TabButtons 'Activity 5')[5].Current.BoundingRectangle
            $row.Width -gt 0 -and $row.Top -ge $list.Current.BoundingRectangle.Top -and
                $row.Bottom -le $list.Current.BoundingRectangle.Bottom -and $editor.Current.BoundingRectangle.Top -eq $top
        })
        $target = $terminal.FindAll([TreeScope]::Descendants, $tabItem)[3]
        Invoke-Control (@(Get-TabButtons 'Activity 5')[3])
        [void](Wait-For 'fourth native tab selected in the last window' {
            $target.GetCurrentPattern([SelectionItemPattern]::Pattern).Current.IsSelected
        })
        Write-Host 'PASS: five windows with six tabs each, scrolling and selection by tab identity'
    } finally {
        foreach ($tab in $extra) {
            Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'CloseButton' $tab)
        }
        [void][DesktopTest.Windows]::ShowWindow($handle, 3)
    }
}

function Start-TestManager {
    $script:manager = Start-Process $exe -PassThru
    [void]$manager.WaitForInputIdle(8000)
    $script:handle = Wait-For 'manager window' { $manager.Refresh(); if ($manager.MainWindowHandle -ne 0) { $manager.MainWindowHandle } }
    # An element obtained before WPF registers its provider stays an empty HWND wrapper.
    $script:ui = Wait-For 'manager controls' {
        $root = [AutomationElement]::FromHandle($handle)
        if (Find-Control ([AutomationElement]::AutomationIdProperty) 'Scroller' $root) { $root }
    }
    $script:list = Find-Control ([AutomationElement]::AutomationIdProperty) 'Scroller'
}

function Get-Headers {
    $list.FindAll([TreeScope]::Descendants, [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'WindowHeader'))
}

function Sync-TestWindow($name, $state, $count) {
    Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'SyncButton')
    [void](Wait-For "synced tabs, folder, model and $state status" {
        $rows = @(Get-TabButtons $name)
        $rows.Count -eq $count -and $rows[0].Current.ItemType -eq 'Active tab' -and
            $rows[0].Current.ItemStatus -eq $state -and (Find-Row $name).Current.ItemStatus -eq $state -and
            $rows[0].Current.HelpText.StartsWith("test-model (high) ($rootPath", [StringComparison]::OrdinalIgnoreCase)
    })
}

function Test-Sync($name) {
    & wt.exe -w new new-tab --title $name --suppressApplicationTitle -d $rootPath cmd.exe /d /k node.exe .\Tests\DesktopClient.mjs $name
    if ($LASTEXITCODE) { throw 'Cannot start the external Windows Terminal.' }
    $id = Wait-For 'independent shell' {
        $shell = @(Get-CimInstance Win32_Process -Filter "Name='cmd.exe' AND CommandLine LIKE '%$name%'" -Property ProcessId)
        if ($shell.Count -eq 1) { $shell[0].ProcessId }
    }
    $window = Register-TestWindow $id
    $terminal = [AutomationElement]::FromHandle($window)
    $first = Wait-For 'independent tab' { $terminal.FindFirst([TreeScope]::Descendants, $tabItem) }
    $second = New-TestTab $terminal
    try {
        $first.GetCurrentPattern([SelectionItemPattern]::Pattern).Select()
        [void](Wait-For 'external title and selection' {
            $terminal.Current.Name -eq $name -and $first.GetCurrentPattern([SelectionItemPattern]::Pattern).Current.IsSelected
        })
        Minimize-TestWindow $window
        $before = @(Get-Headers)
        if (-not $before.Count -or $before[-1].Current.Name -ne 'Crash isolation') {
            throw "Could not locate the managed header before Sync ($($before.Count) headers)."
        }
        if (Find-Row $name) { throw 'External terminal was added without Sync.' }
        Sync-TestWindow $name 'Blocked' 2
        Expect-WindowTime $name 'Synced'
        $after = @(Get-Headers)
        if ($after.Count -le $before.Count) { throw 'Sync did not append a window header.' }
        if ($after[$before.Count - 1].Current.Name -ne 'Crash isolation') { throw 'Sync moved or renamed the existing window.' }
        if (-not [DesktopTest.Windows]::IsIconic($window)) { throw 'Sync restored the minimized window.' }
        [void](Wait-For 'synced titles in native tab order' {
            $rows = @(Get-TabButtons $name)
            $rows[0].Current.Name -eq $first.Current.Name -and $rows[1].Current.Name -eq $second.Current.Name
        })
        Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'SyncButton')
        [void](Wait-For 'second Sync completed without additions' {
            (Find-Control ([AutomationElement]::AutomationIdProperty) 'SyncResult').Current.Name -like 'No new windows added.*'
        })
        if (@(Get-Headers).Count -ne $after.Count) { throw 'Sync duplicated a window.' }
    } finally {
        Invoke-Control (Find-Control ([AutomationElement]::AutomationIdProperty) 'CloseButton' $second)
    }
    [void](Wait-For 'tab removal from synced window' { @(Get-TabButtons $name).Count -eq 1 })
    Write-Host 'PASS: manual Sync, live external tabs, status, preserved order, minimized state and deduplication'
    return $id
}

$tabItem = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::TabItem)
$rootPath = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$owned = @{}
try {
    Start-TestManager
    $work = [System.Windows.Forms.Screen]::FromHandle($handle).WorkingArea
    $maximized = {
        $bounds = $ui.Current.BoundingRectangle
        $sidebar = $list.Current.BoundingRectangle
        [DesktopTest.Windows]::IsZoomed($handle) -and
            [Math]::Abs($bounds.Left - $work.Left) -lt 32 -and [Math]::Abs($bounds.Top - $work.Top) -lt 32 -and
            [Math]::Abs($bounds.Right - $work.Right) -lt 32 -and [Math]::Abs($bounds.Bottom - $work.Bottom) -lt 32 -and
            [Math]::Abs($sidebar.Left - $work.Left) -lt 2 -and $sidebar.Width -gt 0 -and $sidebar.Width -lt $work.Width
    }
    [void](Wait-For 'maximized startup with a narrow left list' $maximized)
    $listWidth = $list.Current.BoundingRectangle.Width
    [void][DesktopTest.Windows]::ShowWindow($handle, 9)
    [void](Wait-For 'restore to the original narrow window' {
        -not [DesktopTest.Windows]::IsZoomed($handle) -and $ui.Current.BoundingRectangle.Width -lt $work.Width -and
            [Math]::Abs($list.Current.BoundingRectangle.Width - $listWidth) -lt 4
    })
    [void][DesktopTest.Windows]::ShowWindow($handle, 3)
    [void](Wait-For 'maximize again without stretching the list' $maximized)
    Write-Host 'PASS: maximized startup, narrow left list, restore and maximize'
    $title = 'Review "branch" ; & 42'
    $ps = Open-TestWindow $title 'powershell'
    Expect-WindowTime $title 'Created'
    $cmd = Open-TestWindow '' 'cmd'
    $shellFolder = Wait-For 'PowerShell prompt folder' {
        $label = (Find-Row $title).Current.HelpText
        if ($label -match '^\([A-Z]:\\.*\)$') { $label }
    }
    [void](Wait-For 'Command Prompt folder' { (Find-Row 'Untitled window').Current.HelpText -match '^\([A-Z]:\\.*\)$' })
    Expect-Status 'Idle'
    $running = Connect-Status $ps 0
    $repo = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "..\internalstate\test-$([guid]::NewGuid().ToString('N'))")
    try {
        $nested = [IO.Directory]::CreateDirectory((Join-Path $repo.FullName 'nested folder')).FullName
        git -C $repo.FullName init -q --initial-branch=develop --template=
        if ($LASTEXITCODE) { throw 'Cannot create test repository.' }
        $shortHeight = (Find-Row $title).Current.BoundingRectangle.Height
        Send-Detail $running 0xFF $nested
        Expect-Location "($nested - develop)"
        [void](Wait-For 'sidebar expands for a long location' { $list.Current.BoundingRectangle.Width -gt $listWidth })
        $branch = 'feature/' + ('readability-' * 9) + 'preview'
        git -C $repo.FullName symbolic-ref HEAD "refs/heads/$branch"
        if ($LASTEXITCODE) { throw 'Cannot switch the test branch.' }
        Expect-Location "($nested - $branch)"
        [void](Wait-For 'long branch wraps within its row' {
            $row = (Find-Row $title).Current.BoundingRectangle
            $row.Height -gt $shortHeight -and $row.Right -le $list.Current.BoundingRectangle.Right
        })
        Test-TabSwitch $owned[$ps] $running "($nested - $branch)"
        Send-Detail $running 0xFF $env:SystemRoot
        Expect-Location "($env:SystemRoot)"
    } finally {
        [IO.Directory]::Delete($repo.FullName, $true)
    }
    Write-Host 'PASS: shell folders, adaptive width, branch wrapping, tab switch and non-Git folder'
    $running.WriteByte(1)
    Expect-Status 'Running'
    Expect-Status 'Idle' 'Untitled window'
    $other = Connect-Status $cmd 2
    Expect-Status 'Blocked' 'Untitled window'
    Expect-Status 'Running'
    $other.Dispose()
    Expect-Status 'Idle' 'Untitled window'
    $blocked = Connect-Status $ps 2
    Expect-Status 'Blocked'
    $blocked.Dispose()
    Expect-Status 'Running'
    $running.WriteByte(0)
    Expect-Status 'Idle'
    $running.Dispose()
    Expect-Location $shellFolder
    [void](Wait-For 'disconnected model leaves the shell tab' { @(Get-TabButtons $title)[0].Current.HelpText -eq $shellFolder })
    Write-Host 'PASS: literal title, independent window status, precedence, disconnect and idle'

    Minimize-TestWindow $owned[$ps]
    Invoke-Control (Find-Row $title)
    [void](Wait-For 'restored terminal' { -not [DesktopTest.Windows]::IsIconic($owned[$ps]) })
    Invoke-Control (Find-Row "Close $title")
    [void](Wait-For 'manager close' { -not [DesktopTest.Windows]::IsWindow($owned[$ps]) -and -not (Find-Row $title) })
    $owned.Remove($ps)
    Write-Host 'PASS: restore and normal window close from the manager'

    [void][DesktopTest.Windows]::PostMessage($owned[$cmd], 0x10, 0, 0)
    [void](Wait-For 'external close' { -not [DesktopTest.Windows]::IsWindow($owned[$cmd]) -and -not (Find-Row 'Untitled window') })
    $owned.Remove($cmd)
    Write-Host 'PASS: Command Prompt, blank title and external close'

    if ($ManyTabs) { Test-Scrolling }
    $survivor = Open-TestWindow 'Crash isolation' 'powershell'
    $externalName = "Sync-$([guid]::NewGuid().ToString('N'))"
    $external = Test-Sync $externalName
    Stop-Process -Id $manager.Id
    if (-not $manager.WaitForExit(4000)) { throw 'Manager did not exit.' }
    Start-Sleep -Milliseconds 500
    if (-not [DesktopTest.Windows]::IsWindow($owned[$survivor]) -or -not (Get-Process -Id $survivor)) {
        throw 'Closing the manager closed its terminal.'
    }
    Write-Host 'PASS: the shell and its window survived manager termination'

    $manager.Dispose()
    Start-TestManager
    if (@(Get-Headers).Count) { throw 'Restart should not automatically track any windows.' }
    Sync-TestWindow $externalName 'Running' 1
    # The original manager-created shell must also now be recognized by its handle.
    (Connect-Status $survivor 0).Dispose()
    if (-not [DesktopTest.Windows]::IsWindow($owned[$external])) { throw 'The original external terminal was lost.' }
    [void][DesktopTest.Windows]::PostMessage($owned[$external], 0x10, 0, 0)
    [void](Wait-For 'external close after Sync' {
        -not [DesktopTest.Windows]::IsWindow($owned[$external]) -and -not (Find-Row $externalName)
    })
    $owned.Remove($external)
    Write-Host 'PASS: Sync after manager restart, live extension reconnect, changed status and external close'
} finally {
    if ($other) { $other.Dispose() }
    if ($blocked) { $blocked.Dispose() }
    if ($running) { $running.Dispose() }
    foreach ($id in $owned.Keys) {
        if ((Get-Process -Id $id -ErrorAction SilentlyContinue) -and [DesktopTest.Windows]::IsWindow($owned[$id])) {
            [void][DesktopTest.Windows]::PostMessage($owned[$id], 0x10, 0, 0)
        }
    }
    if ($manager) {
        if (-not $manager.HasExited) { [void]$manager.CloseMainWindow(); [void]$manager.WaitForExit(5000) }
        $manager.Dispose()
    }
}
