using System.Text.RegularExpressions;

namespace TgDisk.Infrastructure;

/// <summary>Jurnalga sirlar tushmasligi uchun maskalaydi: telefon, api_hash, kodlar, parollar, kalitlar.</summary>
public static partial class LogRedactor
{
    [GeneratedRegex(@"\+\d{7,15}")] private static partial Regex Phone();
    [GeneratedRegex(@"\b[0-9a-fA-F]{32}\b")] private static partial Regex Hex32();
    [GeneratedRegex(@"(?i)\b(api_hash|password|passwd|2fa|code|auth_key|file_reference|session_key|token|secret)\b(\s*[:=]\s*)(""[^""]*""|'[^']*'|\S+)")]
    private static partial Regex KeyValue();
    [GeneratedRegex(@"\b[A-Za-z0-9+/]{43}=")] private static partial Regex Base64Key();

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        text = KeyValue().Replace(text, m => $"{m.Groups[1].Value}{m.Groups[2].Value}***");
        text = Phone().Replace(text, m => m.Value[..4] + new string('*', m.Value.Length - 6) + m.Value[^2..]);
        text = Hex32().Replace(text, "***");
        text = Base64Key().Replace(text, "***");
        return text;
    }
}
