using System.Security.Cryptography;

namespace TgDisk.Core.Crypto;

/// <summary>
/// Ochiq matn oqimini (bo'lak) segmentli AES-GCM bilan shifrlab o'qiladigan oqimga aylantiradi.
/// firstSegmentIndex — butun fayl bo'yicha shu bo'lakning birinchi segment indeksi (bo'lak chegarasi segmentga tekis bo'lishi shart).
/// </summary>
public sealed class EncryptingReadStream : Stream
{
    private readonly Stream _src;
    private readonly long _plainLength;
    private readonly AesGcm _aes;
    private readonly byte[] _prefix, _fileId;
    private readonly int _version;
    private readonly long _firstSegment;
    private readonly bool _lastChunk;
    private readonly byte[] _plain = new byte[SegmentCipher.PlainSegment];
    private readonly byte[] _cipher = new byte[SegmentCipher.CipherSegment];
    private long _plainConsumed;
    private int _cipherPos, _cipherLen;
    private long _outPos;

    public EncryptingReadStream(Stream plainSource, long plainLength, byte[] fileKey, byte[] noncePrefix,
        byte[] fileId, int version, long firstSegmentIndex, bool isLastChunk)
    {
        _src = plainSource; _plainLength = plainLength; _prefix = noncePrefix; _fileId = fileId;
        _version = version; _firstSegment = firstSegmentIndex; _lastChunk = isLastChunk;
        _aes = new AesGcm(fileKey, SegmentCipher.TagSize);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => SegmentCipher.CipherLength(_plainLength);
    public override long Position { get => _outPos; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            if (_cipherPos == _cipherLen && !NextSegment()) break;
            int n = Math.Min(buffer.Length - total, _cipherLen - _cipherPos);
            _cipher.AsSpan(_cipherPos, n).CopyTo(buffer[total..]);
            _cipherPos += n; total += n; _outPos += n;
        }
        return total;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
        ValueTask.FromResult(Read(buffer.Span));

    private bool NextSegment()
    {
        long remaining = _plainLength - _plainConsumed;
        if (remaining <= 0 && !(_plainLength == 0 && _plainConsumed == 0 && _outPos == 0)) return false;
        int want = (int)Math.Min(SegmentCipher.PlainSegment, remaining);
        int got = 0;
        while (got < want)
        {
            int r = _src.Read(_plain, got, want - got);
            if (r == 0) throw new EndOfStreamException("Manba oqimi kutilganidan qisqa.");
            got += r;
        }
        long segIndex = _firstSegment + _plainConsumed / SegmentCipher.PlainSegment;
        bool isLast = _lastChunk && remaining <= SegmentCipher.PlainSegment;
        SegmentCipher.EncryptSegment(_aes, _prefix, segIndex, isLast, _fileId, _version, _plain.AsSpan(0, got), _cipher);
        _plainConsumed += got;
        _cipherPos = 0; _cipherLen = got + SegmentCipher.TagSize;
        return true;
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _aes.Dispose(); _src.Dispose(); CryptographicOperations.ZeroMemory(_plain); }
        base.Dispose(disposing);
    }
}
