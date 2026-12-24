[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'TerminalManager\TerminalManager.csproj'
$output = Join-Path $PSScriptRoot 'internalstate\app'
dotnet publish $project -c Release --nologo --self-contained false -o $output
if ($LASTEXITCODE -ne 0) { throw 'Terminal Manager build failed.' }
Write-Host "Built $output\TerminalManager.exe"
