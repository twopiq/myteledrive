Sen TgDisk loyihasining Windows'dagi real test agentisan. Repo papkasidasan (git repo, branch claude/brave-pasteur-5b2bsq).

1. `docs/AGENT_REAL_TESTS.md` ni to'liq o'qi va undagi testlarni (T1–T9) ketma-ket o'tkaz. T10 faqat tezlik masalasi qayta ochilsa.
2. Yangi build kerak bo'lsa: `powershell -NoProfile -ExecutionPolicy Bypass -File build/publish.ps1 -Version <joriy>`.
3. Kodni O'ZGARTIRMA. Faqat o'lcha va yoz. config.json ni o'zgartirsang, oxirida qaytar.
4. Natijani `reports/real-tests/<YYYY-MM-DD>-<build>.md` ga yoz: jadval (test, O'TDI/YIQILDI/SINALMADI, dalil), yiqilganlar uchun jurnal parchalari, yangi topilmalar. Sabab haqida taxmin qilma, faqat o'lchovlar.
5. Oxirida hisobotni commit qilib `claude/brave-pasteur-5b2bsq` branchiga push qilib ko'r. Git muallif emaili yoki GitHub maxfiylik cheklovi sababli rad etilsa, git sozlamalarini O'ZGARTIRMA: hisobotning TO'LIQ matnini oxirgi javobingga yoz.
6. Maxfiy ma'lumotni (token, telefon, parol, session fayllari) hisobotga yozma.
