using TgDisk.Engine;

namespace TgDisk.Presentation;

/// <summary>Qator: yuklash navbatidagi bitta fayl (UI jadvali uchun).</summary>
public sealed record UploadRow(Guid Id, int Position, string Name, string SizeText, string StateText, int Percent, UploadItemState State);

/// <summary>Yuklash navbatini boshqarish oynasi uchun model (UI'dan mustaqil, testlanadi).</summary>
public sealed class UploadQueueViewModel(DriveEngine engine)
{
    public bool QueuePaused => engine.QueuePaused;

    public IReadOnlyList<UploadRow> Rows()
    {
        var items = engine.GetUploadQueue();
        var rows = new List<UploadRow>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            string state = it.State switch
            {
                UploadItemState.Uploading => engine.QueuePaused ? Strings.UqStatePaused : Strings.UqStateUploading,
                UploadItemState.Paused => Strings.UqStatePaused,
                _ => engine.QueuePaused ? Strings.UqStatePaused : Strings.UqStateWaiting,
            };
            rows.Add(new UploadRow(it.Id, i + 1, it.Name, FileManagerViewModel.FormatSize(it.Size), state,
                (int)Math.Floor(it.Fraction * 100), it.State));
        }
        return rows;
    }

    public string Summary()
    {
        int n = engine.GetUploadQueue().Count;
        if (n == 0) return Strings.UqEmpty;
        return engine.QueuePaused ? Strings.UqPausedSummary(n) : Strings.UqSummary(n);
    }

    public void PauseAll() => engine.PauseQueue();
    public void ResumeAll() => engine.ResumeQueue();
    public void Pause(IEnumerable<Guid> ids) { foreach (var id in ids) engine.PauseUpload(id); }
    public void Resume(IEnumerable<Guid> ids) { foreach (var id in ids) engine.ResumeUpload(id); }
    public void Remove(IEnumerable<Guid> ids) { foreach (var id in ids.ToList()) engine.CancelUpload(id); }

    /// <summary>Tanlanganlarni navbatda bir o'rin yuqoriga/pastga suradi (tanlangan guruh tartibini saqlaydi).</summary>
    public void Move(IReadOnlyCollection<Guid> ids, int delta)
    {
        var order = engine.GetUploadQueue().Select(i => i.Id).ToList();
        var sel = order.Where(ids.Contains).ToList();
        if (delta > 0) sel.Reverse(); // pastga suriladiganda oxirgisidan boshlaymiz
        foreach (var id in sel) engine.MoveUpload(id, delta);
    }

    public void MoveToFront(IReadOnlyCollection<Guid> ids)
    {
        var order = engine.GetUploadQueue().Select(i => i.Id).Where(ids.Contains).ToList();
        order.Reverse(); // oxirgisini birinchi olib chiqamiz — natijada tanlangan tartib saqlanadi
        foreach (var id in order) engine.MoveUploadToFront(id);
    }
}
