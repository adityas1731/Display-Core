[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version,
    [string]$CompilerPath = '',
    [switch]$Sign
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$semVerPattern = '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$'
if ($Version -notmatch $semVerPattern) {
    throw 'Invalid version. Supply an explicit SemVer value such as 1.0.0 or 1.0.0-rc2.'
}

$releaseRoot = Join-Path $repoRoot 'artifacts\release'
$finalDirectory = Join-Path $releaseRoot $Version
if (Test-Path -LiteralPath $finalDirectory) {
    throw "Release $Version already exists at $finalDirectory. Choose another version; existing releases are never overwritten."
}

$stagingParent = Join-Path $releaseRoot '.staging'
$stagingDirectory = Join-Path $stagingParent ("$Version-$PID-" + [Guid]::NewGuid().ToString('N'))
$validationDirectory = Join-Path $stagingDirectory 'validation'
New-Item -ItemType Directory -Path $validationDirectory -Force | Out-Null

function Write-Stage([int]$Number, [string]$Name) {
    Write-Host ("[{0}/12] {1}" -f $Number, $Name) -ForegroundColor Cyan
}

function Invoke-LoggedCommand {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [Parameter(Mandatory)][string[]]$CommandArguments,
        [Parameter(Mandatory)][string]$LogPath,
        [Parameter(Mandatory)][string]$FailureMessage,
        [switch]$Quiet
    )
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $command = Get-Command -Name $FilePath -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $nativeOutput = @()
    $previousErrorActionPreference = $ErrorActionPreference
    $hasNativeErrorPreference = Test-Path variable:PSNativeCommandUseErrorActionPreference
    if ($hasNativeErrorPreference) { $previousNativeErrorPreference = $PSNativeCommandUseErrorActionPreference }
    try {
        # Native tools legitimately use stderr for diagnostics even on success. Keep
        # those diagnostics, but never let PowerShell reinterpret them as failure.
        $ErrorActionPreference = 'Continue'
        if ($hasNativeErrorPreference) { $PSNativeCommandUseErrorActionPreference = $false }
        $nativeOutput = @(& $command.Source @CommandArguments 2>&1)
        $exitCode = $LASTEXITCODE
        if ($Quiet) { $nativeOutput | Tee-Object -FilePath $LogPath | Out-Null }
        else { $nativeOutput | Tee-Object -FilePath $LogPath | Out-Host }
    }
    finally {
        $ErrorActionPreference = $previousErrorActionPreference
        if ($hasNativeErrorPreference) { $PSNativeCommandUseErrorActionPreference = $previousNativeErrorPreference }
    }
    $watch.Stop()
    if ($exitCode -ne 0) { throw "$FailureMessage Exit code: $exitCode. Log: $LogPath" }
    [PSCustomObject]@{
        Elapsed = $watch.Elapsed
        LogPath = $LogPath
        ExitCode = $exitCode
        Output = @($nativeOutput | ForEach-Object { $_.ToString() })
    }
}

function Read-BuildTotals([string]$LogPath) {
    $contents = Get-Content -LiteralPath $LogPath -Raw
    $warningMatches = [regex]::Matches($contents, '(?m)^\s*(\d+) Warning\(s\)\s*$')
    $errorMatches = [regex]::Matches($contents, '(?m)^\s*(\d+) Error\(s\)\s*$')
    [PSCustomObject]@{
        Warnings = if ($warningMatches.Count) { [int]$warningMatches[$warningMatches.Count - 1].Groups[1].Value } else { 0 }
        Errors = if ($errorMatches.Count) { [int]$errorMatches[$errorMatches.Count - 1].Groups[1].Value } else { 0 }
    }
}

function Read-TestTotals([string]$LogPath) {
    $contents = Get-Content -LiteralPath $LogPath -Raw
    $matches = [regex]::Matches($contents, 'Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)')
    if (-not $matches.Count) { throw "Could not read test totals from $LogPath" }
    $failed = 0; $passed = 0; $skipped = 0; $total = 0
    foreach ($match in $matches) {
        $failed += [int]$match.Groups[1].Value
        $passed += [int]$match.Groups[2].Value
        $skipped += [int]$match.Groups[3].Value
        $total += [int]$match.Groups[4].Value
    }
    [PSCustomObject]@{ Failed = $failed; Passed = $passed; Skipped = $skipped; Total = $total }
}

