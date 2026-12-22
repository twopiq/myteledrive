namespace TgDisk.Engine;

public enum IntegrityProblemKind { MissingChunks, SizeMismatch }

/// <summary>Yaxlitlik tekshiruvida topilgan bitta muammo.</summary>
public sealed record IntegrityProblem(Guid NodeId, string Path, IntegrityProblemKind Kind, string Detail);

/// <summary>"Disk holatini tekshirish" natijasi: nechta fayl tekshirildi va qaysilarida muammo bor (hech narsa o'zgartirilmaydi).</summary>
public sealed record IntegrityReport(int FilesChecked, int ChunksChecked, IReadOnlyList<IntegrityProblem> Problems)
{
    public bool IsHealthy => Problems.Count == 0;
}
