[CmdletBinding()]
param([Parameter(Mandatory)][string]$FrameworkAssembly)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'DisplayCore-PackageHygiene.ps1')
$source = Get-Item -LiteralPath $FrameworkAssembly
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('DisplayCore-PackageHygiene-' + [Guid]::NewGuid().ToString('N'))
$testRoot = [IO.Path]::GetFullPath($testRoot)
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
if (-not $testRoot.StartsWith($tempRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Test directory escapes the temporary root.'
}
New-Item -ItemType Directory -Path $testRoot | Out-Null
$checks = 0
function Assert-Hygiene([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}
try {
    $assembly = $source.CopyTo((Join-Path $testRoot $source.Name))
    Assert-Hygiene (Test-DisplayCoreTrustedFrameworkAssembly $assembly $testRoot) 'Expected the genuine signed framework assembly to be accepted.'
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $assembly (Join-Path $testRoot 'nested'))) 'Incorrect publish location must fail.'
    $renamed = $source.CopyTo((Join-Path $testRoot 'user-secrets.json'))
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $renamed $testRoot)) 'A secrets document or renamed assembly must fail.'
    $nested = New-Item -ItemType Directory -Path (Join-Path $testRoot 'nested')
    $nestedAssembly = $source.CopyTo((Join-Path $nested.FullName $source.Name))
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $nestedAssembly $testRoot)) 'A nested impersonator must fail.'
    $badRoot = New-Item -ItemType Directory -Path (Join-Path $testRoot 'bad')
    $bad = $source.CopyTo((Join-Path $badRoot.FullName $source.Name))
    $bytes = [IO.File]::ReadAllBytes($bad.FullName)
    $bytes[0] = 0
    [IO.File]::WriteAllBytes($bad.FullName, $bytes)
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $bad $badRoot.FullName)) 'Tampered or unsigned lookalike must fail.'
    $changedRoot = New-Item -ItemType Directory -Path (Join-Path $testRoot 'changed')
    $changed = $source.CopyTo((Join-Path $changedRoot.FullName $source.Name))
    $bytes = [IO.File]::ReadAllBytes($changed.FullName)
    $bytes[1024] = $bytes[1024] -bxor 1
    [IO.File]::WriteAllBytes($changed.FullName, $bytes)
    Assert-Hygiene ([Reflection.AssemblyName]::GetAssemblyName($changed.FullName).Name -eq 'Microsoft.Extensions.Configuration.UserSecrets') 'Tampering fixture must retain a readable assembly identity.'
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $changed $changedRoot.FullName)) 'Correct identity with invalid signature must fail.'
    $otherRoot = New-Item -ItemType Directory -Path (Join-Path $testRoot 'other')
    $other = (Get-Item -LiteralPath (Join-Path $source.Directory.FullName 'Microsoft.Extensions.Configuration.dll')).CopyTo((Join-Path $otherRoot.FullName $source.Name))
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $other $otherRoot.FullName)) 'A different genuine Microsoft assembly renamed to the allowed filename must fail.'
    Assert-Hygiene (-not (Test-DisplayCoreTrustedFrameworkAssembly $null $testRoot)) 'Missing assembly must fail.'
    "PASS $checks package-hygiene provenance assertions."
}
finally {
    # This exact generated directory was resolved and verified below the temp root.
    Remove-Item -LiteralPath $testRoot -Recurse -Force
}
