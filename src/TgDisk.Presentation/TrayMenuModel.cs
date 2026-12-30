namespace TgDisk.Presentation;

public enum TrayAction { OpenWindow, OpenDrive, SyncNow, UploadQueue, Quit }

public sealed record TrayItem(TrayAction Action, string Text, bool Enabled);

/// <summary>Tray menyusining holatga bog'liq mazmuni (UI'dan mustaqil, testlanadi).</summary>
public static class TrayMenuModel
{
    public static IReadOnlyList<TrayItem> Build(AppState state, int pendingUploads) =>
    [
        new(TrayAction.OpenWindow, Strings.TrayOpen, true),
        new(TrayAction.OpenDrive, Strings.TrayOpenDrive, state == AppState.Mounted),
        new(TrayAction.SyncNow, pendingUploads > 0 ? $"{Strings.TraySync} ({pendingUploads})" : Strings.TraySync,
            state == AppState.Mounted),
        new(TrayAction.UploadQueue, Strings.TrayQueueN(pendingUploads), state == AppState.Mounted),
        new(TrayAction.Quit, Strings.TrayQuit, state != AppState.Stopping),
    ];

    public static string Tooltip(AppState state, int pendingUploads, string? progress = null)
    {
        var s = state switch
        {
            AppState.Starting => Strings.StateStarting, AppState.NeedsUnlock => Strings.StateNeedsUnlock,
            AppState.NeedsLogin => Strings.StateNeedsLogin, AppState.NeedsWinFsp => Strings.StateNeedsWinFsp,
            AppState.Connecting => Strings.StateConnecting, AppState.Mounted => Strings.StateMounted,
            AppState.Stopping => Strings.StateStopping, AppState.Stopped => Strings.StateStopped, _ => Strings.StateError,
        };
        var text = pendingUploads > 0 ? $"TgDisk — {s} ({(progress is null ? Strings.Uploading(pendingUploads) : $"{pendingUploads}: {progress}")})" : $"TgDisk — {s}";
        return text.Length <= 63 ? text : text[..63]; // NotifyIcon.Text chegarasi
    }
}
