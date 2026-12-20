namespace TgDisk.Engine;

public enum UploadPhase { Hashing, Uploading }

/// <summary>Joriy yuklash holati. <see cref="Done"/>/<see cref="Total"/> — joriy fayl, <see cref="QueuedFiles"/>/<see cref="QueuedBytes"/> — navbatdagi boshqa fayllar.</summary>
public sealed record UploadProgressInfo(string Name, UploadPhase Phase, long Done, long Total, double BytesPerSecond,
    TimeSpan? Eta, int QueuedFiles, long QueuedBytes)
{
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);
}

/// <summary>
/// Yuklash tezligi va qolgan vaqtni hisoblaydi (so'nggi ~10 soniya bo'yicha siljuvchi oyna). Oqimdan-xavfsiz.
/// Vaqt <see cref="TimeProvider"/> orqali — testlarda boshqariladi.
/// </summary>
public sealed class UploadProgressTracker(TimeProvider? clock = null)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Queue<(long Ts, long Bytes)> _samples = new();
    private string? _name; private UploadPhase _phase; private long _done, _total, _hashed; private int _queuedFiles; private long _queuedBytes;

    public void Begin(string name, long total, int queuedFiles, long queuedBytes)
    {
        lock (_gate)
        {
            _name = name; _total = total; _done = 0; _hashed = 0; _phase = UploadPhase.Hashing;
            _queuedFiles = queuedFiles; _queuedBytes = queuedBytes; _samples.Clear();
        }
    }

    /// <summary>SHA-256 hisoblash bosqichi (tezlik/ETA ko'rsatilmaydi — u diskdan o'qish tezligi).</summary>
    public void ReportHashed(long bytes) { lock (_gate) { _hashed = bytes; } }

    public void StartUploading() { lock (_gate) { _phase = UploadPhase.Uploading; _done = 0; _samples.Clear(); Sample(); } }

    /// <summary>Jami yuborilgan bayt (shu fayl bo'yicha). Kamayishi mumkin emas (qayta urinishda eski qiymat saqlanadi).</summary>
    public void ReportUploaded(long done)
    {
        lock (_gate) { if (done > _done) { _done = Math.Min(done, _total); Sample(); } }
    }

    public void End() { lock (_gate) { _name = null; _samples.Clear(); } }

    private void Sample()
    {
        long now = _clock.GetTimestamp();
        _samples.Enqueue((now, _done));
        while (_samples.Count > 1 && _clock.GetElapsedTime(_samples.Peek().Ts, now) > Window) _samples.Dequeue();
    }

    public UploadProgressInfo? Snapshot()
    {
        lock (_gate)
        {
            if (_name is null) return null;
            if (_phase == UploadPhase.Hashing)
                return new(_name, UploadPhase.Hashing, _hashed, _total, 0, null, _queuedFiles, _queuedBytes);
            double speed = 0;
            if (_samples.Count >= 2)
            {
                var first = _samples.Peek(); var last = _samples.Last();
                double secs = _clock.GetElapsedTime(first.Ts, last.Ts).TotalSeconds;
                if (secs > 0.5) speed = (last.Bytes - first.Bytes) / secs;
            }
            TimeSpan? eta = null;
            if (speed > 1) eta = TimeSpan.FromSeconds((_total - _done + _queuedBytes) / speed);
            return new(_name, UploadPhase.Uploading, _done, _total, speed, eta, _queuedFiles, _queuedBytes);
        }
    }
}
