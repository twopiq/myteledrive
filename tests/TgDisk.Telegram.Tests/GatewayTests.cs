using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using TgDisk.Telegram;

namespace TgDisk.Telegram.Tests;

public class FloodPolicyTests
{
    [Fact]
    public async Task FloodWait_IsWaitedNotSkipped_ThenSucceeds()
    {
        var waits = new List<TimeSpan>();
        var p = new FloodPolicy((t, _) => { waits.Add(t); return Task.CompletedTask; });
        int calls = 0;
        var r = await p.ExecuteAsync(() => ++calls < 3 ? throw new TelegramFloodException(30) : Task.FromResult(42), default);
        Assert.Equal(42, r);
        Assert.Equal(2, waits.Count);
        Assert.All(waits, w => Assert.InRange(w.TotalSeconds, 31, 34));
    }

    [Fact]
    public async Task FloodWait_LongerThanLimit_FailsFastWithoutWaiting()
    {
        var waits = new List<TimeSpan>();
        var p = new FloodPolicy((t, _) => { waits.Add(t); return Task.CompletedTask; });
        var ex = await Assert.ThrowsAsync<TelegramFloodException>(() =>
            p.ExecuteAsync<int>(() => throw new TelegramFloodException(348), TimeSpan.FromSeconds(60), default));
        Assert.Equal(348, ex.Seconds);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task FloodWait_WithinLimit_IsStillWaited()
    {
        var waits = new List<TimeSpan>();
        var p = new FloodPolicy((t, _) => { waits.Add(t); return Task.CompletedTask; });
        int calls = 0;
        var r = await p.ExecuteAsync(() => ++calls < 2 ? throw new TelegramFloodException(20) : Task.FromResult(7), TimeSpan.FromSeconds(60), default);
        Assert.Equal(7, r);
        Assert.Single(waits);
    }

    [Fact]
    public async Task Transient_BacksOffExponentially_ThenGivesUp()
    {
        var waits = new List<TimeSpan>();
        var p = new FloodPolicy((t, _) => { waits.Add(t); return Task.CompletedTask; }, maxTransientAttempts: 4);
        await Assert.ThrowsAsync<TelegramTransientException>(() =>
            p.ExecuteAsync<int>(() => throw new TelegramTransientException("x"), default));
        Assert.Equal(3, waits.Count);
        Assert.True(waits[1] > waits[0] && waits[2] > waits[1]);
    }

    [Fact]
    public async Task OtherExceptions_PropagateImmediately()
    {
        var p = new FloodPolicy((_, _) => Task.CompletedTask);
        await Assert.ThrowsAsync<InvalidOperationException>(() => p.ExecuteAsync<int>(() => throw new InvalidOperationException(), default));
    }

    [Fact]
    public async Task Cancellation_StopsWaiting()
    {
        using var cts = new CancellationTokenSource();
        var p = new FloodPolicy(async (t, c) => { cts.Cancel(); await Task.Delay(t, c); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            p.ExecuteAsync<int>(() => throw new TelegramFloodException(5), cts.Token));
    }
}

public class FakeGatewayTests
{
    private static async Task<(FakeTelegramGateway g, ChannelRef ch)> Ready()
    {
        var g = new FakeTelegramGateway();
        await g.BeginLoginAsync("+998901234567", default);
        await g.SubmitLoginAsync("12345", default);
        return (g, await g.EnsureChannelAsync("TgDisk", default));
    }

    [Fact]
    public async Task Login_Code_Then_2Fa()
    {
        var g = new FakeTelegramGateway { Password2Fa = "pw" };
        Assert.Equal(AuthState.NeedCode, await g.BeginLoginAsync("+1", default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => g.SubmitLoginAsync("00000", default));
        Assert.Equal(AuthState.NeedPassword, await g.SubmitLoginAsync("12345", default));
        Assert.Equal(AuthState.LoggedIn, await g.SubmitLoginAsync("pw", default));
    }

    [Fact]
    public async Task ExistingSession_LogsInImmediately() =>
        Assert.Equal(AuthState.LoggedIn, await new FakeTelegramGateway { SessionExists = true }.BeginLoginAsync("+1", default));

    [Fact]
    public async Task EnsureChannel_IsIdempotent()
    {
        var (g, ch) = await Ready();
        Assert.Equal(ch, await g.EnsureChannelAsync("TgDisk", default));
    }

    [Fact]
    public async Task UploadThenReadAlignedBlocks_ReproducesFile()
    {
        var (g, ch) = await Ready();
        var data = RandomNumberGenerator.GetBytes(2 * 1024 * 1024 + 321);
        var up = await g.UploadStreamAsync(ch, new MemoryStream(data), null, "f.bin", "{}", null, default);
        var back = new byte[data.Length];
        for (long off = 0; off < data.Length; off += 1024 * 1024)
        {
            int want = (int)Math.Min(1024 * 1024, data.Length - off);
            Assert.Equal(want, await g.ReadBlockAsync(up.Location, off, back.AsMemory((int)off, want), default));
        }
        Assert.Equal(data, back);
    }

    [Fact]
    public async Task UnalignedRead_IsRejected()
    {
        var (g, ch) = await Ready();
        var up = await g.UploadStreamAsync(ch, new MemoryStream(new byte[100]), 100, "f", "", null, default);
        await Assert.ThrowsAsync<ArgumentException>(() => g.ReadBlockAsync(up.Location, 4096, new byte[10], default));
    }

    [Fact]
    public async Task ExpiredFileReference_IsRefreshedTransparently()
    {
        var (g, ch) = await Ready();
        var up = await g.UploadStreamAsync(ch, new MemoryStream([1, 2, 3]), 3, "f", "", null, default);
        g.ExpireFileReferences();
        var buf = new byte[3];
        Assert.Equal(3, await g.ReadBlockAsync(up.Location, 0, buf, default));
        Assert.Equal([1, 2, 3], buf);
        Assert.Equal(1, g.FileRefRefreshes);
    }

    [Fact]
    public async Task History_FiltersByMinId_DeleteAndPin()
    {
        var (g, ch) = await Ready();
        var ids = new List<int>();
        for (int i = 0; i < 4; i++)
            ids.Add((await g.UploadStreamAsync(ch, new MemoryStream([1]), 1, $"f{i}", $"c{i}", null, default)).MessageId);
        var after = new List<ChannelMessage>();
        await foreach (var m in g.ReadHistoryAsync(ch, ids[1], default)) after.Add(m);
        Assert.Equal(ids.Skip(2), after.Select(m => m.Id));
        Assert.Equal("c2", after[0].Caption);

        await g.DeleteMessagesAsync(ch, [ids[3]], default);
        await g.PinAsync(ch, ids[0], default);
        var left = new List<int>();
        await foreach (var m in g.ReadHistoryAsync(ch, 0, default)) left.Add(m.Id);
        Assert.Equal(ids.Take(3), left);
        Assert.Equal(ids[0], g.PinnedMessage(ch));
    }

    [Fact]
    public async Task FreeAccountLimit_IsEnforced()
    {
        var (g, ch) = await Ready();
        var big = new LengthOnlyStream(2_097_152_001L);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            g.UploadStreamAsync(ch, big, null, "big", "", null, default));
    }

    [Fact]
    public async Task InjectedFlood_IsHandledByPolicy()
    {
        var (g, ch) = await Ready();
        g.FloodNext = 2; g.FloodSeconds = 7;
        var waits = new List<TimeSpan>();
        var p = new FloodPolicy((t, _) => { waits.Add(t); return Task.CompletedTask; });
        var up = await p.ExecuteAsync(() => g.UploadStreamAsync(ch, new MemoryStream([9]), 1, "f", "", null, default), default);
        Assert.Equal(2, waits.Count);
        Assert.NotNull(up);
    }

    [Fact]
    public async Task EncryptedUpload_TamperedOnServer_IsDetectedOnRead()
    {
        var (g, ch) = await Ready();
        var key = RandomNumberGenerator.GetBytes(32); byte[] prefix = [1, 2, 3, 4], fid = [7];
        var plain = RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment + 500);
        using var enc = new MemoryStream();
        SegmentCipher.EncryptStream(key, prefix, fid, 1, new MemoryStream(plain), enc);
        var up = await g.UploadStreamAsync(ch, new MemoryStream(enc.ToArray()), enc.Length, "a8f3.bin", "", null, default);

        g.Corrupt(ch, up.MessageId, 2000);
        var cipher = new byte[enc.Length];
        for (long off = 0; off < cipher.Length; off += FakeTelegramGateway.Block)
            await g.ReadBlockAsync(up.Location, off, cipher.AsMemory((int)off, (int)Math.Min(FakeTelegramGateway.Block, cipher.Length - off)), default);
        Assert.ThrowsAny<CryptographicException>(() =>
            SegmentCipher.DecryptStream(key, prefix, fid, 1, new MemoryStream(cipher), new MemoryStream()));
    }

    private sealed class LengthOnlyStream(long length) : Stream
    {
        private long _pos;
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) { int n = (int)Math.Min(c, length - _pos); _pos += n; return n; }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }
}
