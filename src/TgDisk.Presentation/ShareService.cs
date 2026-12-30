using TgDisk.Core.Models;
using TgDisk.Engine;

namespace TgDisk.Presentation;

public enum ShareResult { Ok, NotFile, Encrypted, NotUploaded, ServerOff }

/// <summary>Ulashish havolalari: yaratish/bekor qilish/ro'yxat. Shifrlangan va hali Telegram'ga yuklanmagan fayl ulashilmaydi.</summary>
public sealed class ShareService(DriveEngine engine, ShareStore store, ShareServer? server)
{
    public bool ServerOn => server is not null;
    public bool Lan => server?.LanActive ?? false;
    public IReadOnlyList<ShareLink> Links => store.Active();
    public string UrlOf(ShareLink l) => server?.UrlFor(l) ?? "";

    public (ShareResult Result, ShareLink? Link) Create(Guid fileId, int hours, int maxDownloads)
    {
        if (server is null) return (ShareResult.ServerOff, null);
        var n = engine.Get(fileId);
        if (n is null || n.Kind != NodeKind.File || n.Deleted) return (ShareResult.NotFile, null);
        if (n.Current is null) return (ShareResult.NotUploaded, null);
        if (n.Current.Encrypted) return (ShareResult.Encrypted, null);
        return (ShareResult.Ok, store.Create(n.Id, n.Name, hours, maxDownloads));
    }

    public bool Revoke(string token) => store.Revoke(token);
}
