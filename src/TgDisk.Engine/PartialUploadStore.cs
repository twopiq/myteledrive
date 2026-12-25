using System.Text.Json;
using TgDisk.Core.Models;

namespace TgDisk.Engine;

/// <summary>
/// Tugallanmagan yuklash holati: fayl bo'laklaridan qaysilari Telegram'ga allaqachon yuborilgani. Dastur yopilsa, tarmoq uzilsa yoki
/// foydalanuvchi to'xtatsa, yuklash shu yerdan davom etadi (tayyor bo'laklar kanaldan O'CHIRILMAYDI). Shifrlangan fayllar uchun nonce prefiksi va kalit barmoq izi ham saqlanadi.
/// </summary>
public sealed record PartialUpload(Guid NodeId, int Version, string Sha256, long Size, long ChunkSize, long ChannelId, List<Chunk> Chunks,
    /// <summary>Faqat shifrlangan yuklash uchun: shu fayl versiyasining nonce prefiksi (maxfiy emas; tayyor bo'laklar bilan bir xil bo'lishi shart).</summary>
    byte[]? NoncePrefix = null,
    /// <summary>Faqat shifrlangan yuklash uchun: fayl kalitining qisqa barmoq izi (kalit almashgan bo'lsa eski bo'laklar ishlatilmaydi). Kalitning o'zi saqlanmaydi.</summary>
    string? KeyCheck = null);

public sealed class PartialUploadStore(string dir)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private string PathFor(Guid id) => Path.Combine(dir, id.ToString("N") + ".json");

    public PartialUpload? Load(Guid id)
    {
        try { return File.Exists(PathFor(id)) ? JsonSerializer.Deserialize<PartialUpload>(File.ReadAllBytes(PathFor(id)), Json) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; } // buzilgan yozuv — yo'q deb hisoblanadi (kanaldan qayta topiladi)
    }

    public void Save(PartialUpload p)
    {
        Directory.CreateDirectory(dir);
        var tmp = PathFor(p.NodeId) + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(p, Json));
        File.Move(tmp, PathFor(p.NodeId), overwrite: true);
    }

    public void Delete(Guid id) { try { File.Delete(PathFor(id)); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
