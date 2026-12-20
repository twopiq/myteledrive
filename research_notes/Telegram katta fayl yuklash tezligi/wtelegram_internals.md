# WTelegramClient (.NET) upload/download internals and making large transfers faster

Method note: code facts come from the master branch of src/Client.cs, src/Client.Helpers.cs, src/Encryption.cs (layer 233 dev line; NuGet latest seen: 4.4.13). Exact commit/tag not pinned. core.telegram.org was NOT reachable from my sandbox (proxy 403), so Telegram-doc claims rely on search snippets only.

## 1. Is UploadFileAsync sequential or parallel? Part size, thresholds, progress

### Takeaway
UploadFileAsync is parallel but throttled: each part is a separate Upload_SaveBigFilePart/SaveFilePart task, gated by a semaphore `_parallelTransfers` whose default in master is only 2 (public `ParallelTransfers` property). Part size is 512 KB (`FilePartSize`), big-file threshold is 10 MiB (or non-seekable stream).

### Cited Findings
- `FilePartSize` default = 512*1024, public settable; doc: "Reduce this if you don't have much memory" — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- `ParallelTransfers` public property "Number of parallel transfers operations (uploads/downloads) allowed at the same time. Don't use this property while transfers are ongoing!"; backing `SemaphoreSlim _parallelTransfers = new(2); // max parallel part uploads/downloads`. HttpMode() forces it to 1 — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- Contradiction on default: maintainer said in Nov 2023 "there is indeed a semaphore preventing to download more than 10 pieces of data" ([issue #207](https://github.com/wiz0u/WTelegramClient/issues/207)); master source now shows 2. So default changed at some point between (I did not pin the commit; release notes/tags not retrievable). Verify on the NuGet version actually used (decompile or read `ParallelTransfers` getter at runtime).
- UploadFileAsync(Stream, filename, progress): first `var client = await GetClientForDC(-_dcSession.DcID, true)` (media-only connection to the home DC, separate TCP connection from the main one); `SMALL_FILE_MAX_SIZE = 10 << 20`; `isBig = !hasLength || length > SMALL_FILE_MAX_SIZE`; `file_total_parts = (length-1)/FilePartSize + 1`; loop: allocate byte[] part, read from stream (FullReadAsync, sequential disk read), `await _parallelTransfers.WaitAsync()`, then start `SavePart` task (calls `client.Upload_SaveBigFilePart(file_id, part, total_parts, bytes)`), stored in Dictionary under lock; finally `Release()`; end `Task.WhenAll`. Returns InputFileBig or InputFile — [Client.Helpers.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.Helpers.cs)
- Progress: `progress?.Invoke(transmitted, length)` after each part completes (in completion order; `transmitted` is a byte counter updated under `lock(tasks)`); length=-1 for unknown-length streams. Abort an upload by throwing from the callback (`(t,s) => ct.ThrowIfCancellationRequested()`) — [EXAMPLES.md](https://github.com/wiz0u/WTelegramClient/blob/master/EXAMPLES.md); code in Client.Helpers.cs above.
- Any part failure sets `abort = true` and rethrows; no per-part retry in helper besides FLOOD_WAIT auto-retry for waits under `FloodRetryThreshold` (default 60 s) — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- No part-count limit check in the helper (4000/8000 numbers are not in the code; I grepped Client*.cs). Telegram docs reference config keys `upload_max_fileparts_default` / `upload_max_fileparts_premium`; I could not retrieve their numeric values from Telegram. A third-party tool states 4000 parts of 512 KiB = 2000 MB max — [backupgram docs](https://backupgram.readthedocs.io/en/latest/LARGE_FILES/) (secondary source). Telegram docs (via snippet): part_size % 1024 == 0, 524288 % part_size == 0, all parts equal size except last; max file size reachable only with 512 KB parts — [core.telegram.org/api/files](https://core.telegram.org/api/files) (snippet, not read in full).
- Telegram docs (snippet) say parallel uploads can use "multiple parallel call queues linked to separate TCP connections"; non-Premium accounts may get FLOOD_PREMIUM_WAIT on upload, upload speed boosted for Premium by `upload_premium_speedup_upload` — [core.telegram.org/api/files](https://core.telegram.org/api/files); Telegram Desktop maintainer says server-side throttling for non-Premium after some monthly volume — [tdesktop#27938](https://www.github.com/telegramdesktop/tdesktop/issues/27938) (snippet only).

### Inferences
- With 512 KB parts and only 2 in flight, throughput ≈ 1 MB per round-trip time (RTT). At 100 ms RTT that is ~10 MB/s max; at 200 ms ~5 MB/s. Raising `ParallelTransfers` (e.g., 8-16) removes this latency-bound ceiling on one connection.
- The part count for >2 GB files must be managed by the caller: helper does not enforce; Telegram will reject with FILE_PARTS_INVALID beyond the config limit (limit values unverified).

### Gaps
- Exact commit when the default changed 10 -> 2 (or whether 2 is intended); numeric part limits from Telegram config not verified from primary source (core.telegram.org blocked).

## 2. Can we call Upload_SaveBigFilePart ourselves in parallel? Is one connection pipelined? Any lock in the send path?

### Takeaway
Yes. A single MTProto TCP connection is pipelined: requests are written under a short send semaphore, replies are matched by msg_id via TaskCompletionSource, so many Upload_SaveBigFilePart calls can be in flight at once on one Client. The library itself does exactly this (the helper is just a semaphore-bounded loop).

### Cited Findings
- `SendAsync` takes `_sendSemaphore` only around building/encrypting/writing one frame (`await _networkStream.WriteAsync(...)`) then releases; it does not wait for the reply — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- Pending RPCs stored in `_pendingRpcs[msgId]`, each with `TaskCompletionSource<object>(RunContinuationsAsynchronously)`; a single Reactor loop reads frames and completes them — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- Encryption in the send path is done inside the send-semaphore critical section (SHA256 of whole message + AES-IGE of the 512 KB payload, `EncryptDecryptMessage`), i.e. serialized per connection — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- Client-level calls available publicly: `client.Upload_SaveBigFilePart(long file_id, int file_part, int file_total_parts, byte[] bytes)`, `Upload_GetFile(...)`; you can generate your own file_id (`Helpers.RandomLong()`) and return `new InputFileBig{id, parts, name}` — [Client.Helpers.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.Helpers.cs)

### Inferences
- Custom approach: open stream, pre-pick part size 512 KB, run N workers (Channel/SemaphoreSlim of 8-32) each calling `Upload_SaveBigFilePart` on the media client(s); they can finish out of order (Telegram accepts parts in any order for same file_id). You can bypass `_parallelTransfers` entirely by doing this yourself, or simply set `client.ParallelTransfers = N` before transfers.
- Single-connection cap: per-connection send path serialized (encrypt + write one frame at a time) and one reactor decrypts replies; for big downloads the decrypt of 512 KB replies is on the reactor loop thread (single core per connection). Multiple connections spread this over cores.

### Gaps
- I did not benchmark where a single connection saturates (CPU vs server-side per-connection limits).

## 3. Extra connections to same DC: GetClientForDC / export authorization

### Takeaway
`GetClientForDC(dcId, connect)` returns ONE cached secondary Client per DC session (keyed by dcId; negative id = media-only DC). To get several parallel connections to the same DC you need separate WTelegram.Client instances (or your own session/connection pool); the library does not provide N connections per DC out of the box.

### Cited Findings
- `GetClientForDC(int dcId, bool connect=true)`: if current DC equals dcId returns `this`; else `GetOrCreateDCSession(dcId, flags)` (dcId<0 -> media_only flag), reuses `altSession.Client` if connected, else `new Client(this, altSession)`; if user logged in and DC differs it calls `Auth_ExportAuthorization(dc)` on main, then `altSession.Client.Auth_ImportAuthorization(id, bytes)` — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)
- Export/import is guarded by the client-wide `_semaphore`, so concurrent GetClientForDC calls are serialized — same file.
- Upload: `GetClientForDC(-_dcSession.DcID)` i.e. media connection to your own home DC (no export needed for same DC id, session is reused/derived). Download: `dc_id == 0 ? this : GetClientForDC(-dc_id)`; on 303 `FILE_MIGRATE_X` switch to `GetClientForDC(-ex.X)` and retry — [Client.Helpers.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.Helpers.cs)
- Since mid-2024 all downloads go to media DC connections: "Now all downloads should happen on media DC", faster as TCP connection not shared with updates (closed 2024-07-20, commit 9712233) — [issue #261](https://github.com/wiz0u/WTelegramClient/issues/261)
- Client constructor accepts `TcpFactory` delegate (create your own TcpClient, e.g. to set NoDelay/buffer sizes/proxy); default is plain `new TcpClient().ConnectAsync` with no socket tuning — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)

### Inferences
- To get K connections to the same DC: create K extra `new Client(config)` instances each with its own session file/store (own auth key per connection, login via ExportAuthorization/ImportAuthorization like the helper does, or a bot token) and distribute parts round-robin. Cost: extra DH handshakes + Auth export/import; each session seen as a separate device/session — watch AUTH_KEY_DUPLICATED if sharing one session file between connections (do NOT share the same auth key across concurrent connections).
- Unverified: whether Telegram limits concurrent connections per account; Telethon community notes floodwaits if too many workers (gist) — [FastTelethon gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6) (snippet only, by third-party).

### Gaps
- No official WTelegramClient sample of multi-connection parallel upload found in repo/issues (search for "parallel" and "speed" returned only #207, #261, #67, #275).

## 4. Download internals: Upload_GetFile, chunk size, parallelism

### Takeaway
DownloadFileAsync issues `Upload_GetFile(location, offset, FilePartSize)` calls (512 KB each) in parallel limited by the same `_parallelTransfers`; with a seekable output stream it writes out-of-order parts by seeking; non-seekable streams are effectively sequential.

### Cited Findings
- Loop: `await _parallelTransfers.WaitAsync(); task = LoadPart(offset); ... if (!canSeek) await task;` offsets stepped by `FilePartSize`; writes guarded by `SemaphoreSlim writeSem(1)`; seeks to `streamStartPos + offset` if out of order; last chunk size validated against `fileSize` — [Client.Helpers.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.Helpers.cs)
- Stop conditions: short chunk (`bytes.Length != FilePartSize`) sets abort; `OFFSET_INVALID` ends; progress callback `(transmitted, fileSize)` after each write — same file.
- No CDN redirect support: a non-`Upload_File` response (e.g., Upload_FileCdnRedirect) throws `WTException("Upload_GetFile returned unsupported ...")` — same file.
- Telegram doc constraints (from search snippets/my knowledge, unverified here): limit must be divisible by 4 KB (4096) and at most 1 MB (1048576); offset divisible by 4 KB and the requested chunk must not cross a 1 MB boundary from the offset; docs example suggests 1 MB limit with 1 MB-aligned offsets is allowed. Helper uses 512 KB, which satisfies the alignment rules as long as FilePartSize stays a power-of-two divisor of 1 MB. — [core.telegram.org/api/files](https://core.telegram.org/api/files) (not fetched; treat as UNVERIFIED)
- Setting `FilePartSize` to 1 MB for downloads would also change upload part size (same property) and 1 MB violates upload's 512 KB max — so use a custom GetFile loop for 1 MB downloads, keep helper for uploads.

### Inferences
- A custom download loop: `GetClientForDC(-dcId)`, N workers each pulling 1 MB-aligned offsets with `Upload_GetFile(loc, offset, 1<<20)`, write with `RandomAccess.WriteAsync(SafeFileHandle, ...)` (no seek lock) — halves request count vs 512 KB.

### Gaps
- Telegram's exact precise limit rules for GetFile not read from the primary page.

## 5. CPU/crypto overhead and tuning

### Takeaway
Per-part CPU is modest but not free: each message is SHA256'd and AES-IGE encrypted by managed code on the sending thread (inside the send semaphore); AES-IGE here is implemented with a 16-byte-at-a-time ECB `TransformBlock` loop, not vectorized. Release build and log level matter.

### Cited Findings
- `AES_IGE_EncryptDecrypt` loops over 16-byte blocks calling `aesCrypto.TransformBlock(output, i*8, 16, output, i*8)` per block, allocating a new output byte[] per call; IGE is inherently sequential for encryption — [Encryption.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Encryption.cs)
- Obfuscation (AesCtr) is a byte-by-byte XOR loop and only compiled if `OBFUSCATION` symbol defined — same file; reactor reads frames then decrypts.
- Each upload part allocates a fresh `byte[512KB]` (GC pressure at LOH threshold? 512 KB > 85 KB -> Large Object Heap) — Client.Helpers.cs. (LOH note is my inference.)
- Maintainer guidance on slow speeds: test in Release builds, reduce logging ("too many logs"), consider Telegram throttling by time of day / DC / premium status, network/disk quality — [issue #261, comment 2025-03-30](https://github.com/wiz0u/WTelegramClient/issues/261)
- `WTelegram.Helpers.Log` verbosity: `Helpers.Log = (lvl, str) => {}` removes console/IO cost; Sending/receiving each message logs at level 1 (visible in the send path code) — [Client.cs](https://github.com/wiz0u/WTelegramClient/blob/master/src/Client.cs)

### Inferences
- AES-IGE speed: assume order of 100s of MB/s per core, fine for ~20 MB/s targets; becomes a limit only near 50-100+ MB/s per connection. Not measured.
- Config settings: no Config key exists for TCP buffers, MaxCodePoint etc. (I found none in Client.cs; "MaxCodePoint" exists as a Helpers/text setting unrelated to transfers). Use `TcpFactory` to set `NoDelay`, `ReceiveBufferSize`, `SendBufferSize` if desired. Padded intermediate mode is transport-level only.
- Issue #207: maintainer pointed at AppConfig options `small_queue_max_active_operations_count` / `large_queue_max_active_operations_count` (Telegram-side client hints) — [issue #207](https://github.com/wiz0u/WTelegramClient/issues/207)

### Gaps
- No profiling data on crypto share of CPU.

## 6. Known throughput numbers

### Cited Findings
- Maintainer (2025-03-30): on a cloud-hosted bot with a solid connection, "17-22 MB/s for download" and "11-19 MB/s for upload" are achievable — [issue #261](https://github.com/wiz0u/WTelegramClient/issues/261)
- User report (2024-06): premium account sometimes only ~5 Mbps on a 100 Mbps link for downloads (before media-DC change) — [issue #261](https://github.com/wiz0u/WTelegramClient/issues/261)
- Maintainer advice on parallelism (2023): 10 parallel x 512 KB probably already hits ISP/Telegram limits; more can give FLOOD_WAIT; can raise by editing `_parallelTransfers` in source — [issue #207](https://github.com/wiz0u/WTelegramClient/issues/207)

### Inferences
- The reported ~11-19 MB/s upload ceiling with defaults suggests library-level gains are bounded; beyond that, Telegram server-side per-account/per-connection throttling (and Premium speedup) dominates. Multi-connection uploads might exceed it but no published numbers found.

### Gaps
- No published benchmark of WTelegramClient with ParallelTransfers > 10 or with multiple connections; no non-bot (user account) upload speed figures for 2025-2026.

## Practical recipe (derived)
1. Quick win: `client.ParallelTransfers = 8..16` (set before transfers), Release build, disable verbose logging; keep FilePartSize at 512 KB for uploads.
2. If limited: own upload loop with N concurrent `Upload_SaveBigFilePart` (random file_id, `InputFileBig`), read file with async random access, reuse buffers via ArrayPool, handle FLOOD_WAIT by backing off.
3. If still limited: K additional Client instances (separate sessions) round-robin parts; expect diminishing returns / flood waits.
4. Downloads: custom `Upload_GetFile` loop with 1 MB chunks and 1 MB-aligned offsets over the media DC client, `RandomAccess.Write` to a preallocated file.
