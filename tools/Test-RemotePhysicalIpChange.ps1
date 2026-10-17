param(
    [ValidateRange(60, 600)][int]$Seconds = 300,
    [string]$ReportPath = 'C:\Project\Monitor\artifacts\remote-ip-change-acceptance.json',
    [string]$FinishPath = 'C:\Project\Monitor\artifacts\remote-ip-change-finish.txt'
)

# A temporary ActiveStore-only DHCP test. Never changes DNS, credentials or firewall.
# The finally block returns ONLY the verified Wi-Fi adapter to its original fixed IPv4.
$ErrorActionPreference = 'Stop'
$taskInterfaceIndex = 5
$taskInterfaceGuid = '{18E84213-0AAE-4DCC-A347-4EF886AAEB82}'
$taskOldAddress = '192.168.1.160'
$taskSettingsPath = 'C:\Users\Aditya\AppData\Local\DisplayCore\remote-control.json'
$taskChanged = $false
$taskBaselineSettings = $null
$taskReport = [ordered]@{
    Started = (Get-Date -Format o)
    Status = 'Validating'
    OldAddress = $taskOldAddress
    TemporaryAddress = $null
    Deadline = $null
    Samples = @()
    Errors = @()
    RestoreSucceeded = $false
}

function Save-TaskReport {
    $taskReport | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
}
function Assert-TaskAdapter {
    $taskAdapter = Get-NetAdapter -InterfaceIndex $taskInterfaceIndex
    if ($taskAdapter.InterfaceGuid.ToString().Trim('{}') -ne $taskInterfaceGuid.Trim('{}') -or
        $taskAdapter.Name -ne 'Wi-Fi') {
        throw 'The expected Wi-Fi adapter no longer matches; no other interface will be changed.'
    }
}
function Invoke-TaskAddress([string[]]$Arguments) {
    $taskOutput = @(& 'C:\Windows\System32\netsh.exe' interface ipv4 set address @Arguments 2>&1)
    if ($LASTEXITCODE -ne 0) { throw ('Address configuration failed: ' + ($taskOutput -join ' ')) }
}
function Get-TaskSnapshot {
    $taskIPs = @(Get-NetIPAddress -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4 |
        Select-Object IPAddress, PrefixLength, AddressState, PrefixOrigin)
    $taskProfile = @(Get-NetConnectionProfile -InterfaceIndex $taskInterfaceIndex |
        Select-Object InterfaceAlias, NetworkCategory)
    $taskPreferences = Get-Content -LiteralPath $taskSettingsPath -Raw | ConvertFrom-Json
    $taskDevicesUnchanged = $true
    if ($null -ne $taskBaselineSettings) {
        if (@($taskPreferences.Devices).Count -ne @($taskBaselineSettings.Devices).Count) {
            $taskDevicesUnchanged = $false
        }
        foreach ($taskPrevious in @($taskBaselineSettings.Devices)) {
            $taskMatch = @($taskPreferences.Devices | Where-Object { $_.Id -eq $taskPrevious.Id })
            if ($taskMatch.Count -ne 1 -or $taskMatch[0].CredentialHash -ne $taskPrevious.CredentialHash -or
                $taskMatch[0].Revoked -ne $taskPrevious.Revoked) { $taskDevicesUnchanged = $false }
        }
    }
    [ordered]@{
        At = (Get-Date -Format o)
        Addresses = $taskIPs
        Profile = $taskProfile
        Dhcp = (Get-NetIPInterface -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4).Dhcp.ToString()
        DnsServers = @((Get-DnsClientServerAddress -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4).ServerAddresses)
        Listener = @(Get-NetTCPConnection -State Listen -LocalPort 48729 -ErrorAction SilentlyContinue |
            Select-Object LocalAddress, LocalPort, OwningProcess)
        ServerId = $taskPreferences.ServerId
        Hostname = $taskPreferences.LocalHostname
        SelectedAddress = $taskPreferences.SelectedAddress
        DeviceIdentities = @($taskPreferences.Devices | Select-Object Id, Name, Revoked)
        DeviceCredentialsAndRevocationUnchanged = $taskDevicesUnchanged
    }
}

