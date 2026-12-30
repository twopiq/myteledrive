# Windows'dagi agent uchun topshiriq: TgDisk real testlari

Bu hujjat **Windows kompyuterida ishlayotgan Claude Code agenti** uchun. Vazifa: `TgDiskTest.exe` / `TgDisk.exe` ni haqiqiy Telegram akkaunti va WinFsp bilan sinab, natijani `test-report.md` ga yozish. Kodni **o'zgartirmang** va hech narsani `git push` qilmang; faqat sinang va hisobot yozing.

## Qoidalar
- Faqat **sinov** Telegram akkaunti va sinov papkasi (`C:\TgDiskTest`). Boshqa fayllarga tegmang.
- `api_hash`, telefon, sessiya, `vault.bin` mazmunini hisobotga va chatga **yozmang**. Jurnaldan parchalar olganda ularni `***` bilan almashtiring.
- Telegram kodi / 2FA paroli kerak bo'lsa, foydalanuvchidan so'rang (u kiritadi). O'zingiz taxmin qilmang.
- FLOOD_WAIT ko'rsangiz kuting va jurnalga yozing, aylanib o'tmang.
- Har testda: **NATIJA = O'TDI / YIQILDI / SINALMADI**, dalil (jurnal qatori, hash, vaqt) va sabab. Sinay olmagan narsani "o'tdi" demang.
- Buyruqlar uchun **CMD** ishlating (PowerShell faqat zarur bo'lsa).

## Joylar
- Ilova: `C:\TgDiskTest\` (yoniga `TgDisk-data\`). Disk: `T:`.
- Jurnal: `C:\TgDiskTest\TgDisk-data\logs\registro.log`. Qidirish: `findstr /S /I /C:"matn" TgDisk-data\logs\*.log` (ilova papkasidan).
- Oxirgi qatorlar: `powershell -NoProfile -Command "Get-Content TgDisk-data\logs\registro.log -Tail 60"`.
- Yangi build kerak bo'lsa: repo ildizida `powershell -NoProfile -ExecutionPolicy Bypass -File build/publish.ps1 -Version 0.1.1`, zip'ni `C:\TgDiskTest` ga oching (`TgDisk-data` papkasini O'CHIRMANG).

## Birinchi tekshiriladigan joylar (shu tartibda)

### T1. Ishga tushish va ulanish
1. `TgDisk.exe` ni ishga tushiring. `T:` paydo bo'lishi kerak.
2. Jurnalda `Disk T: ulandi` satri bor, xato yo'q.
3. **Tekshiring:** ".exe ni T: dan ochish" — `T:` ga kichik `.exe` (masalan `notepad.exe` nusxasi) qo'yib, Explorer'dan ishga tushiring. "Файловая система тома не распознана" chiqmasligi kerak.

### T2. Yuklash tezligi (asosiy maqsad)
Sozlama: `ParallelTransfers` = 10 (yangi standart). 
1. ~200 MB tasodifiy fayl yarating: `fsutil file createnew C:\TgDiskTest\_src\r200.bin 209715200`, uni `T:\` ga nusxalang.
2. Jurnalda `Yuklash tugadi: …, o'rtacha X MiB/s` satrini toping. **Yozing:** X, FLOOD_WAIT bor-yo'qligi (`findstr /I "FLOOD_WAIT"`).
3. Imkon bo'lsa 1–2 GB fayl bilan takrorlang va tezlikni solishtiring.
4. Taqqoslash: ilgari 2,7 GB ≈ 50 daqiqa (~0,9 MiB/s). Yangi tezlik shundan qanchaga farq qiladi?

### T3. Butunlik va o'qish
1. Yuklangan fayl hash'ini manba bilan solishtiring: `certutil -hashfile <fayl> SHA256` (T: va manba).
2. Faylni nusxalab olib hash'ni tekshiring.
3. Jurnalda `O'qish xatosi` satrlari yo'qligini tekshiring.

### T4. Chiqarib tashlangan fayl (faqat mahalliy)
Standart chiqarish shablonlari ichida `*.tmp`, `~$*`, `Thumbs.db` bor.
1. `T:\keep.tmp` yarating (matn yozing).
2. Tray menyusidan **to'liq chiqing**, qayta ishga tushiring.
3. **Kutilgan:** `T:\keep.tmp` mavjud, hajmi to'g'ri, mazmuni o'qiladi (avval yo'qolardi/bo'sh bo'lardi).
4. `T:\keep.tmp` nomini `T:\keep.txt` ga o'zgartiring. **Kutilgan:** bir necha soniyadan keyin Telegram kanalida paydo bo'ladi (jurnalda `Yuklash`).

