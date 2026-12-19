using System.Text.Json;
using System.Text.Json.Serialization;

namespace TgDisk.Engine;

/// <summary>Har bir fayl xabarining o'z-o'zini tavsiflovchi sarlavhasi (caption ≤ 1024 belgi): indeksni noldan tiklash uchun.</summary>
public sealed record CaptionHeader(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("app")] string App,
    [property: JsonPropertyName("fid")] string Fid,
    [property: JsonPropertyName("ver")] int Ver,
    [property: JsonPropertyName("part")] int Part,
    [property: JsonPropertyName("parts")] int Parts,
    [property: JsonPropertyName("off")] long Off,
    [property: JsonPropertyName("len")] long Len,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("enc")] int Enc,
    [property: JsonPropertyName("name")] string? Name)
{
    public const int MaxCaption = 1024;
    public const string AppId = "tgdisk";

    public string ToCaption()
    {
        var s = JsonSerializer.Serialize(this);
        if (s.Length <= MaxCaption) return s;
        // nom juda uzun bo'lsa qisqartiramiz (haqiqiy nom indeksda ham bor)
        var shortName = Name is null ? null : Name[..Math.Max(0, Name.Length - (s.Length - MaxCaption) - 1)];
        return JsonSerializer.Serialize(this with { Name = shortName });
    }

    public static CaptionHeader? TryParse(string? caption)
    {
        if (string.IsNullOrEmpty(caption) || caption[0] != '{') return null;
        try
        {
            var h = JsonSerializer.Deserialize<CaptionHeader>(caption);
            return h is { App: AppId } ? h : null;
        }
        catch (JsonException) { return null; }
    }
}
