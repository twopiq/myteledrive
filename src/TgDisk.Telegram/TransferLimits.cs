namespace TgDisk.Telegram;

/// <summary>Tezlik cheklovi sozlamasi. 0 — cheklanmagan. FromHour == ToHour — doim; aks holda faqat [FromHour, ToHour) soatlarida (yarim tundan o'tishi mumkin: 22→7).</summary>
public sealed record LimitSettings(long UploadBytesPerSec = 0, long DownloadBytesPerSec = 0, int FromHour = 0, int ToHour = 0)
{
    public bool ActiveAt(DateTime local)
    {
        if (FromHour == ToHour) return true;
        int h = local.Hour;
        return FromHour < ToHour ? h >= FromHour && h < ToHour : h >= FromHour || h < ToHour;
    }

    public long UploadAt(DateTime local) => ActiveAt(local) ? UploadBytesPerSec : 0;
    public long DownloadAt(DateTime local) => ActiveAt(local) ? DownloadBytesPerSec : 0;
}

/// <summary>Bitta yo'nalish uchun (yuklash yoki yuklab olish) umumiy tezlik cheklovchi: barcha parallel oqimlar uchun bitta navbat.</summary>
public sealed class RateLimiter(Func<long> bytesPerSec, Func<long>? nowTicks = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private readonly Func<long> _now = nowTicks ?? (() => System.Diagnostics.Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly object _gate = new();
    private long _next;
    private long _lastRate = -1;

    /// <summary>Amaldagi tezlik chegarasi o'zgarganda (jadval bo'yicha yoqilganda/o'chganda yoki sozlama o'zgarganda) chaqiriladi; bayt/s, 0 — cheklanmagan. Birinchi o'lchovda chaqirilmaydi.</summary>
    public Action<long>? RateChanged { get; set; }

    /// <summary><paramref name="bytes"/> bayt uchun navbat; tezlik chegarasidan oshmaslik uchun kerak bo'lsa kutadi.</summary>
    public async Task WaitAsync(int bytes, CancellationToken ct)
    {
        long rate = bytesPerSec();
        long prev = Interlocked.Exchange(ref _lastRate, rate);
        if (prev != rate && prev >= 0) RateChanged?.Invoke(rate);
        if (rate <= 0 || bytes <= 0) { lock (_gate) _next = 0; return; }
        TimeSpan wait;
        lock (_gate)
        {
            long now = _now();
            long start = Math.Max(now, _next);
            _next = start + (long)((double)bytes / rate * TimeSpan.TicksPerSecond);
            wait = TimeSpan.FromTicks(start - now);
        }
        // uzoq kutish bo'laklarga bo'linadi: chegara o'zgarsa (masalan 0 ga qaytarilsa) navbatda turganlar darhol bo'shaydi
        while (wait > TimeSpan.Zero)
        {
            var slice = wait > MaxSlice ? MaxSlice : wait;
            await _delay(slice, ct).ConfigureAwait(false);
            wait -= slice;
            if (bytesPerSec() != rate) { lock (_gate) _next = 0; return; }
        }
    }

    private static readonly TimeSpan MaxSlice = TimeSpan.FromSeconds(1);

    public void Wait(int bytes, CancellationToken ct = default) => WaitAsync(bytes, ct).GetAwaiter().GetResult();
}

/// <summary>Butun dastur uchun tezlik cheklovlari (sozlamalar oynasidan darhol o'zgaradi).</summary>
public static class TransferLimits
{
    private static volatile LimitSettings _settings = new();
    public static LimitSettings Settings { get => _settings; set => _settings = value ?? new(); }

    /// <summary>Hozir (jadvalga ko'ra) amalda bo'lgan chegaralar, bayt/s (0 — cheklanmagan).</summary>
    public static (long Upload, long Download) EffectiveNow(DateTime? local = null)
    {
        var t = local ?? DateTime.Now;
        return (_settings.UploadAt(t), _settings.DownloadAt(t));
    }

    public static readonly RateLimiter Upload = new(() => _settings.UploadAt(DateTime.Now));
    public static readonly RateLimiter Download = new(() => _settings.DownloadAt(DateTime.Now));
}

/// <summary>Oqimdan o'qishni <see cref="RateLimiter"/> orqali sekinlashtiradi (yuklash uchun).</summary>
public sealed class ThrottledStream(Stream inner, RateLimiter limiter) : Stream
{
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = inner.Read(buffer, offset, count);
        if (n > 0) limiter.Wait(n);
        return n;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
    {
        int n = await inner.ReadAsync(buffer.AsMemory(offset, count), ct).ConfigureAwait(false);
        if (n > 0) await limiter.WaitAsync(n, ct).ConfigureAwait(false);
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        int n = await inner.ReadAsync(buffer, ct).ConfigureAwait(false);
        if (n > 0) await limiter.WaitAsync(n, ct).ConfigureAwait(false);
        return n;
    }

    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