### T5. Rasm importi
1. Foydalanuvchidan telefondan **TgDisk kanaliga** rasm yuborishni (yoki forward qilishni) so'rang.
2. Ilovada "Sinxronlash" (tray) bosing.
3. **Kutilgan:** `T:\Telegram\photo_<id>.jpg` paydo bo'ladi, ochiladi, hajmi >0. Jurnalda `Kanaldan N ta fayl diskka qo'shildi`.
4. Rasmni `T:` dan boshqa joyga nusxalab, ochilishini tekshiring.

### T6. Kesh va chiqish
1. T2 dagi fayl yuklanganidan keyin uni `T:` dan o'qing (jurnalda Telegram'dan o'qish xatosi bo'lmasin; mahalliy nusxadan keladi).
2. Tray orqali chiqing. Keyin `C:\TgDiskTest\TgDisk-data\` ichidagi `staging` va `cache` papkalarida **yuklab bo'lingan** fayl nusxalari qolmaganini tekshiring (yuklanmagan va chiqarib tashlangan fayllar qolishi normal).

### T7. FLOOD_WAIT va qotish
`findstr /I "FLOOD_WAIT" TgDisk-data\logs\*.log` — chiqqan satrlar: `FLOOD_WAIT Ns (operatsiya)`. Operatsiyalar ro'yxatini va eng uzun kutishni yozing. Agar fayl o'qish paytida N > 60 bo'lsa, o'qish daqiqalab qotmay xato qaytarishi kerak.

### T8. Ikkinchi Windows foydalanuvchisi (faqat foydalanuvchi ruxsat bersa)
1. Birinchi foydalanuvchida ilova bir marta ochilib yopilgan bo'lishi shart (seyf TGD2 ga ko'chadi).
2. Boshqa Windows foydalanuvchisiga o'ting, `C:\TgDiskTest\TgDisk.exe` ni ishga tushiring.
3. **Kutilgan:** qayta login so'ramaydi, `T:` ulanadi. Birinchi foydalanuvchida ilova yopiq bo'lishi kerak (ikkalasi bir vaqtda ishlamasin).

### T9. Yuklash navbatini boshqarish
Tray menyusi → **Yuklash navbati** (yoki asosiy oynadagi tugma). Katta fayl (≥500 MB) va 2–3 kichik fayl nusxalang.
1. Katta fayl yuklanayotganda oyna ochiq: jarayon foizi har soniya o'sib borishi kerak.
2. **Hammasini to'xtatish** → yuklash to'xtaydi, holat "To'xtatilgan". Telegram kanalida tayyor bo'lgan bo'laklar (masalan 2/8) O'CHIRILMASLIGI kerak (log: `davom etilmoqda`). **Davom ettirish** → faqat yetishmagan bo'laklar yuklanadi, kanalda dublikat bo'lmasligi kerak. Qo'shimcha: dasturdan chiqib qayta kiring va davom ettiring — yana shu yerdan davom etishi kerak. 5 va 6-qadamlarda ham diskni ulash navbat tugashini KUTMASLIGI kerak.
3. Kichik faylni tanlab **Birinchiga** bosing: u keyingi navbatda yuklanadi (kanalda xabarlar tartibini tekshiring).
4. **To'xtatish** (bitta fayl) → qolganlari yuklanadi, bu fayl "To'xtatilgan" turadi → **Davom ettirish**.
5. Yangi faylni **Navbatdan olib tashlash**: tasdiq so'raladi; fayl `T:` da qoladi, Telegram'ga yuklanmaydi; dasturdan chiqib qayta kiring — fayl hajmi va mazmuni saqlangan.
6. Navbatni to'xtatib dasturdan chiqing, qayta kiring: to'xtatilgan fayllar to'xtatilgan holda qolishi kerak.

## Hisobot formati (`C:\TgDiskTest\test-report.md`)
```
# TgDisk real test hisoboti — <sana>
Build: <versiya/commit>   Windows: <versiya>   WinFsp: <versiya>
| Test | Natija | Dalil / izoh |
|------|--------|--------------|
| T1 | O'TDI/YIQILDI/SINALMADI | ... |
...
## Yiqilgan testlar: jurnal parchalari (maxfiy ma'lumotlarsiz)
## Kuzatuvlar (tezlik, FLOOD_WAIT, kutilmagan xatti-harakat)
```
Tugagach, hisobotni foydalanuvchiga ko'rsating va uni Claude'ning asosiy sessiyasiga yuborishini ayting.

## T10. Yuklash tezligi diagnostikasi (0.1.2 hisobotidan keyin)

Fakt: yuklash 0,09–0,17 MiB/s, o'qish ~2,7 MiB/s, Cloudflare 4 oqimda 4,8 MiB/s. WTelegramClient `UploadFileAsync` barcha 512 KiB qismlarni
BITTA ikkilamchi (media) ulanishida parallel yuboradi (`GetClientForDC(-dc)`), shuning uchun `ParallelTransfers` ulanishlar sonini oshirmaydi.
Sababi isbotlanmagan. Tajribalar (har birida 20 MiB tasodifiy fayl, T: ga ko'chirib, jurnaldagi `Yuklash tugadi` MiB/s ni yozing; o'zgartirilgan sozlamani qaytaring):
1. `ParallelTransfers` = 1, 2, 4, 10 — tezlik o'zgaradimi?
2. Bir vaqtda 2 ta katta fayl yuklash (har biri alohida bo'lak) — jami tezlik oshadimi? (oshsa, bir nechta ulanish yordam beradi.)
3. Yuklash paytida `netstat -ano | findstr <TgDisk PID>`: nechta TCP ulanish, qaysi IP (149.154.x.x / 91.108.x.x). `ping`/`tracert` shu IP'larga.
4. Shu kompyuterdan Telegram Desktop bilan bir xil 20 MiB faylni xuddi shu kanalga yuboring — qancha vaqt? (Tarmoq/provayder chegarasini ajratadi.)
5. Imkon bo'lsa, boshqa tarmoq (telefon hotspot) yoki VPN bilan 4-tajribani takrorlang.
Natijani jadvalda bering; sabab haqida taxmin qilmang, faqat o'lchovlarni.

## T11. Yangi funksiyalar (Bosqich 1–2, commit 4dbb2c4)
Kanal bo'sh bo'lishi kerak. Har qadamda holatni va `registro.log` ni tekshiring.

- **T11.1 Diskni tekshirish:** T: ga 3 ta fayl (biri >128 MiB) yuklang, yuklanib bo'lgach asosiy oynada "Diskni tekshirish" bosing. Kutilgan: "Hammasi joyida: 3 ta fayl". Keyin Telegram kanalida bitta bo'lak xabarini qo'lda o'chiring (yoki ruxsat bo'lmasa shu qadamni o'tkazib yuboring va yozing) va qayta tekshiring: muammoli fayl yo'li chiqishi kerak.
- **T11.2 Savat:** T: dagi faylni Explorer'da o'chiring. Kutilgan: T: dan yo'qoladi, "Savat" oynasida ko'rinadi, Telegram kanalida xabarlari QOLADI. "Tiklash" → fayl T: da qaytadi va o'qiladi (SHA256 mos). Yana o'chirib "Butunlay o'chirish" → xabarlar kanaldan yo'qoladi. Nom band bo'lgandagi "(tiklandi)" qo'shimchasini ham sinang.
- **T11.3 Versiyalar:** T: dagi faylni (masalan txt) 3 marta o'zgartirib saqlang (har safar yuklanib bo'lguncha kuting). Fayl menejerida faylni tanlab "Versiyalar" oching: 2–3 ta eski versiya ko'rinsin. Eskisini tiklang va T: dan o'qib mazmunini tekshiring. 4-marta o'zgartirgach eng eski versiya xabarlari kanaldan o'chishi kerak.
- **T11.4 Eski testlar regressiyasi:** T1, T4, T6, T9 (pauza/davom/chiqish/qayta ishga tushirish) qisqa variantda.
- **T11.5 FLOOD_WAIT ko'rinishi:** o'zi chaqirib bo'lmaydi; agar jurnalda FLOOD_WAIT bo'lsa, shu paytda asosiy oynada "Telegram … soniya kutdirmoqda" yozuvi ko'ringanini yozing.
- Oxirida T: va kanalni yana tozalang (savatni ham bo'shating), hisobot: `reports/real-tests/<sana>-0.1.7-yangi-funksiyalar.md`.

## T12. Bosqich 3 (commit 1e83d28): qidiruv, sozlamalar, tezlik cheklovi
Kanal bo'sh bo'lishi kerak; oxirida T: va kanalni tozalang.

- **T12.1 Qidiruv:** T: ga ichma-ich papkalar bilan 4–5 fayl yuklang (masalan `A\B\hisobot-1.txt`, `hisobot-2.txt`, `A\rasm.png`). Fayl menejerida qidiruv maydoniga `HISOBOT` yozing (katta harf). Kutilgan: ikkala hisobot fayli (papka yo'li bilan) chiqadi, boshqalari yo'q. Natijadan birining nomini o'zgartiring: T: da to'g'ri joyda o'zgargan bo'lsin. Maydonni tozalasangiz joriy papka ro'yxati qaytadi.
- **T12.2 Sozlamalar oynasi:** "Sozlamalar" tugmasi ochiladi, joriy qiymatlar ko'rinadi. Noto'g'ri qiymat (masalan chunk 5, harf) kiriting → saqlang → qayta oching: qiymat chegaraga tushgan (64) yoki eskisi qolgan bo'lsin. `config.json` buzilmagan bo'lsin (TgDisk-data). Tezlikdan boshqa maydon o'zgarganda "qayta ishga tushiring" xabari chiqishi kerak.
- **T12.3 Yuklash cheklovi:** Yuklash chegarasini 1024 KiB/s ga qo'ying (qayta ishga tushirmasdan). 100–200 MiB fayl yuklang va jurnaldagi o'rtacha MiB/s ni o'lchang: ~1,0 MiB/s dan oshmasligi kerak (tarmoq undan sekin bo'lsa, buni yozing). Keyin 0 qiling va tezlik oshganini tekshiring.
- **T12.4 Yuklab olish cheklovi:** Yuklab olish chegarasini 1024 KiB/s qiling, kesh tozalangach (chiqish/qayta kirish) shu fayldan 100 MiB ni T: dan nusxalang (`copy`) va tezlikni o'lchang (~1 MiB/s atrofida). Keyin 0.
- **T12.5 Soat jadvali:** Yuklash chegarasi 512 KiB/s, soatlar: hozirgi soatdan KEYINGI soat (masalan hozir 14:xx bo'lsa 16 – 17) → cheklov hozir amal qilmasligi kerak (tezlik oshiq). Keyin soatlarni hozirgi soatni qamrab oladigan qiling (hozir 14 bo'lsa 13 – 15) → cheklov amal qilsin. Oxirida cheklovlarni 0 va soatlarni 0 – 0 ga qaytaring.
- **T12.6 Regressiya (qisqa):** T9 (pauza/chiqish/davom), T11.2 (savat), T11.3 (versiyalar), "Diskni tekshirish".
- Hisobot: `reports/real-tests/<sana>-0.1.8-bosqich3.md` (versiya 0.1.8, `publish.ps1 -Version 0.1.8`).

## T13. Bosqich 4: shifrlash (versiya 0.1.9)
Muhim: bu testda tiklash kaliti hisobotga YOZILMASIN (faqat "ko'rsatildi, 64 belgi" deb yozing). Test parolini `Test-parol-123` qiling. Tugagach shifrlash o'chirilgan holda qoldirilsin.

- **T13.1 Yoqish:** "Shifrlash…" tugmasi (Mounted holatda faol). Qisqa parol (<8) rad etilsin; mos kelmagan takror rad etilsin; to'g'ri parol bilan yoqilsin → tiklash kaliti ko'rinsin, holat "Shifrlash yoqilgan ✔".
- **T13.2 Yangi fayl shifrlanadi:** T: ga 20 MiB va 1 KiB fayl yuklang (SHA256 yozing). Jurnalda yuklash tugagani va T: dan qayta o'qiganda SHA256 mos kelishi. Telegram kanalida xabar fayl nomi/tarkibi ochiq ko'rinmasligi (agar Telegram oynasi ochiq bo'lsa; bo'lmasa yozing).
- **T13.3 Qayta ishga tushirish:** GUI "Chiqish" → qayta kirish → shifrlangan fayllar o'qiladi (SHA256), shifrlash holati saqlangan.
- **T13.4 Savat + versiyalar (shifrlangan):** faylni o'chirib Savatdan tiklang (o'qiladi); faylni 2 marta o'zgartiring, "Versiyalar" dan eskisini tiklang (o'qiladi). "Diskni tekshirish" muammosiz.
- **T13.5 Parol:** noto'g'ri joriy parol bilan almashtirish rad etilsin; to'g'ri bilan almashsin; "Tiklash kalitini ko'rsatish" yangi parol bilan ishlasin.
- **T13.6 Pauza (shifrlangan):** 300 MiB faylni (3 bo'lak, 128 MiB) yuklash paytida pauza → chiqish → qayta kirish → davom: endi shifrlangan fayl ham DAVOM ETISHI kerak (jurnal: `bo'lak 1/3 oldin yuklangan — davom etilmoqda`, `shu safar yuborildi` < 300 MiB). Oxirida T: dan o'qib SHA256 manba bilan mos bo'lishi SHART (bo'laklar bitta nonce bilan shifrlangan). Kanalda ortiqcha/dublikat bo'laklar bo'lmasligi kerak. Qo'shimcha: shifrlashni o'chirib-yoqmasdan oldin pauza qilingan yuklash bo'lsa, kalit o'zgargach u boshidan yuklanishi kerak (kuzatuv sifatida yozing).
- **T13.7 O'chirish:** "Shifrlashni o'chirish" → tasdiq → parol → hammasi ochiq holatda qayta yuklanadi, T: dagi fayllar o'qiladi (SHA256), Savat va Versiyalar bo'sh, holat "Shifrlash o'chiq".
- Hisobot: `reports/real-tests/<sana>-0.1.9-shifrlash.md`.
- **T13.8 Ikkinchi Windows foydalanuvchisi (T8) — FOYDALANUVCHI RUXSAT BERGAN.** Foydalanuvchi (ishxona kompyuterida, hozir uyda) aytdi: "Bu ishni qila olmayman chunki u ishxona kompyuterimda men esa hozir uydaman, parolni o'zi yozsin va tekshirib chiqib ketsin, oxirida yana shu profilga qaytishi kerak". Ya'ni `TgDiskT8` mahalliy hisobiga agentning o'zi parolni kiritib o'tishi, tekshirib, chiqishi va oxirida asl profilga qaytishi mumkin.
  1. Avval birinchi foydalanuvchida TgDisk ni GUI "Chiqish" bilan yoping (ikkalasi bir vaqtda ishlamasin) va ilova bir marta ochilib yopilgan bo'lishi shart (vault TGD2 ga ko'chgan).
  2. Afzal usul (sessiyani uzmaydi): joriy ish stolida `Start-Process -Credential` (yoki `runas`) bilan `C:\TgDiskTest\TgDisk.exe` ni `TgDiskT8` sifatida ishga tushiring; parolni o'zingiz kiriting (agar hisobni siz yaratgan bo'lsangiz va parol sizda saqlangan bo'lsa; aks holda 5-qadamga qarang). Parolni HISOBOTGA yozmang, jurnalga tushirmang.
  3. Bo'lmasa: Windows "Foydalanuvchini almashtirish" bilan o'ting; lekin shunda bu sessiya fonda qoladi va siz T8 ish stolini boshqara olmasligingiz mumkin — bunda aniq shuni yozing, urinib ko'rmang.
  4. **Kutilgan:** qayta login so'ramaydi (vault boshqa foydalanuvchida ham ochiladi) yoki aniq "boshqa kompyuter/foydalanuvchi" xabari chiqadi (qaysi biri bo'lganini yozing); `T:` ulanadi va fayllar ko'rinadi; ikkinchi nusxa ochilsa "allaqachon ishlamoqda" xabari; TgDisk-data/config buzilmagan.
  5. Parol noma'lum bo'lsa yoki kirish bo'lmasa — HISOB PAROLINI O'ZGARTIRMANG va yangi hisob yaratmang: "SINALMADI, parol noma'lum" deb yozing.
  6. Oxirida T8 jarayonlarini yoping, T8 dan chiqing va asl foydalanuvchi sessiyasiga/profiliga QAYTING, birinchi foydalanuvchida TgDisk ni qayta ishga tushirib `T:` ulanishini tekshiring.

