# IDM-style acceleration logic mapped onto a Telegram (MTProto) chunked file system for .NET 10

Source-access note: core.telegram.org, en.wikipedia.org were unreachable by fetch tools (not in the session's allowed network domains); Telegram rules below come from search-result excerpts and a GitHub mirror of the TL docs. Claims tagged [unverified-background] are from the author's prior knowledge, not a fetched source.

## 1. How do IDM / aria2 / segmented downloaders schedule segments and adapt?

### Takeaway
IDM does not pre-split once: when a connection frees up it finds the largest remaining segment and halves it, reuses the already-open connection, and persists segment positions several times per minute. aria2 is coarser (fixed pieces, min-split-size, a piece selector that minimises new connections) but exposes the same knobs (split count, retries, low-speed drop, speed caps, disk cache).

### Cited Findings
- IDM divides the file into segments dynamically during the download, unlike accelerators that split once before start; when a new connection becomes available IDM finds the largest segment and divides it in half, the new connection starting from the middle of that segment. — [IDM: Dynamic Segmentation](https://www.internetdownloadmanager.com/support/segmentation.html)
- IDM "in-half division rule"; full reuse of finished connections without additional connect/login stages; selectable timeout and number of connections. — [IDM: Dynamic Segmentation](https://www.internetdownloadmanager.com/support/segmentation.html)
- When a connection finishes its segment and the next connection has not started its own yet, IDM reassigns that segment to the first connection; otherwise the idle connection helps slow ones by halving the largest segment, but does not split when the segment is too small for the connection type. — [IDM: Dynamic Segmentation](https://www.internetdownloadmanager.com/support/segmentation.html)
- IDM saves all file positions several times per minute, so it resumes and assembles correctly after pause or unexpected power loss; resume creates new start positions. — [IDM: Dynamic Segmentation](https://www.internetdownloadmanager.com/support/segmentation.html)
- IDM's home page claims acceleration "up to 8 times" (older meta text says "up to 5 times") from dynamic segmentation + connection reuse. The "8-32 connections" figure is NOT stated on the pages I fetched (a SuperUser question mentions IDM "already using 8 connections per file"). — [IDM home](https://www.internetdownloadmanager.com/); [SuperUser](https://superuser.com/questions/1329854/limited-speed-per-download-have-to-download-multiple-files-at-once-to-get-bette)
- aria2 `-x/--max-connection-per-server` default 1; `-k/--min-split-size`: aria2 does not split ranges smaller than 2*SIZE (e.g. 20 MiB with 10M splits into two ranges; with 15M no split). — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)
- aria2 `--stream-piece-selector=default` picks pieces to reduce the number of connections established ("establishing a connection is an expensive operation"); `inorder` picks the piece closest to file start (useful for streaming; pair with HTTP pipelining). — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)
- aria2 `--lowest-speed-limit` closes a connection whose speed is at/below the value (default 0 = off); `-m/--max-tries` default 5 (0 = unlimited); `--retry-wait` default 0; `--max-download-limit` per download and `--max-overall-download-limit` global (default 0 = unlimited). — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)
- aria2 `--disk-cache` (default 16M) buffers downloaded data in memory so writes happen in larger units reordered by file offset, reducing disk I/O. — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)
- aria2 resume: stopping with Ctrl-C and re-running with the same arguments in the same directory resumes. — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)

### Inferences
- The IDM scheduler is a work-stealing algorithm over byte ranges: a worker that runs dry splits the victim with the most remaining bytes at its midpoint. For Telegram this translates to part-index ranges: steal the upper half of the largest remaining [startPart,endPart) range.
- A "minimum split size" guard (aria2 `min-split-size`, IDM "too small") maps to "do not split a range with fewer than ~2*K parts left".
- Sparse file writes and per-segment resume are not described in IDM/aria2 pages I fetched beyond position persistence; sparse behaviour is OS (NTFS) behaviour, see section 3.

### Gaps
- IDM's exact max connection count (8/16/32), retry/backoff policy and speed-limiter algorithm are not documented on fetched pages. Adaptive concurrency in IDM is not documented; treat AIMD as my own design.
- axel and papers on segmented downloading were not retrieved.

## 2. Upload design: part-level window, connection pool, parallel chunk messages, AIMD, FLOOD_WAIT

### Takeaway
Pipeline many `upload.saveBigFilePart` calls (window of 8-16 outstanding per connection, 2-4 connections), bound memory by a part-buffer semaphore, persist a per-part bitmap, and drive concurrency with AIMD that halves on FLOOD_WAIT/timeouts and honours the server-specified wait.

