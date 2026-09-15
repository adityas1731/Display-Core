[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$currentDirectory = Join-Path $repoRoot 'artifacts\current'
$currentExecutable = Join-Path $currentDirectory 'DisplayCore.App.exe'

if (-not (Test-Path -LiteralPath $currentExecutable -PathType Leaf)) {
    Write-Host 'No validated DisplayCore build is available yet.' -ForegroundColor Yellow
    Write-Host 'Run tools\Build-DisplayCore.ps1 first.'
    exit 1
}

try {
    Start-Process -FilePath $currentExecutable -WorkingDirectory $currentDirectory | Out-Null
}
catch {
    Write-Host "DisplayCore could not be launched: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
