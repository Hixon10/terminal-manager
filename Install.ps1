[CmdletBinding()]
param(
    [switch] $WithoutCopilot,
    [string] $ProgramsDirectory = [Environment]::GetFolderPath('Programs')
)

$ErrorActionPreference = 'Stop'
$state = Join-Path $PSScriptRoot 'internalstate'
$exe = Join-Path $state 'app\TerminalManager.exe'
$receipt = Join-Path $state 'installed.json'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Run Build.ps1 first.' }
if (Test-Path -LiteralPath $receipt) { & (Join-Path $PSScriptRoot 'Uninstall.ps1') }

$shortcut = Join-Path $ProgramsDirectory 'Terminal Manager.lnk'
if (Test-Path -LiteralPath $shortcut) { throw "A shortcut already exists: $shortcut" }
$extension = $null
$files = @()
if (-not $WithoutCopilot) {
    $config = if ($env:COPILOT_HOME) { $env:COPILOT_HOME } else { Join-Path $HOME '.copilot' }
    $extension = Join-Path $config 'extensions\terminal-manager'
    if (Test-Path -LiteralPath $extension) { throw "An extension already exists: $extension" }
    foreach ($name in 'activity.mjs', 'extension.mjs') {
        $source = Join-Path $PSScriptRoot "Copilot\$name"
        $files += @{ Name = $name; Hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash }
    }
}

$record = @{ Shortcut = $shortcut; Extension = $extension; Files = $files }
$record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $receipt -Encoding UTF8
if ($files.Count) {
    [void][IO.Directory]::CreateDirectory($extension)
    foreach ($file in $files) {
        [IO.File]::Copy((Join-Path $PSScriptRoot "Copilot\$($file.Name)"), (Join-Path $extension $file.Name))
    }
}

[void][IO.Directory]::CreateDirectory($ProgramsDirectory)
$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = $exe
$link.IconLocation = "$exe,0"
$link.WorkingDirectory = $PSScriptRoot
$link.Description = 'Manage Windows Terminal activities'
$link.Save()
Write-Host 'Open Terminal Manager from Start. Right-click it to pin it to the taskbar.'
if ($files.Count) {
    Write-Host 'For status, start copilot --experimental and approve terminal-manager when prompted.'
}