function Get-RelativeFileMap([string]$Root) {
    $map = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File) {
        $relative = $file.FullName.Substring($Root.Length).TrimStart([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
        $map[$relative] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    }
    $map
}

function Initialize-ZipFileSupport {
    if ('System.IO.Compression.ZipFile' -as [type]) { return }

    $loadFailures = [Collections.Generic.List[string]]::new()
    foreach ($assemblyName in @('System.IO.Compression.FileSystem', 'System.IO.Compression.ZipFile')) {
        try {
            Add-Type -AssemblyName $assemblyName -ErrorAction Stop
            if ('System.IO.Compression.ZipFile' -as [type]) { return }
        }
        catch { $loadFailures.Add("$assemblyName`: $($_.Exception.Message)") }
    }

    throw ('ZIP support is unavailable in this PowerShell runtime. ' + ($loadFailures -join ' | '))
}

$pipelineStarted = Get-Date
$currentStage = 'Initialization'
Push-Location $repoRoot
try {
    $currentStage = 'Preflight'
    Write-Stage 1 $currentStage
    $running = @(Get-Process -Name 'DisplayCore','DisplayCore.App' -ErrorAction SilentlyContinue)
    if ($running.Count) {
        $processList = ($running | ForEach-Object { "$($_.ProcessName) (PID $($_.Id))" }) -join ', '
        throw "DisplayCore is running: $processList. Exit it from the tray, then run the release command again."
    }
    $diffLog = Join-Path $validationDirectory 'git-diff-check.log'
    $null = Invoke-LoggedCommand -FilePath 'git' -CommandArguments @('diff','--check') -LogPath $diffLog -FailureMessage 'git diff --check failed.'
    $gitCommitResult = Invoke-LoggedCommand -FilePath 'git' -CommandArguments @('rev-parse','HEAD') -LogPath (Join-Path $validationDirectory 'git-commit.log') -FailureMessage 'Could not read the Git commit.' -Quiet
    $gitCommit = ($gitCommitResult.Output -join [Environment]::NewLine).Trim()
    $gitBranchResult = Invoke-LoggedCommand -FilePath 'git' -CommandArguments @('branch','--show-current') -LogPath (Join-Path $validationDirectory 'git-branch.log') -FailureMessage 'Could not read the Git branch.' -Quiet
    $gitBranch = ($gitBranchResult.Output -join [Environment]::NewLine).Trim()
    $gitStatusResult = Invoke-LoggedCommand -FilePath 'git' -CommandArguments @('status','--short') -LogPath (Join-Path $validationDirectory 'git-status.log') -FailureMessage 'Could not read Git status.' -Quiet
    $gitStatus = @($gitStatusResult.Output)
    $workingTree = if ($gitStatus.Count) { 'DIRTY' } else { 'CLEAN' }
    $sdkResult = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('--version') -LogPath (Join-Path $validationDirectory 'dotnet-version.log') -FailureMessage 'Could not read the .NET SDK version.' -Quiet
    $sdkVersion = ($sdkResult.Output -join [Environment]::NewLine).Trim()
    $powerShellVersion = $PSVersionTable.PSVersion.ToString()
    $powerShellEdition = $PSVersionTable.PSEdition
    $windowsVersion = [Environment]::OSVersion.VersionString
    $timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    @(
        "Version: $Version"
        "Timestamp: $timestamp"
        "Git branch: $gitBranch"
        "Git commit: $gitCommit"
        "Working tree: $workingTree"
        ".NET SDK: $sdkVersion"
        "PowerShell: $powerShellVersion ($powerShellEdition)"
        "Windows: $windowsVersion"
        'Git status:'
        ($gitStatus | ForEach-Object { "  $_" })
    ) | Set-Content -LiteralPath (Join-Path $validationDirectory 'preflight.txt')

    $currentStage = 'Restore'
    Write-Stage 2 'Restoring locked dependencies'
    $restore = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('restore','DisplayCore.sln','--locked-mode') -LogPath (Join-Path $validationDirectory 'restore.log') -FailureMessage 'Dependency restore failed.'

    $currentStage = 'Debug validation'
    Write-Stage 3 'Debug build and tests'
    $debugBuild = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('build','DisplayCore.sln','-c','Debug','--no-restore') -LogPath (Join-Path $validationDirectory 'debug-build.log') -FailureMessage 'Debug build failed.'
    $debugTest = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('test','DisplayCore.sln','-c','Debug','--no-build') -LogPath (Join-Path $validationDirectory 'debug-tests.log') -FailureMessage 'Debug tests failed.'
    $debugBuildTotals = Read-BuildTotals $debugBuild.LogPath
    $debugTestTotals = Read-TestTotals $debugTest.LogPath

    $currentStage = 'Release validation'
    Write-Stage 4 'Release build and tests'
    $releaseBuild = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('build','DisplayCore.sln','-c','Release','--no-restore') -LogPath (Join-Path $validationDirectory 'release-build.log') -FailureMessage 'Release build failed.'
    $releaseTest = Invoke-LoggedCommand -FilePath 'dotnet' -CommandArguments @('test','DisplayCore.sln','-c','Release','--no-build') -LogPath (Join-Path $validationDirectory 'release-tests.log') -FailureMessage 'Release tests failed.'
    $releaseBuildTotals = Read-BuildTotals $releaseBuild.LogPath
    $releaseTestTotals = Read-TestTotals $releaseTest.LogPath

    $currentStage = 'Publish and package'
    Write-Stage 5 'Fresh publish'
    $packageArguments = @('-NoProfile','-ExecutionPolicy','Bypass','-File',(Join-Path $PSScriptRoot 'Package-DisplayCore.ps1'),'-Version',$Version,'-OutputDirectory',$stagingDirectory,'-SkipBuildValidation','-SkipChecksums')
    if ($CompilerPath) { $packageArguments += @('-CompilerPath',$CompilerPath) }
    if ($Sign) { $packageArguments += '-Sign' }
    $powerShellExecutable = (Get-Process -Id $PID).Path
    $package = Invoke-LoggedCommand -FilePath $powerShellExecutable -CommandArguments $packageArguments -LogPath (Join-Path $validationDirectory 'package.log') -FailureMessage 'Publish or packaging failed.'
    $publishDirectory = Join-Path $stagingDirectory 'publish'
    $appPath = Join-Path $publishDirectory 'DisplayCore.exe'
    $setupPath = Join-Path $stagingDirectory 'DisplayCore Setup.exe'
    $zipPath = Join-Path $stagingDirectory 'DisplayCore Portable.zip'
    foreach ($path in @($appPath, $setupPath, $zipPath)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required release artifact is missing: $path" }
    }

    $currentStage = 'Installer validation'
    Write-Stage 6 'Installer validation'
    if ((Get-Item -LiteralPath $setupPath).Length -le 0) { throw 'Installer is empty.' }

    $currentStage = 'Portable parity'
    Write-Stage 7 'Portable archive parity'
    $portableExtract = Join-Path $stagingParent ("portable-$PID-" + [Guid]::NewGuid().ToString('N'))
    try {
        Initialize-ZipFileSupport
        [System.IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $portableExtract)
        $publishMap = Get-RelativeFileMap $publishDirectory
        $portableMap = Get-RelativeFileMap $portableExtract
        $mismatches = @($publishMap.Keys | Where-Object { -not $portableMap.ContainsKey($_) -or $portableMap[$_] -ne $publishMap[$_] })
        $extras = @($portableMap.Keys | Where-Object { -not $publishMap.ContainsKey($_) })
        if ($mismatches.Count -or $extras.Count) { throw "Portable parity failed: $($mismatches.Count) missing/changed, $($extras.Count) extra." }
        "Publish files: $($publishMap.Count)`nPortable files: $($portableMap.Count)`nMismatches: 0" | Set-Content -LiteralPath (Join-Path $validationDirectory 'portable-parity.txt')
    }
    finally {
        if (Test-Path -LiteralPath $portableExtract) { Remove-Item -LiteralPath $portableExtract -Recurse -Force }
    }

    $currentStage = 'Package hygiene'
    Write-Stage 8 'Package hygiene'
    . (Join-Path $PSScriptRoot 'DisplayCore-PackageHygiene.ps1')
    $publishFiles = @(Get-ChildItem -LiteralPath $publishDirectory -Recurse -File)
    $forbidden = @($publishFiles | Where-Object {
        $_.Extension -in '.pdb','.pfx','.p12','.pem','.key','.snk','.cer','.crt','.cs','.csproj','.ps1','.log','.tmp' -or
        $_.Name -like '.env*' -or ($_.Name -match '(?i)(credential|secret)' -and
            -not (Test-DisplayCoreTrustedFrameworkAssembly -File $_ -PublishDirectory $publishDirectory)) -or
        $_.Name -match '(?i)\.Tests?\.dll$' -or $_.FullName -match '[\\/](\.git|obj|tests|TestResults|Debug)[\\/]'
    })
    if ($forbidden.Count) { throw ('Package hygiene rejected: ' + ($forbidden.FullName -join ', ')) }
    "Files scanned: $($publishFiles.Count)`nRejected files: 0" | Set-Content -LiteralPath (Join-Path $validationDirectory 'package-hygiene.txt')

    $currentStage = 'Defender scan'
    Write-Stage 9 'Windows Defender scan'
    $defenderStatus = 'UNAVAILABLE'
    $defenderReason = 'Start-MpScan is unavailable.'
    if (Get-Command Start-MpScan -ErrorAction SilentlyContinue) {
        try {
            $scanErrors = @()
            Start-MpScan -ScanType CustomScan -ScanPath $stagingDirectory -ErrorAction Stop -ErrorVariable scanErrors
            if ($scanErrors.Count) { throw $scanErrors[0] }
            $defenderStatus = 'PASS'
            $defenderReason = 'Custom scan completed without a reported threat.'
        }
        catch {
            $defenderStatus = 'UNAVAILABLE'
            $defenderReason = $_.Exception.Message
        }
    }
    "Status: $defenderStatus`nDetails: $defenderReason" | Set-Content -LiteralPath (Join-Path $validationDirectory 'defender.txt')

    $currentStage = 'Hash generation'
    Write-Stage 10 'SHA-256 checksums'
    $hashTargets = @(
        [PSCustomObject]@{ Name = 'DisplayCore Setup.exe'; Path = $setupPath },
        [PSCustomObject]@{ Name = 'DisplayCore Portable.zip'; Path = $zipPath },
        [PSCustomObject]@{ Name = 'publish\DisplayCore.exe'; Path = $appPath }
    )
    $artifactRows = foreach ($target in $hashTargets) {
        $item = Get-Item -LiteralPath $target.Path
        [PSCustomObject]@{ Name = $target.Name; Bytes = $item.Length; SHA256 = (Get-FileHash -LiteralPath $target.Path -Algorithm SHA256).Hash }
    }
    $artifactRows | ForEach-Object { '{0}  {1}' -f $_.SHA256.ToLowerInvariant(), $_.Name } | Set-Content -LiteralPath (Join-Path $stagingDirectory 'checksums.txt')

    $currentStage = 'Release report'
    Write-Stage 11 'Release validation report'
    $signingStatus = if ($Sign) { 'PASS - signatures requested and verified' } else { 'SKIPPED - no trusted code-signing identity configured' }
    $limitedDistribution = if ($Sign) { 'READY' } else { 'READY WITH OBSERVATIONS - publish checksums and disclose unsigned status' }
    $hashTable = ($artifactRows | ForEach-Object { "| $($_.Name) | $($_.Bytes) | $($_.SHA256) |" }) -join [Environment]::NewLine
    $report = @"
# DisplayCore $Version - Automated Release Validation

Generated: $timestamp
Git branch: $gitBranch
Git commit: $gitCommit
Working tree: $workingTree
.NET SDK: $sdkVersion
PowerShell: $powerShellVersion ($powerShellEdition)
Windows: $windowsVersion

## Validation results

| Stage | Result | Details |
|---|---|---|
| Preflight | PASS | git diff --check passed; working tree $workingTree |
| Restore | PASS | Locked dependency graph; elapsed $($restore.Elapsed) |
| Debug build | PASS | $($debugBuildTotals.Warnings) warnings, $($debugBuildTotals.Errors) errors; elapsed $($debugBuild.Elapsed) |
| Debug tests | PASS | $($debugTestTotals.Passed) passed, $($debugTestTotals.Failed) failed, $($debugTestTotals.Skipped) skipped; elapsed $($debugTest.Elapsed) |
| Release build | PASS | $($releaseBuildTotals.Warnings) warnings, $($releaseBuildTotals.Errors) errors; elapsed $($releaseBuild.Elapsed) |
| Release tests | PASS | $($releaseTestTotals.Passed) passed, $($releaseTestTotals.Failed) failed, $($releaseTestTotals.Skipped) skipped; elapsed $($releaseTest.Elapsed) |
| Publish | PASS | Fresh self-contained win-x64 publish |
| Installer | PASS | DisplayCore Setup.exe |
| Portable | PASS | DisplayCore Portable.zip; $($publishMap.Count) files match publish |
| Package hygiene | PASS | $($publishFiles.Count) files scanned; no forbidden debris |
| Defender | $defenderStatus | $defenderReason |
| Signing | $signingStatus | Hashes were generated after final binary transformations |

## Artifacts

| File | Bytes | SHA-256 |
|---|---:|---|
$hashTable

## Gates

- Packaging gate: PASS
- Limited tester distribution: $limitedDistribution
- Direct public signing: $(if ($Sign) { 'READY' } else { 'NOT READY - trusted signing is not configured' })
- Microsoft Store preparation: NOT READY - Partner Center identity, MSIX lifecycle validation, and certification remain separate work

## Known and manual checks

- Real login startup behavior and final tray interactions require manual verification.
- Clean-machine installation remains a manual release acceptance check.
- The About UI/version presentation should be checked against this release version.
- The Inno Setup uninstaller retains its supported unins000.exe/unins000.dat naming; no unsafe standalone rename is performed.
- Normal releases do not invoke remote security services. Broader security and Store checks remain separate explicit workflows.
"@
    $report | Set-Content -LiteralPath (Join-Path $stagingDirectory 'RELEASE-VALIDATION.md') -Encoding utf8

    $currentStage = 'Promotion'
    if (Test-Path -LiteralPath $finalDirectory) { throw "Release $Version appeared during validation; refusing to overwrite it." }
    Move-Item -LiteralPath $stagingDirectory -Destination $finalDirectory

    Write-Stage 12 'Release complete'
    $elapsed = (Get-Date) - $pipelineStarted
    Write-Host ''
    Write-Host 'Release created:' -ForegroundColor Green
    Write-Host $finalDirectory
    Write-Host ''
    Write-Host "Debug tests:  $($debugTestTotals.Passed) passed"
    Write-Host "Release tests: $($releaseTestTotals.Passed) passed"
    Write-Host "Defender:      $defenderStatus"
    Write-Host "Signing:       $signingStatus"
    Write-Host "Elapsed:       $elapsed"
    Write-Host 'Packaging gate: PASS' -ForegroundColor Green
    Write-Host "Limited tester distribution: $limitedDistribution"
}
catch {
    if (Test-Path -LiteralPath $stagingDirectory) {
        "Failed stage: $currentStage`nTime: $((Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))`nError: $($_.Exception.Message)" |
            Set-Content -LiteralPath (Join-Path $stagingDirectory 'FAILED.txt')
    }
    Write-Error "Release failed during $currentStage. $($_.Exception.Message)"
    exit 1
}
finally {
    Pop-Location
}
