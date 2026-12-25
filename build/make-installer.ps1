<#
 O'rnatuvchi (TgDisk-Setup-<versiya>.exe) yig'adi. Avval build/publish.ps1 ishlagan bo'lishi kerak (artifacts\portable-win-x64\TgDisk.exe).
   ./build/make-installer.ps1 -Version 1.0.0 [-Sign]
 Kerak: Inno Setup 6 (ISCC.exe; yo'q bo'lsa choco bilan o'rnatiladi), WinFsp MSI (artifacts\winfsp.msi; yo'q bo'lsa
 github.com/winfsp/winfsp dan so'nggi 2.x reliz yuklanadi — `gh` kerak). Natija: artifacts\TgDisk-Setup-<versiya>.exe, SHA256SUMS.txt ga qo'shiladi.
#>
param([Parameter(Mandatory)][string]$Version, [switch]$Sign, [string]$WinFspMsi)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$art = Join-Path $root 'artifacts'
$src = Join-Path $art 'portable-win-x64'
if (-not (Test-Path (Join-Path $src 'TgDisk.exe'))) { throw 'Avval ./build/publish.ps1 ni ishga tushiring.' }

# --- WinFsp MSI ---
$msi = if ($WinFspMsi) { $WinFspMsi } else { Join-Path $art 'winfsp.msi' }
if (-not (Test-Path $msi)) {
    $tmp = Join-Path $art 'winfsp-dl'; if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
    New-Item -ItemType Directory $tmp | Out-Null
    gh release download --repo winfsp/winfsp --pattern 'winfsp-*.msi' --dir $tmp --clobber
    if ($LASTEXITCODE -ne 0) { throw 'WinFsp MSI yuklanmadi (gh release download).' }
    $f = Get-ChildItem $tmp -Filter 'winfsp-*.msi' | Select-Object -First 1
    if (-not $f -or $f.Name -notmatch '^winfsp-2\.') { throw "Kutilmagan WinFsp fayli: $($f.Name) (2.x kerak; tekshiring)." }
    Move-Item $f.FullName $msi -Force; Remove-Item $tmp -Recurse -Force
}
$msiHash = (Get-FileHash $msi -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host "WinFsp MSI: $msi  sha256=$msiHash"

# --- Inno Setup ---
$iscc = Get-ChildItem "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $iscc) {
    choco install innosetup --no-progress -y | Out-Host
    $iscc = Get-ChildItem "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
}
if (-not $iscc) { throw 'Inno Setup (ISCC.exe) topilmadi.' }
& $iscc.FullName "/DVersion=$Version" "/DSourceDir=$src" "/DWinFspMsi=$msi" "/DOutDir=$art" (Join-Path $root 'installer\TgDisk.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC muvaffaqiyatsiz.' }

$setup = Join-Path $art "TgDisk-Setup-$Version.exe"
if (-not (Test-Path $setup)) { throw "O'rnatuvchi yaratilmadi: $setup" }
if ($Sign) { & "$PSScriptRoot\sign.ps1" -Files $setup }
else { Write-Warning "IMZOSIZ o'rnatuvchi: Windows SmartScreen 'Noma'lum nashriyotchi' ogohlantirishi mumkin ('Qo'shimcha ma'lumot' → 'Baribir ishga tushirish')." }

$h = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Add-Content (Join-Path $art 'SHA256SUMS.txt') "$h  $(Split-Path $setup -Leaf)" -Encoding ascii
Write-Host "Tayyor: $setup"
