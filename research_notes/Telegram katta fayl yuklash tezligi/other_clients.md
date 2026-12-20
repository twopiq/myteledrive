# Other Telegram clients/libraries: parallelism strategy and measured speeds

Scope note: 15-call budget. Strong evidence for TDesktop (source), gotd/td (source), telegram-upload (own benchmarks) and FastTelethon (gist source). Weak or no evidence for TDLib thread counts, Pyrogram/Kurigram, MadelineProto and .NET libs (see Gaps).

## What concurrency do TDLib and TDesktop use (threads per file, parallel part requests, connections)?

### Takeaway
TDesktop is documented in source: uploads are capped at 1 MiB in flight per connection and fan out to up to 8 upload "sessions" (connections) per file; downloads use 128 KiB parts with 1 to 8 sessions per DC, auto-scaled by observed speed. TDLib's per-file concurrency is a byte budget (ResourceManager) rather than a fixed thread count, and I could not confirm the actual limit values.

### Cited Findings
- TDesktop upload: `kMaxUploadPerSession = 1024 * 1024` ("max 1mb uploaded at the same time in each session") and `kMaxSessionsCount = 8`. So theoretical max is ~8 MiB in flight per file across 8 connections. — [file_upload.cpp](https://raw.githubusercontent.com/telegramdesktop/tdesktop/dev/Telegram/SourceFiles/storage/file_upload.cpp)
- TDesktop upload part size depends on file size: 32 KiB (<1 MB), 64 KiB (<=32 MB), 128 KiB (<=375 MB), 256 KiB (<=750 MB), 512 KiB (<=1500 MB); max 4000 parts by default; files >30 MB (`kUseBigFilesFrom`) use big-file upload. — [file_upload.cpp](https://raw.githubusercontent.com/telegramdesktop/tdesktop/dev/Telegram/SourceFiles/storage/file_upload.cpp)
- TDesktop adaptively adds connections: a new DC index (upload connection) is added only when all current ones have "fast" requests (<1 s threshold, `kFastRequestThreshold`); slow requests (>8 s, `kSlowRequestThreshold`) remove one; one extra session is killed after 15 s without uploading (`kKillSessionTimeout`), with 8 s wait between kills. — [file_upload.cpp](https://raw.githubusercontent.com/telegramdesktop/tdesktop/dev/Telegram/SourceFiles/storage/file_upload.cpp)
- TDesktop download: `kDownloadPartSize = 128 * 1024`; per-DC sessions start at 1 (`kStartSessionsCount`) and go up to 8 (`kMaxSessionsCount`); max in-flight per session starts at 4 parts (512 KiB) and grows to 16 parts (2 MiB) (`kMaxWaitedInSession = 16 * kDownloadPartSize`); sessions removed after repeated timeouts (`kRemoveSessionAfterTimeouts = 4`), re-added after 3 successes. — [download_manager_mtproto.cpp](https://raw.githubusercontent.com/telegramdesktop/tdesktop/dev/Telegram/SourceFiles/storage/download_manager_mtproto.cpp), [file_download.h](https://raw.githubusercontent.com/telegramdesktop/tdesktop/dev/Telegram/SourceFiles/storage/file_download.h)
- TDLib: PartsManager constants `MAX_PART_SIZE = 512 << 10` (512 KiB), `MAX_PART_COUNT = 4000`, `MAX_PART_COUNT_PREMIUM = 8000` (so max file ~2 GB regular, ~4 GB premium); `FileManager` `MAX_FILE_SIZE = 4000 MB`. Upload part size starts at 32 KiB and doubles until the part count fits (for unknown size) or 64 KiB start for known size; download resumption supports up to 1 MiB power-of-two parts. — [PartsManager.h](https://raw.githubusercontent.com/tdlib/td/master/td/telegram/files/PartsManager.h), [PartsManager.cpp](https://raw.githubusercontent.com/tdlib/td/master/td/telegram/files/PartsManager.cpp), [FileManager.cpp](https://raw.githubusercontent.com/tdlib/td/master/td/telegram/files/FileManager.cpp)
- TDLib's concurrency is governed by a `ResourceManager` that hands out a byte "unit" budget (`max_resource_limit`) divided in whole multiples of the part size across active uploaders/downloaders, i.e. parallelism = budget / part_size, not a fixed thread count. — [ResourceManager.cpp](https://raw.githubusercontent.com/tdlib/td/master/td/telegram/files/ResourceManager.cpp), [ResourceManager.h](https://raw.githubusercontent.com/tdlib/td/master/td/telegram/files/ResourceManager.h)
- Kotatogram (TDesktop fork) user with gigabit link and "Big" parallel upload setting got only ~100 Mbps (about 5 MB/s per the poster, note the post is inconsistent: 100 Mbps would be ~12 MB/s) in 2021; a maintainer guessed Telegram servers are the limit. — [kotatogram discussion #191](https://github.com/kotatogram/kotatogram-desktop/discussions/191)

### Inferences
- A conservative, protocol-friendly design is: <=1 MiB in flight per connection, scale connections up to 8 only while requests stay fast, scale down on slow requests. This is the pattern official clients use and gotd copies.
- TDLib-based clients are therefore bounded by one global byte budget per resource type; exact value unknown.

### Gaps
- Actual numeric value of TDLib upload/download `max_resource_limit` (set in FileManager/FileLoaderManager, grep did not surface it) and the number of connections TDLib opens per file were not found.
- TDesktop download max sessions of 8 comes from `kMaxSessionsCount` in download_manager_mtproto.cpp; upload equivalent from file_upload.cpp. Neither was runtime-verified.

## FastTelethon: how it works, speedups, caveats/bans

### Takeaway
FastTelethon (painor gist, based on mautrix-telegram's parallel_file_transfer.py) opens N extra MTProtoSender connections to the file's DC (exporting/importing authorization when cross-DC) and gives each a strided slice of parts; connection count is computed from file size up to 20. Reported gains are large (users cite 40-45 min vs ~5 min per GB in a comparison, and ~600 Mbps), but evidence is anecdotal; the author warns about FloodWaits.

### Cited Findings
- Mechanism: separate `MTProtoSender` per worker, cross-DC senders do `ExportAuthorizationRequest` + `ImportAuthorizationRequest` ("the first cross-DC sender will export+import the authorization, so we always create it before creating any other senders"); each sender handles every `stride`-th part; `SaveFilePartRequest`/`SaveBigFilePartRequest` for upload, `GetFileRequest` for download. — [FastTelethon gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6)
- Connection count: `_get_connection_count(file_size, max_count=20, full_size=100 MiB)` = `ceil(file_size/100MiB * 20)`, capped at 20; part size from Telethon's `utils.get_appropriated_part_size`; large file threshold 10 MiB. — [FastTelethon gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6)
- Author notes: "increase the number of workers to increase the speed", "if you put the number of workers too high you'll get floodwaits"; earlier note struck through: "using more than 20 workers will cause all of them to stop working (needs more testing with real accounts)"; "use a different session for downloading because telegram might close the server"; suggests pyaesni instead of cryptg for AES speed. — [FastTelethon gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6)
- Comparison report (GramJS issue, April 2023): GramJS with 10 workers took 40-45 min for 1 GB, whereas Telethon (FastTelethon-style, 10 workers) "max 5 minutes", i.e. about 3.4 MB/s or better for Telethon (1 GB/5 min) vs about 0.4 MB/s for GramJS (1 GB/40-45 min), my arithmetic. Shows implementation quality (pipelining, not just worker count) matters. — [gram-js/gramjs #517](https://github.com/gram-js/gramjs/issues/517)
- A downloader SDK on Telethon ("TeleGet") says single-connection Telethon on a free account tops out ~0.3-0.5 MB/s and shows one result of 7.55 MB/s for a 2.16 GB file, free account, same DC, with multi-connection parallel download. Vendor README, self-reported. — [teleget9527 on PyPI](https://pypi.org/project/teleget9527/)
- Kotatogram thread cites a user reaching "around 600Mbps" upload with the FastTelethon gist (screenshot, via iw4p/telegram-cloud issue #25; I could not open the original issue). — [kotatogram discussion #191](https://github.com/kotatogram/kotatogram-desktop/discussions/191)
- A Telethon maintainer-side thread says Telegram allows a separate connection exclusive to downloads which Telethon does not exploit (search snippet only). — [Telethon #1475](https://github.com/LonamiWebs/Telethon/issues/1475)

### Inferences
- The "5-10x" figure is plausible given telegram-upload's own data (4.6 to 48 MiB/s for 1 to 10 parallel parts on a 2 GiB file) but a precise FastTelethon-vs-vanilla multiplier from a controlled benchmark was not found.
- 600 Mbps (~75 MB/s) is an outlier single screenshot, not a reproducible benchmark.

### Gaps
- No controlled FastTelethon benchmark with methodology; no first-hand ban report tied to FastTelethon found (only FloodWait warnings).
- Couldn't read Telethon issue #1170 (parallel upload/download thread) or #1475 comments (gh access to that repo not enabled).

## Telethon/Pyrogram worker params, reported MB/s; gotd/td WithThreads; telegram-upload

### Takeaway
telegram-upload (Telethon-based) published the cleanest benchmark: throughput scales almost linearly with parallel parts up to 10 (2 GiB: 4.6 MiB/s at 1 to 48.4 MiB/s at 10). gotd/td defaults to 1 MiB in flight per connection and explicitly says more per connection risks transport error -429, advising multiple connections instead. Pyrogram/Kurigram details were not found.

### Cited Findings
- telegram-upload default `PARALLEL_UPLOAD_BLOCKS=4` (since v0.7.0); on 429 errors it reduces the number, minimum 1; retries up to 5 times with growing waits. Docs say values above 4 "can increase the number of 429 errors". — [troubleshooting](https://docs.nekmo.org/telegram-upload/troubleshooting.html)
- telegram-upload benchmark (author's PC, 600 Mibps contracted line, i7-3770K; chunk 128 KiB <100 MiB, 256 KiB <750 MiB, 512 KiB larger): 2 GiB file: 1 chunk 4.6 MiB/s, 2 chunks 9.1, 4 chunks 17.7, 6 chunks 27.5, 8 chunks 38.0, 10 chunks 48.4 MiB/s. 200 MiB: 1.5 / 2.8 / 5.7 / 8.8 / 10.9 / 13.4 MiB/s. 20 MiB: 2.1 / 4.0 / 8.1 / 11.6 / 14.6 / 16.9 MiB/s. 512 KiB: ~1.6 to 3.5 MiB/s. Tested only 1-10 parallel; notes more parallel raises CPU usage and 429s. — [upload benchmarks](https://docs.nekmo.org/telegram-upload/upload_benchmark.html)
- gotd/td uploader: `WithThreads(n)` = "how many parts of an upload are sent at a time"; default = `inFlightBudget / partSize` with `inFlightBudget = 1 MiB` (matches TDesktop `kMaxUploadPerSession`); "More on one connection risks transport error -429 (transport flood), which closes it: to send more at a time, send through several connections". Auto part size: 512 KiB (max) for files >10 MB or unknown size (matches Android), 128 KiB for small; part limit 4000. — [uploader.go](https://raw.githubusercontent.com/gotd/td/main/telegram/uploader/uploader.go), [part.go](https://raw.githubusercontent.com/gotd/td/main/telegram/uploader/part.go)
- gotd/td downloader: `Builder.WithThreads(n)` sets download goroutine count, default 1; supports `Parallel` into an `io.WriterAt`, offset resume, optional CDN. — [downloader/builder.go](https://raw.githubusercontent.com/gotd/td/main/telegram/downloader/builder.go)
- Teldrive (Go, bot-token pool) users report ~5 MB/s download with 4 bots even on 1 Gbps; another reports ~45-50 MB/s over a fast path with 1 bot; speed varies by bot and DC location; new bots are blocked from transferring files for a period (user claims ~20 min to 24 h). User reports, not authoritative. — [tgdrive/teldrive discussion #183](https://github.com/orgs/tgdrive/discussions/183)
- Old Reddit comment (2017, outside date preference): ~1 MB/s upload on a symmetric 150 Mbps line, "Telegram servers just throttle you". — [r/Telegram](https://www.reddit.com/r/Telegram/comments/6urbj5/upload_speed_very_slow/)

### Inferences
- Per-connection ceiling in telegram-upload's benchmark is roughly 1.5-4.6 MiB/s for a single in-flight stream and grows ~linearly; consistent with latency-bound throughput (bytes in flight / RTT) rather than a hard per-account cap. In that benchmark, the connection was probably one or few Telethon connections with N concurrent requests, so the 1 MiB / -429 limit in gotd's comment suggests going beyond ~8 requests of 128 KiB per connection needs extra connections.
- Aggregate speeds reported in the wild: ~5 MB/s (typical official client, Kotatogram), 7.5 MB/s (TeleGet single run), up to ~48 MiB/s (telegram-upload, 10 parallel), claims of ~75 MB/s (FastTelethon screenshot). Treat as order-of-magnitude.

### Gaps
- Pyrogram/Kurigram: search surfaced no authoritative numbers (the only result set was a FastTelethon gist and a Reddit thread); I did not find a documented "workers" param for upload, nor tgcrypto speed data. Pyrogram is known (from general knowledge, unverified here) to upload sequentially with limited concurrency; do not rely on this.
- MadelineProto: docs claim "async for huge speed and parallelism" for file transfers (search snippet of [docs FAQ](https://docs.madelineproto.xyz/docs/FAQ.html)), but no concrete connection counts or MB/s found.
- .NET libs (WTelegramClient, TDLib wrappers): nothing relevant found.
- Telethon's own `upload_file` has no worker param in the sources I read; I did not verify its internals.

## Account bans/throttling when using parallel connections

### Takeaway
Evidence points to FloodWait/429 and connection closure as the practical penalty for too much parallelism, not documented account bans. Aggressive patterns (many new bots, many workers) draw FloodWaits of 30 s to 24 h per one vendor README; no primary source confirming bans from parallel file connections was found.

### Cited Findings
- FastTelethon author: too many workers gives floodwaits; >20 workers made all of them stop working. — [gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6)
- gotd/td: more than ~1 MiB in flight on one connection (4 MiB or more) may make Telegram close the connection with transport error -429; official Desktop and Android spread load across several upload connections. — [part.go](https://raw.githubusercontent.com/gotd/td/main/telegram/uploader/part.go)
- telegram-upload: 429 errors are "normal"; mitigated by reducing parallelism and reconnect backoff. — [troubleshooting](https://docs.nekmo.org/telegram-upload/troubleshooting.html)
- TeleGet README (vendor): FloodWaitError "anywhere from 30 seconds to 24 hours" if requests are sent too fast; "silent throttling" by server on a free account. — [PyPI](https://pypi.org/project/teleget9527/)
- A dev.to blog describing a downloader mentions FloodWaitError under heavy traffic and mitigation via multi-account pooling and exponential backoff (low-quality promotional post, no measurements). — [dev.to](https://dev.to/yqqwe/deconstructing-telegram-media-extraction-building-a-high-performance-downloader-with-mtproto-and-4m2c)
- Telethon FAQ (v1.7.7, old) warns Telegram may ban VoIP numbers; no mention of parallel transfers in the snippet. — [FAQ](https://arabic-telethon.readthedocs.io/en/latest/quick-references/faq.html)

### Inferences
- Staying within official-client patterns (<=8 connections per file, <=1 MiB in flight each, back off on 429/flood) is the lowest-risk design.

### Gaps
- No documented case of an account ban caused specifically by parallel upload/download connections. Premium vs non-premium throttling differences (Premium gets faster downloads) were not sourced here.