try {
    $taskPrincipal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $taskPrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Administrator access is required; no settings changed.'
    }
    if (Test-Path -LiteralPath $FinishPath) { throw 'A stale finish marker exists; no settings changed.' }
    Assert-TaskAdapter
    $taskIPs = @(Get-NetIPAddress -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4)
    $taskIPInterface = Get-NetIPInterface -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4
    $taskProfiles = @(Get-NetConnectionProfile -InterfaceIndex $taskInterfaceIndex)
    $taskDns = @((Get-DnsClientServerAddress -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4).ServerAddresses)
    $taskRoutes = @(Get-NetRoute -InterfaceIndex $taskInterfaceIndex -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0')
    if ($taskIPs.Count -ne 1 -or $taskIPs[0].IPAddress -ne $taskOldAddress -or
        $taskIPs[0].PrefixLength -ne 24 -or $taskIPs[0].PrefixOrigin.ToString() -ne 'Manual' -or
        $taskIPInterface.Dhcp.ToString() -ne 'Disabled' -or $taskProfiles.Count -ne 1 -or
        $taskProfiles[0].NetworkCategory.ToString() -ne 'Private' -or
        $taskDns.Count -ne 1 -or $taskDns[0] -ne '192.168.1.1' -or
        $taskRoutes.Count -ne 1 -or $taskRoutes[0].NextHop -ne '192.168.1.1' -or
        $taskRoutes[0].RouteMetric -ne 0) {
        throw 'Baseline changed from the approved fixed-IP configuration; no settings changed.'
    }
    $taskBaselineSettings = Get-Content -LiteralPath $taskSettingsPath -Raw | ConvertFrom-Json
    $taskReport.Baseline = Get-TaskSnapshot
    Save-TaskReport
    $taskChanged = $true # Restore even if netsh only partially succeeds.
    Invoke-TaskAddress @('name=5', 'source=dhcp', 'store=active')
    $taskDeadline = (Get-Date).AddSeconds($Seconds)
    $taskIdentificationDeadline = (Get-Date).AddSeconds(10)
    $taskLeaseDeadline = (Get-Date).AddSeconds(45)
    $taskReport.Status = 'DhcpActive'
    $taskReport.Deadline = $taskDeadline.ToString('o')
    Save-TaskReport
    while ((Get-Date) -lt $taskDeadline -and -not (Test-Path -LiteralPath $FinishPath)) {
        Assert-TaskAdapter
        $taskSnapshot = Get-TaskSnapshot
        $taskReport.Samples += $taskSnapshot
        $taskPreferred = @($taskSnapshot.Addresses | Where-Object {
            $_.AddressState.ToString() -eq 'Preferred' -and $_.IPAddress -like '192.168.1.*' -and $_.PrefixLength -eq 24
        })
        if ($taskPreferred.Count -eq 1) {
            $taskReport.TemporaryAddress = $taskPreferred[0].IPAddress
            if ($taskPreferred[0].IPAddress -eq $taskOldAddress) {
                $taskReport.Status = 'DhcpReturnedSameAddress'
            } else { $taskReport.Status = 'ChangedAddress' }
        }
        if (@($taskSnapshot.Profile | Where-Object { $_.NetworkCategory.ToString() -eq 'Public' }).Count -gt 0) {
            # NLA can briefly report Public while identifying a just-obtained lease.
            # Never mark this as test-ready or permit HTTP on that Public address.
            $taskActiveAddresses = @($taskSnapshot.Addresses | ForEach-Object { $_.IPAddress })
            if (@($taskSnapshot.Listener | Where-Object { $_.LocalAddress -in $taskActiveAddresses }).Count -gt 0) {
                throw 'An HTTP listener overlaps a Public Wi-Fi address; ending the test immediately.'
            }
            $taskReport.Status = 'WaitingForPrivateIdentification'
            if ((Get-Date) -gt $taskIdentificationDeadline) {
                throw 'Wi-Fi identification remains Public after 10 seconds; restoring the original address.'
            }
        }
        if (($taskSnapshot.DnsServers -join ',') -ne '192.168.1.1') {
            throw 'DNS no longer matches baseline; ending the test. This helper never changes DNS.'
        }
        if ($null -eq $taskReport.TemporaryAddress -and (Get-Date) -gt $taskLeaseDeadline) {
            throw 'No eligible same-LAN DHCP lease within 45 seconds; restoring the fixed address.'
        }
        Save-TaskReport
        Start-Sleep -Seconds 2
    }
}
catch {
    $taskReport.Errors += $_.Exception.Message
}
finally {
    if ($taskChanged) {
        $taskReport.Status = 'Restoring'
        Save-TaskReport
        try {
            Assert-TaskAdapter
            Invoke-TaskAddress @('name=5', 'source=static', 'address=192.168.1.160', 'mask=255.255.255.0',
                'gateway=192.168.1.1', 'gwmetric=0', 'store=active')
            Start-Sleep -Seconds 8
            $taskReport.AfterRestore = Get-TaskSnapshot
            $taskRestoredIPs = @($taskReport.AfterRestore.Addresses)
            $taskRestoredRoutes = @(Get-NetRoute -InterfaceIndex 5 -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0')
            $taskReport.RestoreSucceeded = ($taskReport.AfterRestore.Dhcp -eq 'Disabled' -and
                $taskRestoredIPs.Count -eq 1 -and $taskRestoredIPs[0].IPAddress -eq $taskOldAddress -and
                $taskRestoredIPs[0].PrefixLength -eq 24 -and
                ($taskReport.AfterRestore.DnsServers -join ',') -eq '192.168.1.1' -and
                $taskRestoredRoutes.Count -eq 1 -and $taskRestoredRoutes[0].NextHop -eq '192.168.1.1' -and
                $taskRestoredRoutes[0].RouteMetric -eq 0)
        }
        catch { $taskReport.Errors += ('RESTORE: ' + $_.Exception.Message) }
    }
    $taskReport.Status = if ($taskChanged -and $taskReport.RestoreSucceeded) { 'Restored' }
        elseif ($taskChanged) { 'RestoreNeedsAttention' } else { 'NotStarted' }
    $taskReport.Finished = (Get-Date -Format o)
    Save-TaskReport
}
