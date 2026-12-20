using System.Collections.Concurrent;

namespace TgDisk.Mount;

/// <summary>Cleanup'dan keyin yuklashni kechiktiradi (debounce): tez-tez saqlanadigan fayllar bir marta yuklanadi.</summary>
public sealed class FlushScheduler(TimeSpan delay, Func<Guid, Task> flush, Action<Guid, Exception>? onError = null) : IDisposable
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _timers = new();
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    public void Schedule(Guid id)
    {
        var cts = new CancellationTokenSource();
        if (_timers.TryGetValue(id, out var old)) { old.Cancel(); }
        _timers[id] = cts;
        _running[id] = Task.Run(async () =>
        {
            try { if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (!_timers.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(id, cts))) return;
            try { await flush(id).ConfigureAwait(false); }
            catch (OperationCanceledException) { } // chiqish: fayl outbox'da qoladi
            catch (Exception e) { onError?.Invoke(id, e); }
        });
    }

    /// <summary>Kutayotgan hamma narsani darhol yuboradi (chiqishda, xavfsiz uzishda).</summary>
    public async Task FlushAllAsync()
    {
        foreach (var kv in _timers.ToArray())
        {
            if (!_timers.TryRemove(kv)) continue;
            kv.Value.Cancel();
            try { await flush(kv.Key).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception e) { onError?.Invoke(kv.Key, e); }
        }
        await Task.WhenAll(_running.Values.ToArray()).ConfigureAwait(false);
    }

    public int Pending => _timers.Count;
    public void Dispose() { foreach (var c in _timers.Values) c.Cancel(); }
}
