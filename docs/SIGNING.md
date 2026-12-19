# Kod imzosi (Authenticode)

> **Holat:** bu repoda imzolash **skriptlari va CI** tayyor, lekin haqiqiy imzolash hali bajarilmagan
> (sertifikat yo'q; skriptlar Windows'da ishga tushirilmagan).

## Nima uchun kerak
Imzosiz `TgDisk.exe` ni Windows SmartScreen "noma'lum nashriyotchi" deb to'sishi mumkin. Imzo muallifni tasdiqlaydi va fayl o'zgarmaganini kafolatlaydi.

## Variantlar
| Variant | Izoh |
|---|---|
| OV/EV sertifikat (DigiCert, Sectigo, ...) | Pullik. EV SmartScreen obro'sini darhol beradi; OV obro'ni vaqt o'tib yig'adi. Hozir kalitlar odatda USB token/HSM'da — `-Thumbprint` bilan. |
| Azure Trusted Signing | Bulutda, arzon; alohida `signtool` dlib sozlamasi kerak. |
| SignPath Foundation | Ochiq kodli loyihalar uchun bepul; loyiha GPL-3.0 bo'lgani uchun ariza berish mumkin. |

## Mahalliy imzolash
```powershell
$env:TGDISK_SIGN_PFX = 'C:\secure\cert.pfx'
$env:TGDISK_SIGN_PASSWORD = '...'      # buyruq satriga yozmang
./build/publish.ps1 -Version 1.0.0 -Sign
```
Natija: `artifacts/TgDisk-1.0.0-win-x64.zip` va `artifacts/SHA256SUMS.txt`. Imzosiz yig'ma nomiga `-UNSIGNED` qo'shiladi.

## GitHub Actions
`v*` tegi qo'yilganda `.github/workflows/release.yml` ishlaydi. Secret'lar: `SIGN_PFX_BASE64` (pfx'ning base64'i), `SIGN_PFX_PASSWORD`. Ular bo'lmasa imzosiz release yaratiladi.

## Tekshirish
```powershell
signtool verify /pa /v TgDisk.exe
Get-FileHash TgDisk-1.0.0-win-x64.zip -Algorithm SHA256   # SHA256SUMS.txt bilan solishtiring
```

## Xavfsizlik
`.pfx`/`.p12` va parollarni **hech qachon** commit qilmang (`.gitignore`da bor). Imzolashda vaqt tamg'asi (`/tr`) majburiy — sertifikat muddati tugagach ham imzo amal qiladi.
