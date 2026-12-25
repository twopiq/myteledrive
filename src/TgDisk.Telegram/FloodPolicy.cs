namespace TgDisk.Telegram;

/// <summary>FLOOD_WAIT'ni hech qachon aylanib o'tmaydi: kutadi. Vaqtinchalik xatolarda eksponensial backoff + jitter.</summary>
public sealed class FloodPolicy(Func<TimeSpan, CancellationToken, Task>? delay = null, int maxTransientAttempts = 8,
    Action<string>? log = null)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public Task<T> ExecuteAsync<T>(Func<Task<T>> op, CancellationToken ct) => ExecuteAsync(op, null, ct);

    /// <param name="maxFloodWait">null — hech qachon rad etmaydi (har qanday FLOOD_WAIT'ni kutadi). Berilsa va FLOOD_WAIT shundan uzun bo'lsa —
    /// kutmasdan istisnoni chaqiruvchiga qaytaradi (masalan, foydalanuvchi o'qiyotgan fayl daqiqalab qotib qolmasligi uchun).</param>
    public async Task<T> ExecuteAsync<T>(Func<Task<T>> op, TimeSpan? maxFloodWait, CancellationToken ct)
    {
        int transient = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return await op().ConfigureAwait(false); }
            catch (TelegramFloodException f) when (maxFloodWait is null || f.Seconds <= maxFloodWait.Value.TotalSeconds)
            {
                var wait = TimeSpan.FromSeconds(f.Seconds + Random.Shared.Next(1, 5));
                log?.Invoke($"FLOOD_WAIT {wait.TotalSeconds:0}s ({f.Operation ?? "?"})");
                using (FloodWatch.Begin(f.Operation ?? "?", wait)) await _delay(wait, ct).ConfigureAwait(false);
            }
            catch (TelegramTransientException) when (++transient < maxTransientAttempts)
            {
                var backoff = Math.Min(300, Math.Pow(2, transient)) + Random.Shared.NextDouble();
                log?.Invoke($"Vaqtinchalik xato, {backoff:0.0}s dan keyin qayta urinish ({transient})");
                await _delay(TimeSpan.FromSeconds(backoff), ct).ConfigureAwait(false);
            }
        }
    }

    public Task ExecuteAsync(Func<Task> op, CancellationToken ct) =>
        ExecuteAsync<int>(async () => { await op().ConfigureAwait(false); return 0; }, ct);
}
