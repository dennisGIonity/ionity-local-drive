<#
 Ionity Local Drive — build everything.
 Produces:
   dist\IonityLocalDrive-win-x64.exe      (portable single-file Windows app)
   dist\ionity-local-drive-linux-x64.sh   (self-extracting Linux installer/runner)
   dist\ionity-local-drive-linux-x64.tar.gz
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\IonityLocalDrive\IonityLocalDrive.csproj'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null

Write-Host "==> Publishing win-x64 (portable exe)" -ForegroundColor Cyan
dotnet publish $proj -c Release -r win-x64 -o (Join-Path $dist 'win-x64') `
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none
if ($LASTEXITCODE) { throw "win-x64 publish failed" }
Copy-Item (Join-Path $dist 'win-x64\IonityLocalDrive.exe') (Join-Path $dist 'IonityLocalDrive-win-x64.exe') -Force
Copy-Item (Join-Path $PSScriptRoot 'ionity-host-setup.ps1') (Join-Path $dist 'ionity-host-setup.ps1') -Force

Write-Host "==> Publishing linux-x64" -ForegroundColor Cyan
dotnet publish $proj -c Release -r linux-x64 -o (Join-Path $dist 'linux-x64') `
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none
if ($LASTEXITCODE) { throw "linux-x64 publish failed" }

Write-Host "==> Publishing linux-arm64 (Raspberry Pi 5)" -ForegroundColor Cyan
dotnet publish $proj -c Release -r linux-arm64 -o (Join-Path $dist 'linux-arm64') `
  -p:PublishSingleFile=true -p:SelfContained=true -p:DebugType=none
if ($LASTEXITCODE) { throw "linux-arm64 publish failed" }

Write-Host "==> Creating Linux tar.gz + self-extracting .sh files" -ForegroundColor Cyan
$tar = Join-Path $dist 'ionity-local-drive-linux-x64.tar.gz'
if (Test-Path $tar) { Remove-Item $tar }
tar -czf $tar -C (Join-Path $dist 'linux-x64') .
if ($LASTEXITCODE) { throw "tar failed" }

# Self-extracting shell script: header + embedded tarball
$header = Get-Content (Join-Path $PSScriptRoot 'linux-selfextract-header.sh') -Raw
$header = $header -replace "`r`n", "`n"
$outSh = Join-Path $dist 'ionity-local-drive-linux-x64.sh'
$headerBytes = [Text.Encoding]::UTF8.GetBytes($header)
$tarBytes = [IO.File]::ReadAllBytes($tar)
$fs = [IO.File]::Create($outSh)
$fs.Write($headerBytes, 0, $headerBytes.Length)
$fs.Write($tarBytes, 0, $tarBytes.Length)
$fs.Close()

$armTar = Join-Path $dist 'ionity-local-drive-linux-arm64.tar.gz'
if (Test-Path $armTar) { Remove-Item $armTar }
tar -czf $armTar -C (Join-Path $dist 'linux-arm64') .
if ($LASTEXITCODE) { throw "arm64 tar failed" }
$armOutSh = Join-Path $dist 'ionity-local-drive-linux-arm64.sh'
$armTarBytes = [IO.File]::ReadAllBytes($armTar)
$fs = [IO.File]::Create($armOutSh)
$fs.Write($headerBytes, 0, $headerBytes.Length)
$fs.Write($armTarBytes, 0, $armTarBytes.Length)
$fs.Close()

Write-Host ""
Write-Host "Done! Artifacts in $dist :" -ForegroundColor Green
Get-ChildItem $dist -File | Format-Table Name, @{n='Size (MB)';e={[math]::Round($_.Length/1MB,1)}}