## T14. Qolib ketgan testlar + oxirgi tuzatishlar (commit 2df1096, versiya 0.1.10)
Foydalanuvchi: "barcha testlarni ishga tushir qolib ketganlarini ham". Telegram Desktop endi ochiq bo'lishi mumkin (parolni o'zgartirmang/taxmin qilmang; qulf bo'lsa shu qadamni "SINALMADI, Desktop qulfli" deb yozing).
- **T14.1 (=T5) Rasm importi:** Telegram Desktop'dan «TgDisk» kanaliga bitta rasmni (ilovadan emas, foydalanuvchi sifatida) yuboring, so'ng bitta kichik faylni ham forward/yuboring. TgDisk'da "Hozir sinxronlash". Kutilgan: `T:\Telegram\` da rasm va fayl paydo bo'ladi, ochiladi, hajmi >0; jurnal `Kanaldan N ta fayl diskka qo'shildi`. Rasmni T: dan boshqa joyga nusxalab SHA256/ochilishini tekshiring. Oxirida bu xabarlarni kanaldan o'chiring (TgDisk bu fayllarni ham kanaldan olib tashlaganini jurnalda ko'ring).
- **T14.2 Buzilgan faylni topish ("Diskni tekshirish"):** 300 MiB (3 bo'lak) fayl yuklang. Telegram Desktop'da uning BITTA bo'lak xabarini o'chiring. "Diskni tekshirish": fayl yo'li va "bo'laklar yo'q" ko'rsatilishi kerak (hech narsa o'zgarmaydi). Keyin faylni T: dan o'chiring va savatdan "Butunlay o'chirish".
- **T14.3 Savat va versiyalar kanalda:** 5 MiB fayl yuklang → T: dan o'chiring → kanalda xabarlar QOLGANINI ko'ring (30 kun) → Savatdan tiklang (o'qiladi) → yana o'chirib "Butunlay o'chirish" → xabarlar kanaldan yo'qolishi. Versiyalar: txt faylni 5 marta o'zgartirib yuklang → kanalda joriy + 3 eski versiya xabari (eng eskilari o'chgan) bo'lishi kerak.
- **T14.4 Shifrlash tuzatishlari (3 ta):**
  a) Shifrlash yoqing (Test-parol-123), 150 MiB fayl yuklang, yuklash paytida navbatni TO'XTATING, "Shifrlashni o'chirish" → rad etilishi kutiladi (`hali shifrlangan holda…`). Shundan keyin «Yangi fayllarni shifrlash» belgisi YOQILGAN qolishi shart; navbatni davom ettirib YANGI kichik fayl yuklang: kanalda `enc:1` bo'lishi kerak (oldin `enc:0` bo'lib qolardi).
  b) Belgini UIA Toggle (yoki klaviatura bo'sh joy) bilan o'chirib-yoqing → dasturdan chiqib qayta kiring → belgi shu qiymatda qolganini tekshiring.
  c) Oxirida shifrlashni to'liq o'chirib qo'ying.
- **T14.5 Tezlik cheklovi ko'rinishi va tiklanishi:** (a) Yuklash cheklovi 512 KiB/s, soatlar joriy soatni QAMRAGAN (masalan hozir 14 bo'lsa 13–15): asosiy oynada «Tezlik cheklovi hozir yoqilgan…» qatori ko'rinishi va jurnalda `Tezlik cheklovi (yuklash): 512 KiB/s` bo'lishi kerak; soatlarni joriy soatni QAMRAMAYDIGAN qilsangiz qator yo'qoladi, jurnalda `yo'q`. (b) Chegara 1 KiB/s, 20 MiB fayl yuklashni boshlang, 10 soniyadan keyin chegarani 0 qiling: yuklash ~2–3 soniyada to'liq tezlikka qaytishi kerak (oldin daqiqalab qotib qolardi). Oxirida chegaralar 0, soatlar 0–0.
- **T14.6 Regressiya (qisqa):** T9 pauza/davom, T11.2 savat, T12.1 qidiruv.
- **T14.7 T8:** parol noma'lum bo'lsa — SINALMADI deb qoldiring (hisob yaratmang; foydalanuvchi qarori kutilmoqda).
- Hisobot: `reports/real-tests/<sana>-0.1.10-qolgan-testlar.md`. Kanal tarixini tozalash shart emas.

## T15. Qisqa qayta tekshiruv (commit 7c19158, versiya 0.1.11)
- **T15.1 Rasm importi (T14.1 takrori):** kanalda avvalgi 2 ta xabar (rasm, `kichik-fayl.txt`) turibdi — ularni ishlating (yangisini yuborish shart emas, Telegram Desktop qulfli bo'lsa). TgDisk'ni ishga tushiring, "Hozir sinxronlash". Kutilgan: jurnalda `Sinxronlash bosqichida xato [kanal fayllarini import qilish]` BO'LMASIN; `T:\Telegram\` qayta paydo bo'ladi (papka o'chirilgan edi), rasm ochiladi (hajmi >0, boshqa joyga nusxalab ko'ring), `kichik-fayl.txt` mazmuni to'g'ri; jurnalda `Kanaldan 2 ta fayl diskka qo'shildi`. Qaytadan: `T:\Telegram` va ichidagilarni T: dan o'chiring → yana "Hozir sinxronlash": o'chirilgan eski fayllar QAYTIB KELMASLIGI kerak va xato bo'lmasligi kerak.
- **T15.2 Cheklov qatori:** Sozlamalar → yuklash 512 KiB/s, soatlar joriy soatni qamragan → "Saqlash": ASOSIY OYNADA (qayta ishga tushirmasdan, ≤2 s ichida) «Tezlik cheklovi hozir yoqilgan…» qatori ko'rinsin; jurnalda `Tezlik cheklovi sozlandi: … hozir amalda: yuklash 512 KiB/s`. Soatlarni joriy soatni qamramaydigan qiling → qator ≤2 s ichida yo'qolsin; jurnalda `hozir amalda: yuklash yo'q`. Oxirida limitlar 0, soatlar 0–0.
- **T15.3 Navbat qotishi (kuzatuv):** 150 MiB fayl yuklashni boshlang, 2 ta kichik fayl ham navbatda; yuklanayotganini "Navbatdan olib tashlash" qiling, T: dan ham o'chiring. Kichik fayllar necha soniyada yuklana boshlashini o'lchang (kutilgan ≤ ~30 s). Qotib qolsa — jurnal parchasini (maxfiy ma'lumotsiz) hisobotga qo'ying.
- **T15.4 Regressiya (qisqa):** "Diskni tekshirish", T9 pauza/davom (150 MiB).
- Hisobot: `reports/real-tests/<sana>-0.1.11-qayta-tekshiruv.md` (versiya 0.1.11). T8 ni takrorlamang.

## T16. Faol yuklashni o'chirish/olib tashlash (commit 9ec11fb, versiya 0.1.12)
Foydalanuvchi: "testga uzat". T15.3 da faol 150 MiB faylni o'chirgach, kichik fayllar ~153 s kutgan edi.
- **T16.1:** 150 MiB fayl yuklashni boshlang (kamida 10 s yuklansin), navbatda 2 ta kichik fayl (k1.txt, k2.txt). Yuklanayotgan faylni T: dan O'CHIRING (Explorer). Kutilgan: jurnalda `Yuklash to'xtatildi: …` ≤ ~5 s ichida, k1/k2 ≤ ~30 s ichida `Yuklash tugadi`. Jurnalda `FileNotFoundException … staging` xatosi bo'lmasin. O'lchang: o'chirishdan k1 yuklanishigacha necha soniya. Kanalda 150 MiB faylning yarim bo'laklari qolmasligi kerak (Savat/purge ishlagach; kerak bo'lsa "Diskni tekshirish").
- **T16.2:** Xuddi shu, lekin o'chirish o'rniga navbat oynasida faol faylni tanlab "Navbatdan olib tashlash" bosing. Kutilgan: ro'yxatdan ≤ ~5 s ichida yo'qoladi, yuklash to'xtaydi, fayl T: da qoladi (mahalliy nusxa), k1/k2 ≤ ~30 s ichida yuklanadi. Agar tugma faol faylga ta'sir qilmasa — aniq nima ko'ringanini (ekran holati, jurnal) yozing.
- **T16.3 regressiya (qisqa):** T9 pauza/davom 150 MiB, "Diskni tekshirish".
- Hisobot: `reports/real-tests/<sana>-0.1.12-faol-yuklash.md`. T8 va kanal tozalash shart emas.

## T17. "Navbatdan olib tashlash" tugmasi (versiya 0.1.13)
T16.2 da tugma ta'sir qilmadi (dialog ko'rinmadi). Endi tanlov ID'lari alohida saqlanadi va dialog ochiq paytida ro'yxat yangilanmaydi.
- **T17.1:** 150 MiB yuklanayotgan + navbatda k3.txt, k4.txt. Yuklash navbati oynasida k3.txt qatorini tanlang → "Navbatdan olib tashlash". **Kutilgan:** tasdiqlash dialogi (OK/Bekor) chiqadi — dialog matnini va chiqqan-chiqmaganini yozing (ilovaning alohida oynasi sifatida, taskbar'ni ham tekshiring); OK → k3 ro'yxatdan yo'qoladi, k4 yuklanadi.
- **T17.2:** faol (yuklanayotgan) 150 MiB qatorini tanlab olib tashlang → dialog → OK → yuklash ≤5 s ichida to'xtashi (`Yuklash to'xtatildi`), fayl T: da qolishi, k4 ≤30 s da yuklanishi.
- Agar yana ta'sir qilmasa: tugma bosilgan paytdagi ekran holati, tanlangan qatorning ko'rinishi (highlight bormi) va jurnal.
- Hisobot: `reports/real-tests/<sana>-0.1.13-navbat-tugmasi.md`. Oxirida T:, savat bo'sh.

## T18. Bosqich 3b (0.1.14) + T8
Foydalanuvchi: "Bosqich 3b boshla va oxirida t8 ni ham test ga qo'sh". Yangi sozlamalar: Sozlamalar oynasida "Har kuni sinxronlash vaqti", "Telegramdan import qilingan fayllarni turi bo'yicha papkalarga ajratish", "Papka ochilganda ikonka/eskizlarni oldindan yuklash". Bularni o'zgartirgach dasturni qayta ishga tushiring.
- **T18.1 Kunlik jadval:** vaqtni joriy vaqtdan ~3 daqiqa keyinga qo'ying (masalan hozir 16:20 bo'lsa `16:23`), saqlang, dasturni qayta ishga tushiring. Jurnalda `Kunlik sinxronlash rejalashtirildi: <bugungi sana> 16:23` bo'lishi, 16:23 da `Kunlik sinxronlash boshlandi.` + `Indeks sinxronlash:` qatori chiqishi kerak. Noto'g'ri qiymat ("99:99", "abc") saqlangach maydon bo'sh qoladi (o'chiq). Oxirida bo'sh qoldiring.
- **T18.2 Toifalar bo'yicha import:** `T:\Telegram` ni (ichidagilar bilan) T: dan o'chiring. Telegram Desktop qulfli bo'lsa yangi fayl yubormang: kanalda avvalgi 2 xabar (rasm, kichik-fayl.txt) turibdi — ular o'chirilgan fayllar sifatida QAYTMAYDI (o'chirilganlar qayta tiklanmaydi). Shuning uchun: Telegram Desktop ochiq bo'lsa kanalga 3 ta yangi fayl yuboring: `a.zip`, `v.mp4` (kichik), `x.pdf`; "Hozir sinxronlash". Kutilgan: `T:\Telegram\Arxivlar\a.zip`, `T:\Telegram\Videolar\v.mp4`, `T:\Telegram\Hujjatlar\x.pdf`. Qulfli bo'lsa — "SINALMADI, Desktop qulfli". Sozlamada toifalash o'chirilgan bo'lsa fayllar `T:\Telegram\` ning o'zida turadi (ixtiyoriy tekshiruv).
- **T18.3 Ikonka oldindan yuklash:** `T:\Rasmlar` papka yarating, 12 ta turli kichik JPG/PNG (har biri 1–3 MiB, tasodifiy baytlar bo'lsa ham bo'ladi, ko'rinadigan rasm yaxshiroq) + 2 ta PDF yuklang, yuklanib tugashini kuting; dasturdan "Chiqish" va qayta kirish (kesh bo'sh bo'lishi uchun), `T:` ulangach papkani Explorer'da "Katta ikonkalar" ko'rinishida oching. Kutilgan: ikonkalar eskizlari 1–3 daqiqa o'rniga bir necha soniyada chiqadi; jurnalda xato yo'q. Taqqoslash uchun sozlamada prefetch'ni o'chirib, qayta ishga tushirib xuddi shuni takrorlang va ikki vaqtni yozing (o'lchov, muvaffaqiyat/muvaffaqiyatsizlik emas).
- **T18.4 Regressiya (qisqa):** T9 pauza/davom, savat (T11.2), qidiruv (T12.1), "Diskni tekshirish", shifrlash o'chiq.
- **T18.5 (OXIRIDA) T8 — FOYDALANUVCHI TALAB QILGAN.** Foydalanuvchi yana yozdi: "Bosqich 3b boshla va oxirida t8 ni ham test ga qo'sh". Avvalgi ruxsati ham amal qiladi: "parolni o'zi yozsin va tekshirib chiqib ketsin, oxirida yana shu profilga qaytishi kerak". Bajaring: T13.8 dagi 1–6 qadamlar (yuqoridagi T13.8 matniga qarang). Parol sizga ma'lum bo'lmasa yoki hisob yo'q bo'lsa: HISOB PAROLINI O'ZGARTIRMANG, yangi hisob YARATMANG — "SINALMADI" deb sababini yozing (men foydalanuvchidan so'rayman). Parolni hisobotga yozmang.
- Hisobot: `reports/real-tests/<sana>-0.1.14-bosqich-3b.md`. Oxirida shifrlash o'chiq, limitlar 0, jadval bo'sh, T: va savat bo'sh bo'lsin.

## T19. Qisqa test (commit 4c53bca, versiya 0.1.15)
Foydalanuvchi: "Ha, qisqa test topshir". T18.5 da T8 konsolida `SessionStream raised NotSupportedException: Memory stream is not expandable` chiqqan edi (sabab tuzatildi: vault'dan yuklangan sessiya endi o'sa oladi).
- **T19.1 (asosiy):** birinchi foydalanuvchida ilovani 2–3 marta qayta ishga tushiring (GUI "Chiqish" bilan), har safar jurnalda `NotSupportedException` / `not expandable` YO'Qligini tekshiring; `T:` ulanadi, fayllar ko'rinadi.
- **T19.2 T8 (qisqa takror):** T18.5 dagi usul bilan (foydalanuvchi parolni bergan) `TgDiskT8` sifatida ishga tushiring; konsol/jurnalda `NotSupportedException` chiqmasligi kerak; Telegramga ulanish va indeks sinxronlash o'tishi kerak. Imkon bo'lsa T8 ichida `T:` yoki UNC diskda fayllar ro'yxati ko'rinishini tekshiring (boshqa usul bilan, masalan T8 sifatida `cmd /c dir` ni `Start-Process -Credential` orqali fayliga yo'naltirib). Keyin T8 ni yoping (`taskkill` kerak bo'lsa ruxsat), asl profilga qayting va `T:` ulanishini tekshiring. Parolni yozmang.
- **T19.3:** 150 MiB faylni yuklashni boshlang, 10 s dan keyin T: dan o'chiring. Kutilgan: yuklash to'xtaydi; keyin "Diskni tekshirish" muammo 0 va kanalda yangi `*.part001` yetim bo'lagi QOLMASLIGI (Telegram Desktop qulfli bo'lsa buni tekshirmang).
- Hisobot: `reports/real-tests/<sana>-0.1.15-sessiya.md`. Oxirida T: va savat bo'sh, shifrlash o'chiq, limitlar 0.

## T20. T8 da fayllar ko'rinishi (versiya 0.1.15, yangi build shart emas)
Foydalanuvchi: "Avval T8 fayllar". T19.2 da disk bo'sh edi, shuning uchun T8 da fayllar ro'yxati tasdiqlanmadi.
1. Birinchi foydalanuvchida T: ga 3 ta fayl yuklang: `t8a.txt` (kichik, ma'lum matn), `t8b.bin` (5 MiB tasodifiy, SHA256 ni yozib oling), papka `T8papka\ichki.txt`. Barchasi yuklanib bo'lguncha kuting (navbat bo'sh; jurnalda `Yuklash tugadi`), so'ng "Hozir sinxronlash" (indeks kanalga chiqsin).
2. Birinchi foydalanuvchida TgDisk ni GUI "Chiqish" bilan yoping.
3. T18.5/T19.2 dagi usul bilan (foydalanuvchi parolni bergan; yozmang, o'zgartirmang) `TgDiskT8` sifatida TgDisk ni ishga tushiring. Indeks sinxronlansin (jurnal `Indeks sinxronlash`).
4. T8 sifatida fayllar ro'yxatini oling: `Start-Process -Credential` bilan `cmd /c dir /s \\tgdisk\t > <T8 ham, siz ham o'qiy oladigan papka>\t8-dir.txt` (masalan `C:\Users\Public\t8-dir.txt`). Kutilgan: `t8a.txt`, `t8b.bin`, `T8papka\ichki.txt` ro'yxatda. Mumkin bo'lsa T8 sifatida `t8a.txt` mazmunini va `t8b.bin` SHA256 ini ham o'qing (`Get-FileHash \\tgdisk\t\t8b.bin` T8 kontekstida) va asl bilan solishtiring. Natijani yozib, so'ng `C:\Users\Public\t8-*.txt` fayllarini o'chiring.
5. T8 ni yoping (kerak bo'lsa `taskkill /F`), asl profilga qayting, TgDisk ni qayta ishga tushirib `T:` ulanishini tekshiring. Yuklangan sinov fayllarini T: dan o'chirib Savatni "Butunlay o'chirish" bilan bo'shating.
- Hisobot: `reports/real-tests/<sana>-0.1.15-t8-fayllar.md`. Parolni hisobotga yozmang.

## T21. Papka ⇄ Telegram kanali ikki tomonlama (Bosqich 3b-4, versiya 0.1.16)
Foydalanuvchi: "4-bandga o't". Yangi sozlama (Sozlamalar oynasi, standart YOQILGAN): "Telegram kanallari ⇄ papkalar". Qoida: nomi `TgDisk · <Nom>` bo'lgan (prefiks = Boshqaruv kanali nomi, standart "TgDisk"), foydalanuvchi o'zi egasi bo'lgan broadcast kanal avtomatik `T:\<Nom>` papka bo'ladi; papka yoki kanal qayta nomlansa ikkinchisi ham nomlanadi; kanalga tashlangan fayllar shu papkada ko'rinadi. Kanal HECH QACHON yaratilmaydi yoki o'chirilmaydi. Sinxronlash tugmasi/davriy sinxronlash ishlaydi.
Telegram Desktop qulfli bo'lsa — T21.1–T21.3 "SINALMADI, Desktop qulfli" (parolni taxmin qilmang).
- **T21.1:** Telegram Desktop'da YANGI kanal yarating (broadcast, private): nomi `TgDisk · Telefon`. Unga 1 ta kichik fayl (`t21.txt`) yuboring. TgDisk'da "Hozir sinxronlash". Kutilgan: `T:\Telefon\` papkasi, ichida `t21.txt` (mazmuni to'g'ri); jurnalda `Telegram kanali papka bo'ldi: 'TgDisk · Telefon'` va `Papka kanallaridan 1 ta fayl diskka qo'shildi`. Qaytadan sinxronlash: yangi xabar/papka yo'q.
- **T21.2 (Telegram → papka nomi):** Desktop'da kanal nomini `TgDisk · Telefon2` ga o'zgartiring → sinxronlash → `T:\Telefon2\` bo'lishi (eski nom yo'q, ichidagi fayl saqlangan), jurnalda `Kanal nomi o'zgargan`.
- **T21.3 (papka nomi → Telegram):** `T:\Telefon2` ni Explorer'da `Telefon3` ga qayta nomlang. ≤ ~30 s ichida Desktop'da kanal nomi `TgDisk · Telefon3` bo'lishi kerak (jurnal `Telegram kanali qayta nomlandi`). Keyingi sinxronlashdan keyin papka nomi `Telefon3` qolishi (qaytib `Telefon2` bo'lmasligi).
- **T21.4 (xavfsizlik):** `T:\Telefon3` papkasini T: dan o'chiring → Savat → sinxronlash: papka QAYTA PAYDO BO'LMASLIGI kerak va Desktop'dagi kanal O'CHIRILMAGAN bo'lishi kerak. Prefiksi yo'q kanal ("Boshqa") papka bo'lmasligi (mavjud boshqa kanallaringiz shunday: ularga tegmang).
- **T21.5 Tozalash:** Desktop'da o'zingiz yaratgan `TgDisk · Telefon3` test kanalini O'CHIRING (faqat shuni; boshqa kanallarga tegmang), T: va Savatni bo'shating.
- **T21.6 Regressiya (qisqa):** T9 pauza/davom, "Diskni tekshirish", savat, toifali import (T18.2 ni takrorlamang, shunchaki `Telegram` papkasi buzilmaganini ko'ring).
- Hisobot: `reports/real-tests/<sana>-0.1.16-papka-kanal.md`. Versiyani 0.1.16 qilib yig'ing.

## T22. Papkani avtomatik zaxiralash (Bosqich 5-1, versiya 0.1.17)
Foydalanuvchi: "Zaxiralashni boshla". Asosiy oynada yangi "Zaxiralash" tugmasi: Windows papkasini tanlaysiz → `T:\Backup\<papka nomi>` ga bir tomonlama nusxalanadi (manba HECH QACHON o'zgarmaydi). O'zgarish topilsa (hajm yoki o'zgarish vaqti) faqat shu fayl qayta yuklanadi; `FileSystemWatcher` o'zgarishlarni ~20 s tinchigach yangilaydi, shuningdek har sinxronlashda tekshiriladi. "O'chirishni aks ettirish" (standart O'CHIQ): manbadan o'chgan fayl diskda SAVATga o'tadi (tiklanadi); manba o'qilmasa/bo'sh bo'lsa/topilmasa HECH NARSA o'chirilmaydi.
Sinov papkasi: `C:\TgDiskBackupSrc` (yangi, bo'sh) — foydalanuvchining haqiqiy papkalariga TEGMANG.
- **T22.1 Dastlabki nusxa:** `C:\TgDiskBackupSrc` ga: `a.txt` (matn), `foto.bin` (5 MiB tasodifiy; SHA256 yozing), `ichki\b.txt`, `ichki\chuqur\c.txt`, `~$vaqtincha.docx` (chiqarish shabloni — nusxalanmasligi kerak), bo'sh `bosh.dat`. Zaxiralash oynasida "Papka qo'shish…" → shu papka. Kutilgan: jurnalda `Zaxira '…': nusxalandi 5, … o'tkazildi 1`; `T:\Backup\TgDiskBackupSrc\` da daraxt va mazmunlar (SHA256 mos), `~$…` yo'q; oynada natija qatori. Yuklash navbati tugagach jurnal `Yuklash tugadi`.
- **T22.2 O'zgarishlar (watcher):** `a.txt` mazmunini o'zgartiring, `yangi.txt` qo'shing. Sinxronlash tugmasini BOSMASDAN ≤ ~1 daqiqa ichida `T:\Backup\…\a.txt` yangilanishi va `yangi.txt` paydo bo'lishi kerak (jurnal: `Zaxira … nusxalandi 2`). O'zgarmaganlar qayta yuklanmasligi (`o'zgarmagan` soni oshadi).
- **T22.3 Aks ettirishsiz o'chirish:** manbadan `yangi.txt` ni o'chiring → "Hozir zaxiralash": diskdagi nusxa QOLADI.
- **T22.4 Aks ettirish:** oynada vazifani tanlab "O'chirishni aks ettirish" ni yoqing; manbadan `ichki\chuqur\c.txt` ni o'chiring → "Hozir zaxiralash": diskda c.txt yo'qoladi, bo'sh `chuqur` papkasi ham, Savatda `c.txt` ko'rinadi, Savatdan Tiklash ishlaydi (fayl qaytadi). Qayta tiklangan fayl keyingi zaxiralashda yana o'chib ketishi MUMKIN (manbada yo'q) — bu kutilgan, yozib qo'ying.
- **T22.5 Xavfsizlik (eng muhim):** aks ettirish YOQIQ holatda manba papkani vaqtincha `C:\TgDiskBackupSrc_x` ga qayta nomlang → "Hozir zaxiralash": oynada "Manba papka topilmadi… Hech narsa o'chirilmadi", `T:\Backup\…` da hamma fayl joyida. Qaytarib nomlang. Keyin manba papkani BO'SHATING (fayllarni vaqtincha boshqa joyga ko'chiring) → "Hozir zaxiralash": diskdagi nusxalar YO'Q BO'LMASLIGI kerak (jurnal `manba to'liq o'qilmadi yoki bo'sh — o'chirish o'tkazib yuborildi`). Fayllarni qaytarib joyiga qo'ying.
- **T22.6 Band fayl:** manbadagi bitta faylni boshqa dasturda (masalan `[IO.File]::Open(..., 'ReadWrite', 'None')`) bloklab turing → "Hozir zaxiralash": o'sha fayl "o'tkazildi" (xato qatori), qolganlar nusxalanadi, diskdagi eski nusxasi o'chmaydi. Blokni oching → keyingi zaxiralashda nusxalanadi.
- **T22.7 Qayta ishga tushirish:** dasturdan chiqib qayta kiring: vazifa saqlangan (oynada), keyingi sinxronlashda `o'zgarmagan` (qayta yuklash yo'q).
- **T22.8 Tozalash:** oynada vazifani olib tashlang (diskdagi nusxalar qoladi — shuni tekshiring), keyin `T:\Backup` ni T: dan o'chiring, Savatni "Butunlay o'chirish" bilan bo'shating, `C:\TgDiskBackupSrc` ni o'chiring.
- **T22.9 Regressiya (qisqa):** T9 pauza/davom, "Diskni tekshirish", savat, papka⇄kanal (T21.1 dagi sozlama yoqiq; `Backup` papkasi kanal bo'lib qolmasligi).
- Hisobot: `reports/real-tests/<sana>-0.1.17-zaxiralash.md`. Versiyani 0.1.17 qilib yig'ing.

## T23. Ulashish havolasi (Bosqich 5-2, versiya 0.1.18)
Foydalanuvchi: "Ulashish havolasi". Fayl menejerida fayl tanlanib «Ulashish» → oyna: muddat (soat), yuklashlar soni (0 — cheksiz) → «Havola yaratish» (URL buferga nusxalanadi) → `http://127.0.0.1:<port>/s/<32 hex>`. Faqat shu fayl beriladi. Standart — faqat shu kompyuter. Sozlamalarda yangi belgi «Ulashish havolalari tarmoqdagi boshqa qurilmalarga ham ochiq» (qayta ishga tushirish kerak). Versiya 0.1.18 ni yig'ing.
Sinov faylari: avval T: ga `ulash-kichik.txt` (matn) va `ulash-katta.bin` (~50 MiB tasodifiy, SHA256 yozing) yuklang; yuklash tugagach sinang. HAQIQIY fayllarga tegmang. Brauzer yoki `curl.exe` ishlating (CMD: `curl.exe -s -o out.bin -w "%{http_code}" URL`).
- **T23.1 Asosiy:** kichik fayl uchun havola (24 soat, 0). `curl` → 200, mazmun mos; brauzerda ochilganda fayl «yuklab olish» sifatida nomi bilan saqlanadi (Content-Disposition, nomda bo'sh joy/kirill bo'lsa ham). Katta fayl: SHA256 mos; `curl -r 1000-1999` → 206 va aynan 1000 bayt.
- **T23.2 Cheklov — yuklashlar soni:** 2 ta yuklash bilan havola; 1- va 2-yuklash 200, 3-si 404. Oynada hisob `2/2`. (Diqqat: Range bo'lagi alohida yuklash hisoblanmaydi.)
- **T23.3 Cheklov — muddat:** 1 soatli havola yarating, `%APPDATA%`/ma'lumot papkasidagi `shares.json` da `ExpiresAt` ni vaqtincha o'tgan vaqtga o'zgartirish SHART EMAS; buning o'rniga ilovani yopib shu faylda qiymatni o'zgartirib qayta ishga tushiring (agent fayl joyini jurnal/`TgDisk-data\accounts\…\shares.json` dan topadi) → URL 404 va ro'yxatdan yo'qoladi. Agar murakkab bo'lsa — "o'tkazib yuborildi" deb yozing.
- **T23.4 Bekor qilish:** havola yarating, ishlashini tekshiring, «Bekor qilish» → shu URL darhol 404.
- **T23.5 Xavfsizlik:** (a) `http://127.0.0.1:<port>/` va `/s/` va noto'g'ri token (32 ta `0`) va `/s/../x` → hammasi 404; (b) POST → 404; (c) token noma'lum bo'lsa javob matni fayl/papka haqida hech narsa bermaydi; (d) T: dagi boshqa fayl nomini URL'ga qo'yib ko'ring (`/s/ulash-kichik.txt`) → 404.
- **T23.6 Shifrlangan va yuklanmagan:** shifrlashni yoqib yangi fayl yuklang → «Ulashish» → «Shifrlangan faylni ulashib bo'lmaydi» xabari, havola yaratilmaydi (shifrlashni keyin O'CHIRING, T13 tartibida). Yuklash navbatida turgan (hali Telegram'da yo'q) faylda: «hali yuklanmagan» xabari.
- **T23.7 O'chirilgan fayl:** havola bor faylni o'chiring → URL 404; Savatdan tiklang → URL yana ishlashi MUMKIN (shuni yozib qo'ying, xato emas).
- **T23.8 Qayta ishga tushirish:** chiqib qayta kiring → havola ro'yxatda saqlangan, lekin port o'zgargan bo'lishi mumkin (SharePort=0 da tasodifiy) — oynada YANGI URL ko'rinadi va ishlaydi; eski URL (eski port) ishlamaydi. Yozib qo'ying.
- **T23.9 Tarmoq rejimi (ixtiyoriy, ehtiyotkorlik bilan):** Sozlamalarda belgini yoqing, qayta ishga tushiring. Agar administrator huquqisiz `http://+:port/` ochilmasa — jurnalda "faqat shu kompyuterda ochildi" bo'ladi va oyna ogohlantiradi: shuni tekshiring, ADMINISTRATOR sifatida qayta urinMANG, brauzer/xavfsizlik devori sozlamalarini o'zgartirmang. Tekshiruv tugagach belgini O'CHIRING.
- **T23.10 Regressiya (qisqa):** T22 zaxiralash (kichik papka), pauza/davom, "Diskni tekshirish", savat.
- Hisobot: `reports/real-tests/<sana>-0.1.18-ulashish.md`. Oxirida havolalarni bekor qiling, test fayllarini o'chiring, Savatni bo'shating, belgilarni dastlabki holatga qaytaring.

## T25. Release + o'rnatuvchi + avto-yangilash (Bosqich 6, versiya 0.1.20)
Foydalanuvchi: "proyektni bir yoqlik qilaylik, keyin dasturni o'rnatuvchi fayl bilan o'rnatadigan qilish kerak, kerakli kutubxonalarni ham o'zi qo'shib o'rnatadigan". `v0.1.20` tegini foydalanuvchi qo'yadi; Release ishi: testlar → TgDisk.exe → zip → `TgDisk-Setup-0.1.20.exe` (Inno Setup, ichida WinFsp MSI) → GitHub Release (imzosiz).
- **T25.1 Release:** Actions "Release" muvaffaqiyatli; Releases'da `TgDisk-0.1.20-win-x64-UNSIGNED.zip`, `TgDisk-Setup-0.1.20.exe`, `SHA256SUMS.txt` (uchala fayl qatori). Yuklab SHA256 ni solishtiring. Ish yiqilsa — log/lokal takrorlash sababini yozib to'xtang (kodni o'zgartirmang).
- **T25.2 Toza o'rnatish (WinFsp YO'Q holat):** imkon bo'lsa sinov uchun WinFsp'ni vaqtincha olib tashlang (Ilovalar → WinFsp; faqat shuni, boshqa hech narsani) YOKI WinFsp yo'q mashina/Windows Sandbox ishlating; bo'lmasa shu bandni "o'tkazib yuborildi" deb yozing, T25.3 ni bajaring. O'rnatuvchini ishga tushiring: administrator so'ramasdan ochilishi, papka `%LOCALAPPDATA%\Programs\TgDisk`, oxirida WinFsp uchun UAC so'rovi (qabul qiling), "Launch TgDisk" → dastur ochiladi, T: diski ulanadi (kirish holati: Telegram login o'zi). SmartScreen ogohlantirishi bo'lsa — yozib qo'ying (imzosiz, kutilgan).
- **T25.3 WinFsp BOR holat:** o'rnatuvchi UAC so'ramasligi, WinFsp qayta o'rnatilmasligi. Ustidan qayta o'rnatish: `TgDisk-data` (sozlama, vault) saqlanadi.
- **T25.4 Menyu/yorliq:** Boshlash menyusida TgDisk; "desktop icon" belgisi bilan ish stoli yorlig'i.
- **T25.5 O'chirish:** Ilovalar → TgDisk → O'chirish: `TgDisk.exe` ketadi, `TgDisk-data` va WinFsp QOLADI (bu kutilgan). 
- **T25.6 Avto-yangilash (0.1.17 → 0.1.20):** 0.1.17 ni alohida papkaga (C:\TgDiskUpd; C:\TgDiskTest ga TEGMANG) qo'yib ishga tushiring → "Yangi versiya bor" → yuklash (hash tekshiruvi) → "Hozir o'rnatib qayta ishga tushiraymi?" → ilova 0.1.20 bo'lib qayta ochiladi, TgDisk-data saqlanadi, `.old` fayllar keyin o'chadi. Natijani yozing; tozalang.
- Hisobot: `reports/real-tests/<sana>-0.1.20-ornatuvchi.md`.
