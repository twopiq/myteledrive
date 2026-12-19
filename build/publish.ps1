<#
 Portable TgDisk.exe ni yig'adi, (ixtiyoriy) imzolaydi, zip va SHA256SUMS.txt yaratadi.
   ./build/publish.ps1 -Version 1.0.0            # imzosiz
   ./build/publish.ps1 -Version 1.0.0 -Sign      # sign.ps1 orqali (TGDISK_SIGN_* muhit o'zgaruvchilari)
 Natija: artifacts/TgDisk-<versiya>-win-x64[-UNSIGNED].zip + SHA256SUMS.txt
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Sign
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'artifacts\portable-win-x64'
$dist = Join-Path $root 'artifacts'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

dotnet publish "$root\src\TgDisk.App" -p:PublishProfile=portable-win-x64 -p:Version=$Version --nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish muvaffaqiyatsiz.' }

$exe = Join-Path $out 'TgDisk.exe'
if (-not (Test-Path $exe)) { throw "TgDisk.exe topilmadi: $exe" }

if ($Sign) { & "$PSScriptRoot\sign.ps1" -Files $exe }
else { Write-Warning 'IMZOSIZ yig''ma: Windows SmartScreen ogohlantirishi mumkin.' }

$suffix = if ($Sign) { '' } else { '-UNSIGNED' }
$zip = Join-Path $dist "TgDisk-$Version-win-x64$suffix.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$out\*" -DestinationPath $zip

$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$exeHash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
@("$hash  $(Split-Path $zip -Leaf)", "$exeHash  TgDisk.exe") | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
Write-Host "Tayyor: $zip"
