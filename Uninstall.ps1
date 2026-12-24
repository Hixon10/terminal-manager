[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$state = Join-Path $PSScriptRoot 'internalstate'
$receipt = Join-Path $state 'installed.json'
if (-not (Test-Path -LiteralPath $receipt)) { return }
$record = Get-Content -LiteralPath $receipt -Raw -Encoding UTF8 | ConvertFrom-Json

$owned = @()
if ((Split-Path $record.Shortcut -Leaf) -ne 'Terminal Manager.lnk') { throw 'Invalid shortcut location.' }
if (Test-Path -LiteralPath $record.Shortcut) {
    $link = (New-Object -ComObject WScript.Shell).CreateShortcut($record.Shortcut)
    if ($link.TargetPath -ne (Join-Path $state 'app\TerminalManager.exe')) {
        throw "Shortcut target has changed; leaving it alone: $($record.Shortcut)"
    }
    $owned += $record.Shortcut
}
if ($record.Extension) {
    if (-not $record.Extension.EndsWith('\extensions\terminal-manager', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Invalid extension location.'
    }
    foreach ($file in $record.Files) {
        if ($file.Name -notin 'activity.mjs', 'extension.mjs') { throw 'Invalid extension file.' }
        $path = Join-Path $record.Extension $file.Name
        if (Test-Path -LiteralPath $path) {
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.Hash) {
                throw "Extension file has changed; leaving it alone: $path"
            }
            $owned += $path
        }
    }
}

foreach ($path in $owned) { Remove-Item -LiteralPath $path }
if ($record.Extension -and (Test-Path -LiteralPath $record.Extension) -and
    -not (Get-ChildItem -LiteralPath $record.Extension -Force)) {
    [IO.Directory]::Delete($record.Extension)
}
Remove-Item -LiteralPath $receipt
Write-Host 'Terminal Manager uninstalled. Unpin any taskbar shortcut manually.'