### Cited Findings
- `upload.saveBigFilePart` is for files over 10 MB; signature `file_id:long file_part:int file_total_parts:int bytes:bytes = Bool`. — [TL docs mirror](https://raw.githubusercontent.com/wfjsw/telegram-core-docs/master/method/upload.saveBigFilePart.md); [Telegram files doc excerpt](https://core.telegram.org/api/files)
- Part content limit is 512 KB ("size limit (512 KB) for the content of the file part has been exceeded" error); all parts must have the same part_size; wrong part count yields a "number of file parts is invalid" error. — [Telegram files doc excerpts via search](https://core.telegram.org/api/files)
- For `upload.getFile`: limit must be divisible by 4 KB, 1048576 (1 MB) must be divisible by limit (so requests do not cross 1 MB boundaries); offset must be divisible by 1 KB (error OFFSET_INVALID otherwise); a `precise` flag relaxes these checks. — [upload.getFile](https://core.telegram.org/method/upload.getFile); [files doc](https://core.telegram.org/api/files)
- WTelegramClient (a .NET MTProto library) caps parallel transfers at 10 via an internal semaphore (`_parallelTransfers`); its author warns that too many parallel downloads may trigger FLOOD_WAIT and says ~10 parallel pieces of up to 512K usually saturate bandwidth. He also points to AppConfig keys `small_queue_max_active_operations_count` / `large_queue_max_active_operations_count`. — [WTelegramClient #207](https://github.com/wiz0u/WTelegramClient/issues/207)

### Inferences (design)
- Hierarchy: File -> N chunk messages (each <= ~1.9 GB, or 2 GB/4 GB limits [unverified-background]) -> parts of 512 KB (524288 B). file_total_parts per chunk = ceil(chunkSize/512KB); all parts except the last must be exactly 512 KB.
- Per chunk upload: a random 64-bit file_id; N workers pull part indices from a `Channel<int>` or range queue; each worker reads the part from disk (FileStream with RandomAccess.Read into ArrayPool buffers) and awaits `Upload_SaveBigFilePart`. Parts may complete out of order; the server assembles by file_part.
- Memory bound: a `SemaphoreSlim(maxInflightParts)` (e.g. 32 parts = 16 MB per file) acquired before reading a part and released after the RPC ack; use ArrayPool<byte>.Shared.
- Connections: pool of 2-4 clients/sessions to the same DC (extra authorised senders, e.g. WTelegramClient `GetClientForDC`/exported auth [unverified-background]); each gets its own in-flight window (8-16). Since the lib caps at 10 concurrent transfers by default, plan total in-flight <= ~10-16 unless the cap is raised.
- Parallel chunk messages: run 2-3 chunks concurrently only if single-chunk part parallelism cannot fill the link; otherwise sequential chunks keep resume simple.
- Resume state: persist (fileId, chunkIndex, file_id of the Telegram upload, partSize, totalParts, bitmap of acked parts) in SQLite/JSON, flushed every few seconds (IDM saves several times/min). Caveat [unverified-background]: partial uploads (file_id + saved parts) are kept server-side only a limited time; on resume after long gaps, restart the chunk with a new file_id. Mark chunk done only after `messages.sendMedia` returns the message id; store message id.
- Per-part retry: exponential backoff with jitter (e.g. 0.5 s * 2^n, cap 30 s, max ~8 tries); on FLOOD_WAIT_X sleep X seconds (+margin) and reduce window; on network errors/reconnect re-queue the part (idempotent: re-sending same file_part overwrites).
- AIMD: cwnd starts at 4 parts, +1 per RTT-worth of successful acks (additive up to cap 16/connection), x0.5 on FLOOD_WAIT, timeout, or RPC latency > 3x baseline; slow-start (double) until first loss. Global token bucket as speed limiter (IDM/aria2 `max-overall-download-limit` analogue).
- Work-stealing: when a worker's range is empty, steal the upper half of the largest remaining range (IDM rule); for uploads of one file the shared queue gives the same effect more simply.

### Gaps
- Official numeric limits (max 4000 parts, 2 GB / 4 GB file size, FLOOD_WAIT thresholds, saved-part lifetime) could not be verified because core.telegram.org was unreachable; confirm before hard-coding.
- No source found for how many concurrent saveBigFilePart calls Telegram tolerates per DC before FLOOD_WAIT; must be empirically measured.

## 3. Download design: parallel GetFile, ordered/sparse writes, WinFsp read-ahead

### Takeaway
Issue 1 MB-aligned (or 512 KB) `upload.getFile` requests in parallel with a reorder/write-behind buffer; for a random-access virtual drive, keep a per-chunk part cache and a read-ahead window, because WinFsp/Windows reads arrive in small, sometimes out-of-order requests.

### Cited Findings
- getFile alignment constraints: limit multiple of 4 KB and dividing 1 MB; offset multiple of 1 KB (see section 2 sources). — [upload.getFile](https://core.telegram.org/method/upload.getFile); [files doc](https://core.telegram.org/api/files)
- aria2 buffers and reorders writes by offset via `--disk-cache` to reduce I/O. — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)
- aria2 `inorder` piece selector favours sequential delivery for streaming. — [aria2c manual](https://aria2.github.io/manual/en/html/aria2c.html)

### Inferences
- Full-file download (copy out): pre-create the target (`FileStream` with `SetLength`; NTFS sparse via FSCTL_SET_SPARSE is optional [unverified-background]); N workers fetch offsets k*1 MB; write each block with `RandomAccess.Write(handle, data, offset)` which is thread-safe for positional I/O in .NET, so no strict ordering is required; track completion bitmap for resume.
- Streaming/random reads via WinFsp: serve `Read(offset,len)` by mapping to (chunk message, in-chunk offset), fetching aligned 1 MB blocks, keeping an LRU block cache; on detecting sequential access, prefetch the next 4-8 blocks in parallel (the "inorder" analogue); on random jump, cancel/deprioritise stale prefetch. Do not issue one getFile per small OS read (4-64 KB): that would re-incur one RTT each.
- Because an in-chunk offset beyond chunk boundaries needs the next message, treat chunks as separate "files" with a fixed chunk size so global offset -> (chunk, offset) is arithmetic.
- Download connections: same 2-4 client pool; cap total parallel getFile at ~10 (WTelegramClient default) and back off on FLOOD_WAIT.

### Gaps
- No WinFsp documentation was fetched for its caching/read-ahead behaviour (e.g. FileInfoTimeout, kernel cache flags); the above is design inference and must be verified against WinFsp docs.
- Whether Telegram permits parallel getFile from several connections without throttling per account was not found.

## 4. Pitfalls: BDP, latency-bound single stream, pipelining

### Takeaway
A stop-and-wait loop moves one part per RTT, so throughput = part_size / RTT (512 KB / 0.1-0.2 s = 2.5-5 MB/s, 20-40 Mbit/s); keeping W requests in flight multiplies this by W until link or server limits are reached.

### Cited Findings
- TCP throughput is bounded by min(rwnd, cwnd)/RTT; the window and RTT determine bandwidth. Example table for a 64 KB window: 100 ms -> ~5.2 Mbps, 200 ms -> ~2.6 Mbps. — [StackOverflow: TCP max throughput](https://stackoverflow.com/questions/13957768/tcp-max-throughput-and-browsers)
- Worked BDP example: BDP = bandwidth x RTT (8 Gbps x 0.140 s / 8 = 140 MB); a flow limited only by bytes-in-flight reaches window/RTT. — [ArchCrux](https://www.archcrux.com/interview/distributed-systems/questions/the-link-is-10-gbps-why-is-one-file-moving-at-200-mbps)
- WTelegramClient author: ~10 parallel transfers of up to 512K each usually reach good bandwidth. — [WTelegramClient #207](https://github.com/wiz0u/WTelegramClient/issues/207)

### Inferences (arithmetic, mine)
- One outstanding 512 KB request: 0.5 MB / 0.100 s = 5 MB/s (~40 Mbit/s); at 200 ms = 2.5 MB/s (~20 Mbit/s), regardless of a 1 Gbit link, plus server processing and per-part ack time.
- With window W: throughput ~ W * 0.5 MB / RTT. W=8 at 150 ms ~ 26.7 MB/s; W=16 ~ 53 MB/s, capped by uplink and Telegram per-account limits. Required W to fill link B: W = B*RTT/512 KB (e.g. 100 Mbit/s = 12.5 MB/s at 150 ms -> ~3.7 parts; 1 Gbit/s -> ~37 parts, so multiple connections help).
- Beyond application-level window, a single TCP connection also has its own cwnd/head-of-line blocking; multiple MTProto connections (2-4) spread this (the same reason IDM uses multiple connections), but each connection's TCP slow start restarts, so reuse connections (IDM connection reuse) rather than reconnecting per chunk.
- Other pitfalls: reading the disk synchronously inside the send loop (stalls the pipeline); unbounded Task.WhenAll over all parts (memory blowup: 4 GB file = 8000 tasks and buffers); last part smaller than part_size is allowed only as final part; retried parts must keep identical size; calling saveBigFilePart with file_total_parts inconsistent across parts -> error.

### Gaps
- Actual RTT to the user's Telegram DC and per-account throughput caps are unmeasured; recommend a benchmark harness sweeping W in {1,2,4,8,16,32} and connections in {1..4}.
