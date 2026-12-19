# Telegram server-side limits affecting large-file (2-4 GB) upload/download speed over MTProto

Research caveat: core.telegram.org was NOT reachable via WebFetch (host not allowed in this session) and Firecrawl scrape refused the files/method pages. Official text below was obtained through Firecrawl developer-search passages quoting the official pages (core.telegram.org/api/files, /api/datacenter, /api/errors) and via a direct scrape of /api/terms. Search covered up to Dec 2026.

## Official file API rules (part sizes, big files, parallelism, 2 GB vs 4 GB)

### Takeaway
Upload = parts of at most 512 KB (part_size must divide 512 KB and be a multiple of 1 KB), files over 10 MB use upload.saveBigFilePart, and the maximum number of parts is set by appConfig (separate values for free vs Premium, which is what gives the 2 GB vs 4 GB cap). Telegram explicitly recommends a tunable number X of in-flight parts per queue and Y parallel queues on separate TCP connections. Downloads use upload.getFile with at most 1 MB per request, and clients should cap the number of parallel file downloads per DC via client config.

### Cited Findings
- Parts must all be the same size: `part_size % 1024 = 0` and `524288 % part_size = 0`; the last part may be smaller. 512 KB is "the recommended part_size to avoid excessive protocol overhead". — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Max uploadable parts are given by appConfig fields `upload_max_fileparts_default` (non-Premium) and `upload_max_fileparts_premium` (Premium); the limit ignores part_size, so the total size limit is reached only with 512 KB parts. file_part ranges from 0 to (config value - 1). — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Use upload.saveBigFilePart (with file_total_parts, and inputFileBig afterwards) when the file is over 10 MB; saveFilePart for smaller files. — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Uploaded parts are stored temporarily; lifetime is "between several minutes and several hours" depending on storage load, after which they become unavailable (so a very slow 4 GB upload can lose early parts -> FILE_PART_X_MISSING). — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Official performance advice: use a local (not invokeAfterMsgs) call queue with X parts in flight at once; each success triggers the next part; X is "tuned to achieve maximum performance". To go further, use a tunable number Y of parallel queues linked to separate TCP connections to the datacenters. No numeric recommendation for X or Y is given. — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Upload errors: FILE_PARTS_INVALID (number of parts not in 1..upload_max_fileparts_*), FILE_PART_INVALID (index not in 0..max-1), FILE_PART_TOO_BIG (>512 KB), FILE_PART_EMPTY, FILE_PART_SIZE_INVALID (512 KB not divisible by part_size), FILE_PART_SIZE_CHANGED (part size differs from earlier parts), FILE_PART_TOO_SMALL (saveBigFilePart method page). — [core.telegram.org/api/files](https://core.telegram.org/api/files); [upload.saveBigFilePart](https://core.telegram.org/method/upload.saveBigFilePart)
- On the final call (messages.sendMedia / uploadMedia): FILE_PARTS_INVALID, MD5_CHECKSUM_INVALID, and FILE_PART_X_MISSING = "Part X of the file is missing from storage. Try repeating the method call to resave the part." — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Download: upload.getFile with offset/limit. Without `precise`: offset and limit divisible by 4 KB, 1 MB divisible by limit. With `precise`: divisible by 1 KB, limit <= 1 MB. Each request must lie within one 1 MB-aligned chunk. So max 1 MB per request. — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Download parallelism rule: when downloading several files in parallel from the same DC, clients should run at most `small_queue_max_active_operations_count` / `large_queue_max_active_operations_count` files in parallel (for files smaller/bigger than 20 MB), values from client configuration parameters. Numeric values not retrieved. — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Download errors: FILE_MIGRATE_X (file lives in DC X), FLOOD_WAIT_X, FLOOD_PREMIUM_WAIT_X, FILE_REFERENCE_EXPIRED (must refresh the reference, relevant for multi-hour downloads), OFFSET_INVALID, LIMIT_INVALID. CDN redirect (upload.fileCdnRedirect) possible; per-chunk SHA-256 verification via upload.getFileHashes recommended. — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Third-party libs hard-code stale constants: gotd/mautrix-telegram say file_part 0..3999 (older docs said 2999, i.e. an earlier 1.5 GB limit) — these predate/ignore appConfig. — [mautrix constants](https://pkg.go.dev/go.mau.fi/mautrix-telegram/pkg/gotd/constant); [StackOverflow 45147676](https://stackoverflow.com/questions/45147676/telegram-api-files-uploading)

### Inferences
- Arithmetic: 512 KB x 4000 parts = about 2000 MiB (~1.95 GiB) and x 8000 = ~3.9 GiB. This matches the widely reported 2 GB (free) / 4 GB (Premium) caps, so I infer appConfig values of roughly 4000 / 8000 parts, but I did NOT see the actual appConfig numbers in a source. Clients must read them from help.getAppConfig, and must use 512 KB parts for a 2-4 GB file (a 128 KB part size would cap files at ~500 MB / ~1 GB).
- A 4 GB file = ~8000 sequential-ish requests of 512 KB; throughput is then bounded by (in-flight parts x 512 KB) / RTT per connection, so high X and Y matter more than anything else on the client side.

### Gaps
- The exact appConfig numbers (upload_max_fileparts_default/premium), upload_premium_speedup_upload/download multipliers, upload_premium_speedup_notify_period, and *_queue_max_active_operations_count values were not found in a fetched source.
- No official numeric guidance for X (in-flight parts) or Y (connections).

## Speed throttling: per-connection, per-DC, Free vs Premium, geography

### Takeaway
Free accounts are throttled server-side after tens of GB of transfer (FLOOD_PREMIUM_WAIT_X); Premium lifts that throttle, but real-world reports show Premium desktop downloads still often cap near ~10 MB/s on a single connection, and uploads of ~1 MB/s were reported for both account types in some periods. Official sources give no per-DC speed difference or geography data.

### Cited Findings
- Official: FLOOD_PREMIUM_WAIT_X on upload = "upload speed is limited because the current account does not have a Premium subscription"; client must auto-retry after X seconds and show a Premium upsell offering to raise upload speed `upload_premium_speedup_upload` times. Same for downloads (`upload_premium_speedup_download`). "This error can only be received when the user has uploaded tens of gigabytes or more." — [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Telegram's own marketing: Premium gives downloads "as fast as your network can keep up" (free downloads are speed-limited). — [Telegram blog](https://telegram.org/blog/700-million-and-premium)
- tdesktop maintainer (May 2024): slow uploads for non-Premium were "server side upload speed throttling for non Premium users once they exceed some amount of monthly non-speed-limited upload"; check mtproto logs for FLOOD_PREMIUM_WAIT. Threshold number not disclosed. Same thread: a user reported uploads pausing ~15 s every ~12 MB; after a server-side fix a Premium user reported ~310 Mbps (101 GB in 46 min); a separate server-side large-upload bug and a DC power outage were also blamed for slowness. — [tdesktop #27938](https://github.com/telegramdesktop/tdesktop/issues/27938)
- tdesktop #24700 (open since June 2022): Premium downloads on a 1 Gbps line stuck at ~10 MB/s on Desktop; one user saw ~15 MB/s for a 961 MB file (64 s); iOS Premium reportedly full speed; a maintainer said videos use StreamedFileDownloader and are the only difference vs. files; Nov 2025 comment: Desktop reached near 1 GB/s on a collaborator's line; another says API connections are "hard capped at 10Mbps" (unverified). — [tdesktop #24700](https://github.com/telegramdesktop/tdesktop/issues/24700)
- Unverified claim in the same thread (Oct 2026, commenter self-promoting own project, rejected by another user): single-TCP bandwidth-delay limit gives ~8-12 MB/s at 60-100 ms RTT; DC2 Amsterdam / DC4 Miami cited; mobile uses 8 parallel download connections; tdesktop one connection per DC with 2-3 in flight. Treat as speculation. — [tdesktop #24700](https://github.com/telegramdesktop/tdesktop/issues/24700)
- Other user reports: upload ~1 MB/s on Desktop even on Premium ([tdesktop #27236](https://github.com/telegramdesktop/tdesktop/issues/27236), title only seen in search snippet); "Super slow speeds on premium" ([#28830](https://github.com/telegramdesktop/tdesktop/issues/28830)); Premium export-chat downloads throttled like free ([#26818](https://github.com/telegramdesktop/tdesktop/issues/26818)) — snippets only, not fully read.
- Claim (secondary, Russian article summarized by search tool, unverified): official app code shows ~10x speedup for Premium. — [trashbox.ru](https://trashbox.ru/link/2024-04-02-klyuchevoe-preimuschestvo-premium)
- Third-party SDK README claims ~7+ MB/s with parallel connections vs 0.3-0.5 MB/s single-connection Telethon downloads (vendor claim, not an independent benchmark). — [TeleGet on PyPI](https://pypi.org/project/teleget9527/)

### Inferences
- Throttle is per-account and volume-triggered (tens of GB), so a drive-like app that moves multi-GB files will likely hit FLOOD_PREMIUM_WAIT on free accounts regardless of connection count; Premium is the only documented remedy.
- Desktop-client slowness reports are partly client design (single connection, few in-flight requests), so a custom client with parallel media-DC connections can plausibly exceed them; no official figure confirms the achievable ceiling.

### Gaps
- No sourced per-DC (DC1-5) speed comparison, and nothing specific on Uzbekistan -> DC4 (Amsterdam)/DC2/DC5 routing or latency. Only the unverified DC2/DC4 mention above. Recommend measuring RTT and throughput to the account's home/media DC empirically.
- No official or measured numbers for free-account throttled speed (e.g. MB/s after throttle) or the monthly threshold.

## FLOOD_WAIT / FLOOD_PREMIUM_WAIT and tolerated concurrency

### Takeaway
No official figure for tolerated concurrent requests exists; the doc says to tune X and Y empirically. Practitioners hit FLOOD_PREMIUM_WAIT_X on SaveBigFilePart with free accounts and mitigate by lowering concurrency/respecting the wait; missing parts then show up as FILE_PART_X_MISSING.

### Cited Findings
- Telethon user hit `FLOOD_PREMIUM_WAIT_3 (caused by SaveBigFilePartRequest)` uploading a 2 GB video; Telethon issue #4419 reports `FLOOD_PREMIUM_WAIT_9` on SaveFilePart interrupting large uploads and notes Telegram shows a Premium upsell. — [StackOverflow 78597503](https://stackoverflow.com/questions/78597503/how-to-resolve-flood-premium-wait-3-error-during-large-file-upload); [Telethon #4419](https://github.com/lonamiwebs/telethon/issues/4419)
- A Pyrogram fork PR documents the failure chain: many FLOOD_PREMIUM_WAIT_X on upload.SaveBigFilePart, then FILE_PART_X_MISSING on messages.UploadMedia because the library returned the InputFile before all parts finished; fix = wait for all part acks, honor FloodWait/FloodPremiumWait (up to 4 retries/part, max 60 s waits), keep 4 internal workers for big files. — [vrhasya/pyro PR #1](https://github.com/vrhasya/pyro/pull/1)
- Telegram-Drive-Unlimited (a Telegram-as-drive project) sets worker_count = 1 (one part at a time, each confirmed before the next) so that free accounts "avoid flood_premium_wait"; an earlier multi-connection fork was inert. Anecdotal design choice, not a measured guarantee. — [xelema/Telegram-Drive-Unlimited PR #13](https://github.com/xelema/Telegram-Drive-Unlimited/pull/13)
- FastTelethon-style helper (adapted from mautrix-telegram) uses one sender per connection and adds FloodWait handling; third-party SDK says too-fast requests trigger FloodWaitError of 30 s to 24 h (vendor claim). — [FastTelethon gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6); [TeleGet](https://pypi.org/project/teleget9527/)
- Errors doc: FLOOD_WAIT_X means repeat after X seconds; FLOOD_PREMIUM_WAIT_X likewise but tied to non-Premium speed limiting. — [core.telegram.org/api/files](https://core.telegram.org/api/files)

### Inferences
- Robust uploader design: finish all part acks before the final send call, retry per-part on FLOOD_*_WAIT with the server-given delay, and on FILE_PART_X_MISSING re-upload just part X and retry the send. Keep upload duration well below the "minutes to hours" part retention window.

### Gaps
- No source states the maximum concurrent saveBigFilePart/getFile requests before throttling; no documented per-method rate limits.

## Multiple simultaneous connections, AUTH_KEY_DUPLICATED, export/import authorization

### Takeaway
Official docs (current) say parallel connections are allowed and recommended on media DCs for file transfer, but the main (non-media) connection normally allows only a single session per logged-in authorization; exceeding it (beyond the server-advertised `tmp_sessions`) triggers AUTH_KEY_DUPLICATED, which invalidates the auth key and forces re-login.

### Cited Findings
- AUTH_KEY_DUPLICATED "is only emitted if any of the non-media DC detects that an authorized session is sending requests in parallel from two separate TCP connections, from the same or different IP addresses. Note that parallel connections are still allowed and actually recommended for media DCs." "Session" here = logged-in session (account.getAuthorizations), not MTProto session. Dedicated file-transfer sessions on media DCs are exempt. After the error the session is invalidated and the user must log in again with a new auth key. — [core.telegram.org/api/errors](https://core.telegram.org/api/errors)
- One auth key may serve multiple independent MTProto sessions (separate session_id); large-file queries (upload.getFile, upload.saveFilePart) should go through separate sessions/connections used for nothing else, to media-only DCs (dcOption `media_only` flag); media DC sessions can be parallelized with or without PFS. — [core.telegram.org/api/datacenter](https://core.telegram.org/api/datacenter)
- Main sessions: number allowed to home DC advertised by `tmp_sessions` in config/auth.authorization; if >1 client may open that many (PFS mandatory), otherwise exactly one; exceeding it terminates all sessions with AUTH_KEY_DUPLICATED and invalidates the key. — [core.telegram.org/api/datacenter](https://core.telegram.org/api/datacenter)
- auth.exportAuthorization(dc_id) must run on the current DC; auth.importAuthorization(id, bytes) on the target DC; afterwards authorized queries work there (used when the file lives in another DC, e.g. FILE_MIGRATE_X). Errors: DC_ID_INVALID, AUTH_BYTES_INVALID, USER_ID_INVALID. — [core.telegram.org/api/datacenter](https://core.telegram.org/api/datacenter); [auth.exportAuthorization](https://core.telegram.org/method/auth.exportAuthorization)

### Inferences
- Safe pattern: one main session to the home DC; for each file-transfer DC, export/import authorization once, then open N extra connections (media DC where available) used only for upload.saveBigFilePart / upload.getFile. Do not run RPC/update traffic on more than one main connection, and do not reuse one saved session file in two processes at once.
- Export/import to a different DC is a normal documented flow and did not appear in any source as penalized; the penalty is about concurrent main-DC sessions.

### Gaps
- Value of `tmp_sessions` in practice (whether Telegram currently grants >1) not found; no confirmed max number of media connections tolerated.

## API Terms of Service, "cloud storage" use, ban risk

### Takeaway
The API ToS (fetched in full) says nothing explicit about storage volume or rate limits, but forbids interfering with basic Telegram functionality, requires own api_id, and bans AI-training use of data. No official statement on heavy personal-cloud use; ban risk evidence found was only anecdotal/forum-level.

### Cited Findings
- ToS points: privacy/security guidelines compliance; own api_id required; forbidden to interfere with basic functionality (actions without user's knowledge/consent, etc.); prohibited to use platform data to train/fine-tune AI/ML; app title must not include "Telegram" unless prefixed "Unofficial"; no official logo; breach -> notification and 10 days to fix before API access is discontinued and app stores contacted. — [Telegram API Terms of Service](https://core.telegram.org/api/terms)
- ToS has no clause on storage quotas, bulk upload, or "cloud drive" use; Telegram's server-side lever is the Premium-gated speed throttle (FLOOD_PREMIUM_WAIT) described above. — [Telegram API Terms of Service](https://core.telegram.org/api/terms); [core.telegram.org/api/files](https://core.telegram.org/api/files)
- Ban-risk searches returned only marketing/forum content (LinkedIn tips, BlackHatWorld, Reddit abuse-notification threads), mostly about spam/outreach automation, not storage; not reliable evidence for upload volume. — [BlackHatWorld thread](https://www.blackhatworld.com/seo/avoiding-ban-shadowbans-on-telegram.1563403/page-2)

### Inferences
- Risk for a personal-drive app is more about spam-like behavior patterns, mass-flagged content, or violating the AUTH_KEY_DUPLICATED/parallel-main-session rule (which logs the user out) than about raw upload volume; the volume lever Telegram documents is speed throttling, not bans.

### Gaps
- Telegram main Terms of Service (telegram.org/tos) and FAQ on storage abuse were not retrieved; no authoritative case of a ban for heavy personal file storage found.

## Items for the main session (not from user memory; no stored memory found)
No user memory notes were available. Access note: core.telegram.org must be allowed in the session's network settings for direct WebFetch of the official pages.
