# Ionity Local Drive host setup — run as Administrator once on the Windows host.
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe "-ExecutionPolicy Bypass -File `"$PSCommandPath`"" -Verb RunAs
    exit
}

foreach ($rule in @(
    @{ Name = 'Ionity Local Drive HTTP'; Protocol = 'TCP'; Port = '80,8080,9080' },
    @{ Name = 'Ionity Local Drive HTTPS'; Protocol = 'TCP'; Port = '443,8443,9443' },
    @{ Name = 'Ionity Local Drive mDNS'; Protocol = 'UDP'; Port = '5353' }
)) {
    Remove-NetFirewallRule -DisplayName $rule.Name -ErrorAction SilentlyContinue
    New-NetFirewallRule -DisplayName $rule.Name -Direction Inbound -Action Allow `
        -Protocol $rule.Protocol -LocalPort $rule.Port -Profile Any -RemoteAddress LocalSubnet | Out-Null
}

$ca = Join-Path $PSScriptRoot 'ionity-data\ionity-root-ca.crt'
if (Test-Path $ca) {
    Import-Certificate -FilePath $ca -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
}

Write-Host ''
Write-Host 'Ionity Local Drive firewall ports are open.' -ForegroundColor Green
Write-Host 'Start IonityLocalDrive-win-x64.exe, then scan the HTTP setup QR.' -ForegroundColor Cyan
Read-Host 'Press Enter to close'
