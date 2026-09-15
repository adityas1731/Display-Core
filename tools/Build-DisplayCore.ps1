[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$solutionPath = Join-Path $repoRoot 'DisplayCore.sln'
$appOutput = Join-Path $repoRoot 'src\DisplayCore.App\bin\Debug\net8.0-windows10.0.19041.0\win-x64'
$artifactsRoot = Join-Path $repoRoot 'artifacts'
$currentDirectory = Join-Path $artifactsRoot 'current'
$currentExecutable = Join-Path $currentDirectory 'DisplayCore.App.exe'
$promotionId = [Guid]::NewGuid().ToString('N')
$nextDirectory = Join-Path $artifactsRoot "current-next-$promotionId"
$previousDirectory = Join-Path $artifactsRoot "current-previous-$promotionId"

function Test-ExecutableIsRunning {
    param([Parameter(Mandatory)][string]$ExecutablePath)

    $expectedPath = [System.IO.Path]::GetFullPath($ExecutablePath)
    foreach ($process in @(Get-Process -Name 'DisplayCore.App' -ErrorAction SilentlyContinue)) {
        try {
            if ([string]::Equals(
                    [System.IO.Path]::GetFullPath($process.Path),
                    $expectedPath,
                    [System.StringComparison]::OrdinalIgnoreCase)) {
                return $true
            }
        }
        catch {
            # An inaccessible unrelated process is not the promoted executable.
        }
    }

    return $false
}

function Remove-TemporaryPromotionDirectory {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $expectedParent = [System.IO.Path]::GetFullPath($artifactsRoot).TrimEnd('\')
    $actualParent = [System.IO.Directory]::GetParent($fullPath).FullName.TrimEnd('\')
    $leafName = [System.IO.Path]::GetFileName($fullPath)

    if (-not [string]::Equals($actualParent, $expectedParent, [System.StringComparison]::OrdinalIgnoreCase) -or
        ($leafName -notlike 'current-next-*' -and $leafName -notlike 'current-previous-*')) {
        throw "Refusing to remove unexpected promotion directory: $fullPath"
    }

    Remove-Item -LiteralPath $fullPath -Recurse -Force
}

Push-Location $repoRoot
try {
    Write-Host 'Building DisplayCore (Debug)...'
    & dotnet build $solutionPath -c Debug --no-restore
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Build failed. Current build preserved.' -ForegroundColor Red
        exit $LASTEXITCODE
    }

    Write-Host 'Testing DisplayCore...'
    & dotnet test $solutionPath -c Debug --no-build
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'Tests failed. Current build preserved.' -ForegroundColor Red
        exit $LASTEXITCODE
    }

    if (-not (Test-Path -LiteralPath (Join-Path $appOutput 'DisplayCore.App.exe') -PathType Leaf)) {
        throw "Validated app output is missing DisplayCore.App.exe: $appOutput"
    }

    if (Test-ExecutableIsRunning -ExecutablePath $currentExecutable) {
        Write-Host 'DisplayCore Dev is currently running. Exit it from the tray, then rerun the build script.' -ForegroundColor Yellow
        Write-Host 'Current build preserved.'
        exit 1
    }

    [System.IO.Directory]::CreateDirectory($artifactsRoot) | Out-Null
    [System.IO.Directory]::CreateDirectory($nextDirectory) | Out-Null

    try {
        Copy-Item -Path (Join-Path $appOutput '*') -Destination $nextDirectory -Recurse -Force

        $nextExecutable = Join-Path $nextDirectory 'DisplayCore.App.exe'
        if (-not (Test-Path -LiteralPath $nextExecutable -PathType Leaf)) {
            throw 'Promotion copy is incomplete: DisplayCore.App.exe was not copied.'
        }

        $sourceFileCount = @(Get-ChildItem -LiteralPath $appOutput -File -Recurse).Count
        $copiedFileCount = @(Get-ChildItem -LiteralPath $nextDirectory -File -Recurse).Count
        if ($sourceFileCount -eq 0 -or $sourceFileCount -ne $copiedFileCount) {
            throw "Promotion copy is incomplete: expected $sourceFileCount files, copied $copiedFileCount."
        }

        # Check again immediately before the directory swap to close the copy-time race.
        if (Test-ExecutableIsRunning -ExecutablePath $currentExecutable) {
            Write-Host 'DisplayCore Dev is currently running. Exit it from the tray, then rerun the build script.' -ForegroundColor Yellow
            Write-Host 'Current build preserved.'
            Remove-TemporaryPromotionDirectory -Path $nextDirectory
            exit 1
        }

        $movedCurrentAside = $false
        try {
            if (Test-Path -LiteralPath $currentDirectory) {
                [System.IO.Directory]::Move($currentDirectory, $previousDirectory)
                $movedCurrentAside = $true
            }

            [System.IO.Directory]::Move($nextDirectory, $currentDirectory)
        }
        catch {
            if ($movedCurrentAside -and
                -not (Test-Path -LiteralPath $currentDirectory) -and
                (Test-Path -LiteralPath $previousDirectory)) {
                [System.IO.Directory]::Move($previousDirectory, $currentDirectory)
            }

            throw
        }

        if (Test-Path -LiteralPath $previousDirectory) {
            try {
                Remove-TemporaryPromotionDirectory -Path $previousDirectory
            }
            catch {
                Write-Warning "Current build was updated, but the previous temporary folder could not be removed: $previousDirectory"
            }
        }
    }
    catch {
        Remove-TemporaryPromotionDirectory -Path $nextDirectory
        throw
    }

    Write-Host ''
    Write-Host 'DisplayCore validated successfully.' -ForegroundColor Green
    Write-Host 'Current build updated:'
    Write-Host $currentExecutable
}
catch {
    Write-Host $_.Exception.Message -ForegroundColor Red
    Write-Host 'Promotion failed. Current build preserved.' -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
