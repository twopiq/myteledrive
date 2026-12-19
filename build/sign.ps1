<#
 Authenticode imzolash (signtool). Sertifikat va parol REPOGA YOZILMAYDI — faqat muhit o'zgaruvchilari/CI secret'lari orqali.
   -Files        imzolanadigan fayllar
   -PfxPath      .pfx fayli yo'li (yoki TGDISK_SIGN_PFX muhit o'zgaruvchisi)
   -PfxPassword  parol (yoki TGDISK_SIGN_PASSWORD) — buyruq satrida qoldirmaslik uchun muhitdan o'qiladi
   -Thumbprint   sertifikat do'konidagi (CurrentUser\My) sertifikat barmoq izi (pfx o'rniga, masalan USB token/EV uchun)
#>
param(
    [Parameter(Mandatory)][string[]]$Files,
    [string]$PfxPath = $env:TGDISK_SIGN_PFX,
    [string]$PfxPassword = $env:TGDISK_SIGN_PASSWORD,
    [string]$Thumbprint = $env:TGDISK_SIGN_THUMBPRINT,
    [string]$TimestampUrl = $(if ($env:TGDISK_TIMESTAMP_URL) { $env:TGDISK_TIMESTAMP_URL } else { 'http://timestamp.digicert.com' })
)
$ErrorActionPreference = 'Stop'

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    $found = Get-ChildItem $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $found) { throw 'signtool.exe topilmadi (Windows SDK kerak).' }
    return $found.FullName
}

if (-not $PfxPath -and -not $Thumbprint) { throw 'Sertifikat berilmagan: -PfxPath yoki -Thumbprint.' }
$signtool = Find-SignTool
foreach ($f in $Files) {
    if (-not (Test-Path $f)) { throw "Fayl yo'q: $f" }
    $args = @('sign', '/fd', 'SHA256', '/td', 'SHA256', '/tr', $TimestampUrl)
    if ($Thumbprint) { $args += @('/sha1', $Thumbprint) }
    else { $args += @('/f', $PfxPath); if ($PfxPassword) { $args += @('/p', $PfxPassword) } }
    $args += $f
    & $signtool @args
    if ($LASTEXITCODE -ne 0) { throw "Imzolash muvaffaqiyatsiz: $f" }
    & $signtool verify /pa /v $f | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Imzo tekshiruvi muvaffaqiyatsiz: $f" }
    Write-Host "Imzolandi: $f"
}
