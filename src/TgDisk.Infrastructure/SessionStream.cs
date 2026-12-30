namespace TgDisk.Infrastructure;

/// <summary>
/// WTelegramClient sessiya ombori: baytlar vault ichida (base64) saqlanadi, diskka ochiq holda yozilmaydi.
/// Har bir yozuv/flush vault'ga saqlanadi.
/// </summary>
public sealed class SessionStream : Stream
{
    private readonly ISecretVault _vault;
    private readonly string _key;
    private readonly MemoryStream _ms;

    public SessionStream(ISecretVault vault, string key)
    {
        _vault = vault; _key = key;
        var b64 = vault.Get(key);
        // MemoryStream(byte[]) KENGAYMAYDI: sessiya o'sganda (yangi DC kaliti) Write NotSupportedException berardi — shuning uchun bo'sh oqimga yozamiz
        _ms = new MemoryStream();
        if (b64 is not null) { var bytes = Convert.FromBase64String(b64); _ms.Write(bytes, 0, bytes.Length); _ms.Position = 0; }
    }

    private bool _dirty;
    private void Persist() { _vault.Set(_key, Convert.ToBase64String(_ms.ToArray())); _dirty = false; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => true;
    public override long Length => _ms.Length;
    public override long Position { get => _ms.Position; set => _ms.Position = value; }
    public override int Read(byte[] buffer, int offset, int count) => _ms.Read(buffer, offset, count);
    public override long Seek(long offset, SeekOrigin origin) => _ms.Seek(offset, origin);
    // WTelegramClient sessiyani shunday yozadi: Position=0 → Write(hammasi) → SetLength(uzunlik). Write'dan keyin darhol saqlasak,
    // jarayon shu orada o'chirilganda yangi ma'lumot + eski dum aralashgan BUZUQ sessiya saqlanib qoladi (qayta kirish talab qilinadi).
    // Shuning uchun faqat ketma-ketlik oxirida (SetLength / Flush / Dispose) vault'ga yozamiz.
    public override void SetLength(long value) { _ms.SetLength(value); Persist(); }
    public override void Write(byte[] buffer, int offset, int count) { _ms.Write(buffer, offset, count); _dirty = true; }
    public override void Flush() { if (_dirty) Persist(); }
    protected override void Dispose(bool disposing) { if (disposing && _dirty) Persist(); base.Dispose(disposing); }
}
