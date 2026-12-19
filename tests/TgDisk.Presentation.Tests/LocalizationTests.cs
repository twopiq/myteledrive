using System.Reflection;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class LocalizationTests
{
    [Fact]
    public void EveryStringProperty_IsTranslated_AndDiffersBetweenLanguages()
    {
        var props = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType == typeof(string) && p.Name != "Language").ToList();
        Assert.True(props.Count > 40);
        foreach (var p in props)
        {
            string Get(string l) { using var _ = Strings.Override(l); return (string)p.GetValue(null)!; }
            string uz = Get("uz"), en = Get("en"), ru = Get("ru");
            Assert.False(string.IsNullOrWhiteSpace(uz) || string.IsNullOrWhiteSpace(en) || string.IsNullOrWhiteSpace(ru), p.Name);
            Assert.NotEqual(uz, en); Assert.NotEqual(uz, ru); Assert.NotEqual(en, ru);
        }
    }

    [Fact]
    public void Override_AffectsOnlyScope_AndTrayFollowsLanguage()
    {
        Assert.Equal("Chiqish", TrayMenuModel.Build(AppState.Mounted, 0).Last().Text);
        using (Strings.Override("en"))
        {
            Assert.Equal("Quit", TrayMenuModel.Build(AppState.Mounted, 0).Last().Text);
            Assert.Contains("Drive mounted", TrayMenuModel.Tooltip(AppState.Mounted, 0));
        }
        using (Strings.Override("ru")) Assert.Equal("Выход", TrayMenuModel.Build(AppState.Mounted, 0).Last().Text);
        Assert.Equal("Chiqish", TrayMenuModel.Build(AppState.Mounted, 0).Last().Text);
    }

    [Fact]
    public void FormatStrings_KeepPlaceholders_InAllLanguages()
    {
        foreach (var l in Strings.Supported)
        {
            using var _ = Strings.Override(l);
            Assert.Contains("42", string.Format(Strings.FloodWait, 42));
            Assert.Contains("3", Strings.Uploading(3));
            Assert.Contains("2", Strings.PendingUploadsLeft(2));
        }
        Assert.Equal("uz", Strings.Normalize("xx"));
    }
}
