using System.Text.RegularExpressions;

namespace TgDisk.Engine;

/// <summary>Sinxronlanmaydigan fayl nomlari (glob: * va ?, katta-kichik harf farqsiz). Faqat fayl nomiga qo'llanadi, yo'lga emas.</summary>
public sealed class ExcludeMatcher
{
    private readonly Regex[] _rx;

    public ExcludeMatcher(IEnumerable<string>? patterns) =>
        _rx = (patterns ?? []).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0)
            .Select(p => new Regex("^" + Regex.Escape(p).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)).ToArray();

    public bool IsExcluded(string fileName) => _rx.Length > 0 && _rx.Any(r => r.IsMatch(fileName));
}
