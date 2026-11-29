using System.Windows.Threading;

namespace Watch.Desktop;

internal sealed partial class WatchApp
{
    private QuickSources quickSources = null!;
    private QuickPicker? picker;
    private QuickToolbar? quickToolbar;
    private CancellationTokenSource? selectionCancellation;
    private volatile bool draggingSelection;

    public async Task SelectQuick()
    {
        if (exiting || locked || selecting || picker is not null || quickToolbar is not null) return;
        using var cancellation = new CancellationTokenSource();
        selectionCancellation = cancellation;
        try
        {
            draggingSelection = true;
            island?.Hide();
            picker = new QuickPicker();
            var picked = await picker.Pick(isolated);
            picker = null;
            draggingSelection = false;
            if (picked is null || exiting) return;

            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            quickToolbar = new QuickToolbar(this, picked, request => StartQuickWatch(picked, request, cancellation.Token));
            quickToolbar.Closed += (_, _) =>
            {
                cancellation.Cancel();
                closed.TrySetResult();
            };
            quickToolbar.Show();
            await closed.Task;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!exiting) MessageBox.Show("Windows could not open the selection tools.", "WATCH",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            picker = null;
            quickToolbar = null;
            selectionCancellation = null;
            draggingSelection = false;
            island?.ApplyVisibility();
        }
    }

    private async Task StartQuickWatch(PickedArea picked, QuickRequest request, CancellationToken token)
    {
        var source = await quickSources.SourceFor(picked, request, token);
        var target = DesktopTargets.Describe(picked.Window);
        var name = source.Kind == SourceKind.Folder ? new DirectoryInfo(source.Target).Name : DesktopTargets.Label(target);
        if (string.IsNullOrWhiteSpace(name)) name = "Selected content";
        var preferences = NotificationPreferences;
        var external = preferences.PhoneAlerts ? preferences.Enabled & (Channel.Ntfy | Channel.Telegram) : Channel.None;
        var channels = (preferences.Enabled & (Channel.Island | Channel.Windows | Channel.Sound)) | external;
        var interval = source.Kind == SourceKind.Folder ? 6 : request.Cadence;
        var config = new WatchConfig(Guid.NewGuid(), SourceSafety.Clip(name, 100), source, request.Rule,
            IntervalSeconds: interval, Channels: channels, CooldownSeconds: request.Intent == QuickIntent.Meaningful ? 18 : 0,
            Created: DateTimeOffset.UtcNow).Validate();
        Observation? baseline = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(1800));
        try { baseline = await Scheduler.Test(config, timeout.Token); }
        catch (Exception) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        Store.Save(config, baseline);
        Refresh(true);
        island?.Started(config.Name);
    }

    public void StopWatch(Guid? id)
    {
        Store.Stop(id);
        foreach (var entry in Entries.Where(entry => id is null || entry.Config.Id == id)) Scheduler.Cancel(entry.Config.Id);
        island?.Discard(id);
        Refresh(true);
    }

    public bool CanOpen(WatchEntry entry) =>
        Dashboard.CanOpen(entry.Config.Source.Kind) || QuickSources.Read(entry.Config.Source)?.Window is not null;

    private bool OpenSelected(WatchEntry entry)
    {
        var selection = QuickSources.Read(entry.Config.Source);
        if (selection?.Window is not { } target) return false;
        if (target.Kind == TargetKind.Browser && selection.BrowserUrl is { } page)
        {
            var original = DesktopTargets.Resolve(target, DesktopTargets.Windows());
            if (original is null || !string.Equals(original.Title.Trim(), target.Title, StringComparison.Ordinal))
            {
                OpenSource(page, SourceKind.Website);
                return true;
            }
        }
        if (DesktopTargets.Open(target)) return true;
        if (selection.BrowserUrl is { } url) { OpenSource(url, SourceKind.Website); return true; }
        MessageBox.Show("The original window is unavailable.", "WATCH", MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    private void CancelQuickSelection()
    {
        selectionCancellation?.Cancel();
        picker?.Cancel();
        quickToolbar?.Close();
    }
}

