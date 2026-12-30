using TgDisk.Engine;

namespace TgDisk.Presentation;

public sealed record TrashRow(Guid Id, string Name, string SizeText, string DeletedText, string ExpiresText, int Versions);
public sealed record VersionRow(int Version, string SizeText, string DateText);

/// <summary>Savat va fayl versiyalari oynalari uchun model (UI'dan mustaqil, testlanadi).</summary>
public sealed class TrashViewModel(DriveEngine engine)
{
    public IReadOnlyList<TrashRow> Rows() => [.. engine.GetTrash().Select(t => new TrashRow(t.Id, t.Name,
        FileManagerViewModel.FormatSize(t.Size), t.DeletedAt?.ToLocalTime().ToString("g") ?? "", t.ExpiresAt?.ToLocalTime().ToString("d") ?? "—", t.Versions))];

    public string Summary() => engine.GetTrash() is { Count: > 0 } l ? Strings.TrashSummary(l.Count) : Strings.TrashEmpty;

    public void Restore(IEnumerable<Guid> ids) { foreach (var id in ids.ToList()) engine.RestoreFromTrash(id); }
    public async Task DeleteForeverAsync(IEnumerable<Guid> ids) { foreach (var id in ids.ToList()) await engine.DeleteForeverAsync(id).ConfigureAwait(false); }
    public Task<int> EmptyAsync() => engine.EmptyTrashAsync();
}

public sealed class VersionsViewModel(DriveEngine engine, Guid fileId)
{
    public IReadOnlyList<VersionRow> Rows() => [.. engine.GetVersions(fileId).Select(v => new VersionRow(v.Version,
        FileManagerViewModel.FormatSize(v.Size), v.At?.ToLocalTime().ToString("g") ?? "—"))];

    public void Restore(int version) => engine.RestoreVersion(fileId, version);
}
