# Multi-connection, multi-session, multi-account and bot approaches to speed up Telegram large-file uploads, and their risks

Scope note: core.telegram.org pages (api/files, api/datacenter, bots/api) could not be fetched directly in this environment (host blocked / scraper unsupported). Only api/terms was retrievable in full (cached). Statements about api/files come from search-engine summaries of that page and are marked "via search summary". Much of the question set (bot flood limits, bot speed vs user, bot admin in private channel, auth-key/session limits, ban evidence for multi-session, AES-GCM cost, TCP tuning, AV scanning) was NOT answerable from sources found and is listed under Gaps or marked as general knowledge (unverified).

## 1. Bot API limits, bots via MTProto, bot flood limits, bot posting into a private channel

### Takeaway
Cloud Bot API: 50 MB upload / 20 MB download; a local Bot API server (--local) raises upload to 2000 MB and removes the download cap. A bot token over MTProto can call upload.saveBigFilePart (docs say users and bots can), but no source found shows it is faster than a user account, and the 2 GB ceiling still applies (bots have no Premium). Bots posting into a private channel as admin and bot flood limits: not verified.

### Cited Findings
- tdlib README: local mode (--local) lets the server download files without size limit and upload up to 2000 MB. — [tdlib/telegram-bot-api README](https://cdn.jsdelivr.net/gh/tdlib/telegram-bot-api@master/README.md)
- Cloud Bot API 50 MB upload / 20 MB getFile download limits are reported by secondary sources (not primary Telegram page, which was unfetchable). — [fast.io](https://fast.io/resources/telegram-file-size-limit/), [bigmike.help](https://bigmike.help/en/devops/local-telegram-bot-api-advantages-limitations-of-the-standard-api-and-set-eb4a3b/)
- Without --local the local server behaves like cloud with the same file limits. — [bigmike.help](https://bigmike.help/en/devops/local-telegram-bot-api-advantages-limitations-of-the-standard-api-and-set-eb4a3b/)
- upload.saveBigFilePart is for files >10 MB; reference page says usable by both users and bots (via search summary). — [upload.saveBigFilePart](https://core.telegram.org/method/upload.saveBigFilePart.md)
- A third-party project uses MTProto bot uploads up to 2000 MB per file, "Telegram's limit for a bot" (no speed figures). — [search result, backupgram large files](https://backupgram.readthedocs.io/en/latest/LARGE_FILES/)
- TDLib maintainer: flood limits are server-set, cannot be avoided by the client, and TDLib cannot list exact limits. — [tdlib/td#3003](https://github.com/tdlib/td/issues/3003)
- Anecdote: a user reported a local-server media group of two 2000 MB files worked only while total stayed under 4000 MB (unverified). — [tdlib/telegram-bot-api#671](https://github.com/tdlib/telegram-bot-api/issues/671) (via search summary)

### Inferences
- A bot gives no size benefit over a free user account (both 2 GB); a Premium user (4 GB) exceeds a bot. A bot could only help if its upload throttling differs, which is undocumented.
- A bot would add a second identity and complexity (bot must be channel admin; general Telegram knowledge, unverified here) without a demonstrated speed gain.

### Gaps
- No source on bot-specific FLOOD limits for saveBigFilePart or on bot upload speed vs user.
- Could not confirm from Telegram docs that a bot can be admin and post into a private channel (widely known in practice, but not sourced here).
- Primary bots/api page unreadable; 50/20 MB figures rest on secondary sources.

## 2. Multiple sessions/auth keys of the same account, helper accounts, ToS/ban risk

### Takeaway
No source found documents a ban for using several sessions of your own account, nor session-count limits. The API ToS does not explicitly forbid parallel transfers, but forbids interfering with basic Telegram functionality and requires own api_id; flooding/spam use of userbots is reported to cause permanent bans. Helper accounts used to dodge per-account throttling is a circumvention pattern; risk unquantified.

### Cited Findings
- API ToS 1.4: "It is forbidden to interfere with the basic functionality of Telegram", including making actions on behalf of the user without knowledge/consent. 2.1: must obtain own api_id. 4.2: violations not fixed within 10 days lead to API access discontinued. The terms contain no explicit clause about rate-limit circumvention or multiple accounts. — [Telegram API Terms of Service](https://core.telegram.org/api/terms)
- AUTH_KEY_DUPLICATED: same auth key (session file) used in more than one place simultaneously; fix is to log in again with a new session. So parallel uploads must use separate auth keys (e.g., export/import authorization), never copy the same key. — [Pyrogram FAQ](https://pyrogrom.readthedocs.io/en/latest/faq.html), [Pyrogram errors](https://pyrogrammod.readthedocs.io/en/dev/api/errors/unauthorized.html) (via search summary)
- gotd/td support notes: using any client for flooding, spamming, botting channels leads to a permanent ban; appeal via recover@telegram.org. — [gotd/td SUPPORT.md](https://raw.githubusercontent.com/gotd/td/main/.github/SUPPORT.md) (via search summary)
- Reports of bans minutes after login from new platforms exist, cause unconfirmed. — [haiku-os forum](https://discuss.haiku-os.org/t/my-telegram-account-was-banned-after-signing-in-on-haiku/9376)

### Inferences
- Multiple full logins (separate phone-code logins) as "devices" look like new device sessions and carry the highest anti-abuse risk; sharing one login via export/import auth is far lower risk.
- Throttling for free users is per-account server side (see section 4), so extra sessions of the same account likely share the same quota; helper accounts would be needed to bypass it and would be a clear circumvention of limits.

### Gaps
- No evidence on max number of simultaneous sessions or on ban incidence from parallel own-account sessions.
- No Telegram statement that circumventing FLOOD_PREMIUM_WAIT via extra accounts violates ToS (the ToS page found has no such clause; Telegram general ToS not fetched).

## 3. Additional connections of the same session (TDLib-style, GetClientForDC / export-import auth)

### Takeaway
Telegram's own documentation explicitly endorses parallel upload of chunks over multiple connections; this is the normal, documented approach. WTelegramClient exposes a ParallelTransfers setting. Too many workers cause FLOOD_WAITs.

### Cited Findings
- Docs: multiple parallel call queues linked to separate TCP connections to the datacenters can be used to upload chunks in parallel; large-file queries to media DCs should use separate sessions/connections (via search summary). — [Uploading and Downloading Files](https://core.telegram.org/api/files)
- Recommended part size 512 KB; >10 MB files use saveBigFilePart. — [upload.saveBigFilePart](https://core.telegram.org/method/upload.saveBigFilePart.md)
- Part count limits come from config keys upload_max_fileparts_default and upload_max_fileparts_premium (values not retrieved). — [api/files](https://core.telegram.org/api/files)
- FastTelethon (from mautrix-telegram) opens extra upload senders (export/import auth), dispatches chunks round-robin; author warns high worker counts produce floodwaits. — [painor gist](https://gist.github.com/painor/7e74de80ae0c819d3e9abcf9989a8dd6)
- WTelegramClient package: ParallelTransfers property configures how many parallel chunk uploads/downloads occur at once. — [socket.dev WTelegramClient](https://socket.dev/nuget/package/wtelegramclient)

### Inferences
- Using GetClientForDC/ParallelTransfers is the sanctioned route; moderate values (e.g., 4-8) are likely safe, but optimal value is untested here (no benchmarks found).

### Gaps
- No WTelegramClient-specific benchmarks or issues on upload parallelism found.
- Exact semantics of GetClientForDC in current WTelegramClient not verified.

## 4. Premium: speed, 4 GB, cost

### Takeaway
Premium raises per-file limit from 2 GB to 4 GB and lifts server-side throttling for uploads (non-Premium accounts get FLOOD_PREMIUM_WAIT_X slowdowns after exceeding an undisclosed monthly unthrottled upload volume). Launch price was about $4.99/month (2022; current price not verified, varies by region).

### Cited Findings
- FLOOD_PREMIUM_WAIT_X: server-side error meaning upload speed is limited because account lacks Premium; clients retry after X seconds and show Premium prompt at most every upload_premium_speedup_notify_period. — [api/files](https://core.telegram.org/api/files)
- Telegram Desktop maintainer: server-side upload throttling for non-Premium users after exceeding a monthly allowance; no threshold given; Premium restores speed. — [tdesktop#27938](https://github.com/telegramdesktop/tdesktop/issues/27938)
- Premium user in the same issue achieved ~310 Mbps average (101 GB in 46 minutes) after a server-side fix; earlier saw 429 flood stalls (e.g., 15 s pause every ~12 MB). — [tdesktop#27938](https://github.com/telegramdesktop/tdesktop/issues/27938)
- TDLib saw FLOOD_PREMIUM_WAIT_15 stalling a ~50 MB upload. — [tdlib/td#3003](https://github.com/tdlib/td/issues/3003)
- Premium FAQ: subscribing lifts media download speed limits on Telegram's side. — [Telegram Premium FAQ](https://telegram.org/faq_premium)
- 4 GB upload limit for Premium; recipients need not be Premium. — [fast.io](https://fast.io/resources/telegram-file-size-limit/) (secondary)
- Price $4.99/month at 2022 launch. — [Engadget](https://www.engadget.com/telegram-premium-subscription-plan-075756557.html)
- Telegram's blog: Premium launch announcement (faster downloads, 4 GB). — [Telegram blog](https://telegram.org/blog/700-million-and-premium)

### Inferences
- For a personal app uploading many large files, the throttle is likely the dominant ceiling; Premium is the only documented way to avoid it, and it also enables 4 GB files (fewer chunked splits).
- Because the throttle is per account, extra sessions would not beat it (inference).

### Gaps
- Monthly non-throttled quota size and throttled speed not published/found.
- Current Premium price (especially Uzbekistan/region) not verified.

## 5. Other speedups (DC proximity, TCP tuning, AV scanning, SHA-256 prepass, double I/O, AES-GCM cost)

### Takeaway
No sourced material found on these. Items below are engineering reasoning, clearly unverified.

### Cited Findings
- (none directly sourced). Related: recommended 512 KB part size reduces protocol overhead — [upload.saveBigFilePart](https://core.telegram.org/method/upload.saveBigFilePart.md). Third-party downloader reported 7.55 MB/s on a free account in same DC (single data point) — [TeleGet](https://pypi.org/project/teleget9527/).

### Inferences (unverified, general engineering knowledge)
- DC for uploads is determined by the account's home DC (and media DC); the user cannot choose a closer DC, only a closer network route/VPN.
- Computing SHA-256 concurrently with upload (streaming, reading each chunk once for hash + encrypt + send) removes a prepass; hardware AES-GCM (AES-NI) runs at multiple GB/s so is negligible versus network speed.
- Writing encrypted staging file doubles disk I/O; streaming encryption directly into upload parts avoids it; excluding the staging folder from Windows Defender real-time scanning can reduce CPU/IO overhead.
- TCP tuning (window scaling, etc.) rarely matters on modern Windows; multiple connections already compensate for per-connection latency limits.

### Gaps
- No benchmarks, issues or docs located for any of these; recommend local profiling.
