namespace TgDisk.Engine;

/// <summary>Faylning [offset, offset+length) oralig'ini o'qiydigan faqat o'qish oqimi (alohida FileStream bilan).</summary>
internal sealed class SubStream : Stream
{
    private readonly FileStream _fs;
    private readonly long _length;
    private long _pos;

    public SubStream(string path, long offset, long length)
    {
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, true);
        _fs.Seek(offset, SeekOrigin.Begin);
        _length = length;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _length;
    public override long Position { get => _pos; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override int Read(Span<byte> buffer)
    {
        int n = (int)Math.Min(buffer.Length, _length - _pos);
        if (n <= 0) return 0;
        int r = _fs.Read(buffer[..n]);
        _pos += r; return r;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        int n = (int)Math.Min(buffer.Length, _length - _pos);
        if (n <= 0) return 0;
        int r = await _fs.ReadAsync(buffer[..n], ct).ConfigureAwait(false);
        _pos += r; return r;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _fs.Dispose(); base.Dispose(disposing); }
}
