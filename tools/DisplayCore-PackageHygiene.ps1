# Exact framework exception to the secret/credential filename guard. This is code,
# not a secrets document. Fail closed on wrong identity, location or signature.
function Test-DisplayCoreTrustedFrameworkAssembly {
    param([IO.FileInfo]$File, [string]$PublishDirectory)
    try {
        if ($null -eq $File -or -not $File.Exists -or
            $File.Name -ine 'Microsoft.Extensions.Configuration.UserSecrets.dll' -or
            $File.Directory.FullName -ine [IO.Path]::GetFullPath($PublishDirectory).TrimEnd('\', '/')) { return $false }
        $identity = [Reflection.AssemblyName]::GetAssemblyName($File.FullName)
        $token = ([BitConverter]::ToString($identity.GetPublicKeyToken())).Replace('-', '').ToLowerInvariant()
        if ($identity.Name -cne 'Microsoft.Extensions.Configuration.UserSecrets' -or $token -cne 'adb9793829ddae60') { return $false }
        $signature = Get-AuthenticodeSignature -LiteralPath $File.FullName
        return $signature.Status -eq [Management.Automation.SignatureStatus]::Valid -and
            $signature.SignerCertificate.Subject -match '^CN=\.NET, O=Microsoft Corporation,'
    }
    catch { return $false }
}
