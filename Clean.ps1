[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$state = Join-Path $PSScriptRoot 'internalstate'
if (-not (Test-Path -LiteralPath $state)) { return }
if ((Get-Item -LiteralPath $state -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Refusing to clean a redirected internalstate directory.'
}
if (Test-Path -LiteralPath (Join-Path $state 'installed.json')) {
    throw 'Run Uninstall.ps1 before cleaning the installed application.'
}
foreach ($name in 'artifacts', 'app') {
    $path = Join-Path $state $name
    if (Test-Path -LiteralPath $path) {
        $folder = Get-Item -LiteralPath $path -Force
        if (-not $folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected build directory: $path"
        }
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
}
if (-not (Get-ChildItem -LiteralPath $state -Force)) {
    [IO.Directory]::Delete($state)
}
