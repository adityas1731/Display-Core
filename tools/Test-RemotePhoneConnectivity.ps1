param(
    [string]$PhoneAddress = '192.168.1.191',
    [string]$ServerAddress = '192.168.1.160',
    [int]$Port = 48729,
    [int]$Seconds = 60,
    [string]$ReportPath = 'C:\Project\Monitor\artifacts\remote-phone-connectivity.txt',
    [string]$ReadyPath = 'C:\Project\Monitor\artifacts\remote-phone-connectivity-ready.txt'
)

# Administrator-only counters; never record packets, HTTP payloads or credentials.
$ErrorActionPreference = 'Stop'
$taskPrincipal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $taskPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    'Administrator access was not granted.' | Set-Content -LiteralPath $ReportPath
    exit 1
}

$taskStarted = $false
$taskFilters = @()
$taskLines = [Collections.Generic.List[string]]::new()
function Invoke-TaskPktmon([string[]]$Arguments) {
    $taskOutput = @(& pktmon.exe @Arguments 2>&1 | ForEach-Object { $_.ToString() })
    $taskCode = $LASTEXITCODE
    foreach ($taskLine in $taskOutput) { $taskLines.Add($taskLine) }
    if ($taskCode -ne 0) { throw "Packet Monitor command failed with exit code $taskCode." }
    return ,$taskOutput
}

try {
    $taskStatus = Invoke-TaskPktmon @('status')
    if (($taskStatus -join "`n") -notmatch 'not running|stopped') {
        throw 'An existing Packet Monitor session may be active; it was left untouched.'
    }
    $taskExisting = Invoke-TaskPktmon @('filter', 'list')
    if (($taskExisting -join "`n") -notmatch '(?im)^\s*(?:no filters\.?|None)\s*$') {
        throw 'Existing Packet Monitor filters were left untouched; a clean counter check was not started.'
    }
    foreach ($taskFlag in @('SYN', 'RST')) {
        $taskName = "DisplayCorePhone-$PID-$taskFlag"
        Invoke-TaskPktmon @('filter', 'add', $taskName, '-i', $PhoneAddress, $ServerAddress,
            '-t', 'TCP', $taskFlag, '-p', "$Port") | Out-Null
        $taskFilters += $taskName
    }
    Invoke-TaskPktmon @('start', '--capture', '--counters-only', '--comp', 'all') | Out-Null
    $taskStarted = $true
    "Counters ready: $PhoneAddress <-> ${ServerAddress}:$Port; SYN/RST only; no packet logging." |
        Set-Content -LiteralPath $ReadyPath
    $taskLines.Add("Started: $(Get-Date -Format o); duration: $Seconds seconds; counters only.")
    for ($taskSecond = 0; $taskSecond -lt $Seconds; $taskSecond++) { Start-Sleep -Seconds 1 }
    Invoke-TaskPktmon @('counters') | Out-Null
    Invoke-TaskPktmon @('list') | Out-Null
}
catch { $taskLines.Add("CHECK: $($_.Exception.Message)") }
finally {
    if ($taskStarted) {
        Invoke-TaskPktmon @('stop') | Out-Null
    }
    foreach ($taskName in $taskFilters) {
        Invoke-TaskPktmon @('filter', 'remove', $taskName) | Out-Null
    }
    $taskLines.Add("Finished: $(Get-Date -Format o); only this check's session/filters were removed.")
    $taskLines | Set-Content -LiteralPath $ReportPath
}
