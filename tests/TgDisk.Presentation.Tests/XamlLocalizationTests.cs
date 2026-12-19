using System.Reflection;
using System.Text.RegularExpressions;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

/// <summary>XAML'da qattiq yozilgan matn qolmasligini va barcha Strings havolalari mavjudligini kafolatlaydi.</summary>
public class XamlLocalizationTests
{
    private static IEnumerable<string> XamlFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TgDisk.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Directory.GetFiles(Path.Combine(dir!.FullName, "src", "TgDisk.App"), "*.xaml");
    }

    [Fact]
    public void NoHardcodedUserVisibleText_InXaml()
    {
        var allowed = new HashSet<string> { "TgDisk", "api_id", "api_hash", "" };
        var bad = new List<string>();
        foreach (var f in XamlFiles())
            foreach (Match m in Regex.Matches(File.ReadAllText(f), "\\b(Text|Content|Title|Header|ToolTip)=\"([^\"]*)\""))
            {
                var v = m.Groups[2].Value;
                if (v.StartsWith('{') || allowed.Contains(v)) continue;
                bad.Add($"{Path.GetFileName(f)}: {m.Value}");
            }
        Assert.Empty(bad);
    }

    [Fact]
    public void EveryStaticReference_ResolvesToStringsProperty()
    {
        var props = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => p.Name).ToHashSet();
        int refs = 0;
        foreach (var f in XamlFiles())
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{x:Static p:Strings\.(\w+)\}"))
            {
                refs++;
                Assert.True(props.Contains(m.Groups[1].Value), $"{Path.GetFileName(f)}: {m.Groups[1].Value}");
            }
        Assert.True(refs > 40);
    }
}
