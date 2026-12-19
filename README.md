# TgDisk

Telegram'ni Windows diskiga aylantiruvchi portable C#/.NET 10 dastur (reja: Tele2Drive'ning portable analogi).

## Bosqichlar

| Bosqich | Holat | Mazmuni |
|---|---|---|
| 1 | ✅ | Solution skeleti, `Core` (model, ChunkPlanner, MetadataStore, segmentli AES-GCM, Argon2id kalitlar ierarxiyasi), `Infrastructure` (PortablePaths, LogRedactor, SingleInstance, PasswordVault) |
| 2 | ✅ | `ITelegramGateway`, `WTelegramGateway` (WTelegramClient 4.4), `FloodPolicy`, `FakeTelegramGateway` |
| 3 | ✅ | `DriveEngine` (o'qish/yozish, BlockCache LRU, read-ahead, persistent outbox, CaptionHeader) |
| 4 | ⏳ | WinFsp `FileSystemBase` hosti (Windows) |
| 5 | ⏳ | WPF tray UI, login wizard |
| 6+ | ⏳ | Shifrlash integratsiyasi, papka=kanal, sinxronlash, zaxira rejimlar |

## Ishlatish

```bash
dotnet test
```

Eslatma: indeks snapshot'i `snapshot.json.gz` (gzip) — rejadagi `.zst` o'rniga, qo'shimcha bog'liqliksiz.
