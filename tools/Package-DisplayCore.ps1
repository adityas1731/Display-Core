[CmdletBinding()]
param(
    [string]$Version = '1.0.0-rc1',
    [string]$CompilerPath = '',
    [string]$OutputDirectory = '',
    [switch]$SkipBuildValidation,
    [switch]$SkipChecksums,
    [switch]$Sign
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$semVerPattern = '^(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$'
if ($Version -notmatch $semVerPattern) { throw 'Invalid version. Supply an explicit SemVer value such as 1.0.0 or 1.0.0-rc2.' }
$releaseFileVersion = "$($Matches.major).$($Matches.minor).$($Matches.patch).0"
$releaseDirectory = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $repoRoot "artifacts\release\$Version" }
$publishDirectory = Join-Path $releaseDirectory 'publish'
if (-not $CompilerPath) { $CompilerPath = Join-Path $repoRoot 'artifacts\packaging-tools\InnoSetup\ISCC.exe' }
if (-not (Test-Path -LiteralPath $CompilerPath)) { throw 'Supply -CompilerPath pointing to Inno Setup ISCC.exe.' }
$compilerHash = (Get-FileHash -LiteralPath $CompilerPath -Algorithm SHA256).Hash
$expectedCompilerHash = '0A8757031B33777E4C9CBFFEE40F11A5062B36D25CBE144C1DB73B6102B80AD7'
$compilerSignature = Get-AuthenticodeSignature -FilePath $CompilerPath
if ($compilerHash -ne $expectedCompilerHash -or
    $compilerSignature.Status -ne [Management.Automation.SignatureStatus]::Valid -or
    $compilerSignature.SignerCertificate.Subject -notlike 'CN=Pyrsys B.V.,*') {
    throw 'Packaging compiler does not match the pinned, signed Inno Setup 6.7.3 compiler.'
}
Push-Location $repoRoot
try {
    if (-not $OutputDirectory -and (Test-Path -LiteralPath $releaseDirectory)) { throw 'Release directory exists. Preserve it and use a new version before packaging again.' }
    foreach ($path in @($publishDirectory, (Join-Path $releaseDirectory 'DisplayCore Setup.exe'), (Join-Path $releaseDirectory 'DisplayCore Portable.zip'))) {
        if (Test-Path -LiteralPath $path) { throw "Packaging output already exists: $path" }
    }
    New-Item -ItemType Directory -Path $releaseDirectory -Force | Out-Null
    if (-not $SkipBuildValidation) {
        & dotnet restore DisplayCore.sln --locked-mode
        if ($LASTEXITCODE) { throw 'Locked dependency restore failed.' }
        & dotnet build DisplayCore.sln -c Release --no-restore
        if ($LASTEXITCODE) { throw 'Release build failed.' }
        & dotnet test DisplayCore.sln -c Release --no-build
        if ($LASTEXITCODE) { throw 'Release tests failed.' }
    }
    & dotnet publish src\DisplayCore.App\DisplayCore.App.csproj -c Release -r win-x64 --self-contained true --no-restore -p:WindowsAppSDKSelfContained=true -p:PublishSingleFile=false -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" "-p:InformationalVersion=$Version" -p:IncludeSourceRevisionInInformationalVersion=false -o $publishDirectory
    if ($LASTEXITCODE) { throw 'Release publish failed.' }
    $app = Join-Path $publishDirectory 'DisplayCore.exe'
    if ((Get-Item -LiteralPath $app).VersionInfo.ProductVersion -ne $Version) { throw 'Published app version does not match release.' }
    foreach ($required in @('coreclr.dll','hostfxr.dll','hostpolicy.dll','Microsoft.ui.xaml.dll','Microsoft.WindowsAppRuntime.dll','Assets\Icon\displaycore.ico','App.xbf','MainWindow.xbf','Themes\DisplayCoreStyles.xbf','DisplayCore.pri')) {
        if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory $required))) { throw "Missing dependency: $required" }
    }
    $files = @(Get-ChildItem -LiteralPath $publishDirectory -Recurse -File)
    $forbidden = @($files | Where-Object { $_.Extension -in '.pdb','.pfx','.pem','.key','.snk','.cer','.crt','.cs','.csproj','.ps1','.log' -or $_.Name -like '.env*' -or $_.FullName -match '[\\/](\.git|obj|tests|TestResults)[\\/]' })
    if ($forbidden.Count) { throw ('Unexpected distribution files: ' + ($forbidden.Name -join ', ')) }
    if ($Sign) {
        $signingScript = Join-Path $PSScriptRoot 'Sign-DisplayCore.ps1'
        if (-not (Test-Path -LiteralPath $signingScript -PathType Leaf)) {
            throw 'Signing was requested, but tools\Sign-DisplayCore.ps1 and a trusted signing identity are not configured.'
        }
        & $signingScript -Path $app
        if ($LASTEXITCODE) { throw 'Application signing failed.' }
        if ((Get-AuthenticodeSignature -LiteralPath $app).Status -ne [Management.Automation.SignatureStatus]::Valid) {
            throw 'Application signature verification failed.'
        }
    }
    $zip = Join-Path $releaseDirectory 'DisplayCore Portable.zip'
    $setup = Join-Path $releaseDirectory 'DisplayCore Setup.exe'
    if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath $setup)) { throw 'Final artifacts already exist; refusing to overwrite.' }
    & $CompilerPath "/DReleaseVersion=$Version" "/DReleaseFileVersion=$releaseFileVersion" "/DPublishDir=$publishDirectory" "/DArtifactDir=$releaseDirectory" (Join-Path $repoRoot 'packaging\DisplayCore.iss')
    if ($LASTEXITCODE) { throw 'Installer compilation failed.' }
    if ($Sign) {
        & $signingScript -Path $setup
        if ($LASTEXITCODE) { throw 'Installer signing failed.' }
        if ((Get-AuthenticodeSignature -LiteralPath $setup).Status -ne [Management.Automation.SignatureStatus]::Valid) {
            throw 'Installer signature verification failed.'
        }
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    if (-not $SkipChecksums) {
        $checksums = foreach ($item in @(
            @{ Path = $setup; Name = 'DisplayCore Setup.exe' },
            @{ Path = $zip; Name = 'DisplayCore Portable.zip' },
            @{ Path = $app; Name = 'publish\DisplayCore.exe' }
        )) {
            '{0}  {1}' -f (Get-FileHash -LiteralPath $item.Path -Algorithm SHA256).Hash.ToLowerInvariant(), $item.Name
        }
        [IO.File]::WriteAllLines((Join-Path $releaseDirectory 'checksums.txt'), $checksums)
    }
    foreach ($path in @($setup, $zip, $app, (Join-Path $publishDirectory 'DisplayCore.dll'))) {
        [PSCustomObject]@{ File = $path; Bytes = (Get-Item -LiteralPath $path).Length; SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
    }
}
finally { Pop-Location }
