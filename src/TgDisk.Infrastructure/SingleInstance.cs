using System.Security.Cryptography;
using System.Text;

namespace TgDisk.Infrastructure;

/// <summary>Bitta ma'lumotlar papkasi uchun bitta nusxa (Mutex nomi papka yo'lidan hosil qilinadi).</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    public bool IsFirst { get; }

    public SingleInstance(string dataDir)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToLowerInvariant())))[..16];
        _mutex = new Mutex(true, $"Global\\TgDisk-{hash}", out bool created);
        IsFirst = created;
    }

    public void Dispose()
    {
        if (IsFirst) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex.Dispose();
    }
}
