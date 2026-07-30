<#
 Publishes the PWA shell (wwwroot) to the PUBLIC ionity-wifi-drive repository
 so Android/iOS devices can install the app from GitHub Pages without a login.
 Only UI files are published — no server code, tokens or user data.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$www  = Join-Path $root 'src\IonityLocalDrive\wwwroot'
$repo = 'Ionity-Global-Pty-Ltd/ionity-wifi-drive'
$tmp  = Join-Path $env:TEMP ('ionity-pwa-' + [guid]::NewGuid())

Write-Host "==> Preparing shell from $www" -ForegroundColor Cyan
New-Item -ItemType Directory -Path $tmp | Out-Null
git clone "https://github.com/$repo.git" $tmp
Get-ChildItem $tmp -Exclude '.git' | Remove-Item -Recurse -Force
Copy-Item "$www\*" $tmp -Recurse -Force

# GitHub Pages serves from a subpath: relative start_url/scope, no share_target
# (share_target POSTs to the LAN server, not to Pages).
$manifest = Get-Content (Join-Path $tmp 'manifest.webmanifest') -Raw | ConvertFrom-Json
$manifest.start_url = './'
$manifest.scope = './'
$manifest.PSObject.Properties.Remove('share_target')
foreach ($icon in $manifest.icons) { $icon.src = $icon.src.TrimStart('/') }
$manifest | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $tmp 'manifest.webmanifest') -NoNewline

Push-Location $tmp
git add -A
if (git status --porcelain) {
    git commit -m 'Publish Ionity Wi-Fi Drive PWA shell'
    git push origin main
    Write-Host '==> Published.' -ForegroundColor Green
} else {
    Write-Host '==> Shell unchanged, nothing to publish.' -ForegroundColor Yellow
}
Pop-Location
Remove-Item $tmp -Recurse -Force
