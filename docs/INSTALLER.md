# O'rnatuvchi (TgDisk-Setup-<versiya>.exe)

Foydalanuvchi uchun: `TgDisk-Setup-X.Y.Z.exe` ni ishga tushiring → "Next" → tayyor.
- Dastur `%LOCALAPPDATA%\Programs\TgDisk` ga o'rnatiladi (administrator kerak EMAS). Ma'lumotlar (sessiya, sozlama, kesh, navbat) shu papkadagi `TgDisk-data` da.
- **Kerakli kutubxonalar o'zi o'rnatiladi:** .NET alohida kerak emas (dastur o'zida olib yuradi); **WinFsp** (T: diskini beradi) o'rnatuvchi ichida bor va o'rnatilmagan bo'lsa o'rnatiladi — faqat shu qadamda Windows bir marta "administrator ruxsati" (UAC) so'raydi. Rad etilsa dastur WebDAV zaxira rejimida ishlaydi.
- Imzosiz bo'lgani uchun Windows SmartScreen "Noma'lum nashriyotchi" desa: "Qo'shimcha ma'lumot" → "Baribir ishga tushirish".
- O'chirish: Sozlamalar → Ilovalar → TgDisk. `TgDisk-data` va WinFsp QOLDIRILADI (ma'lumotni yo'qotmaslik uchun); kerak bo'lsa qo'lda o'chiring.
- Yangilanish: dastur ichidagi avto-yangilash (zip) o'rnatilgan papkada ishlaydi; yangi o'rnatuvchini ustidan ishga tushirish ham mumkin (ma'lumotlarga tegmaydi).

Yig'ish (GitHub Actions `release.yml` o'zi qiladi; qo'lda): `build/publish.ps1 -Version X` → `build/make-installer.ps1 -Version X` (Inno Setup 6 va `gh` kerak; WinFsp MSI `winfsp/winfsp` relizidan so'nggi 2.x yuklanadi). Skript: `installer/TgDisk.iss`.
