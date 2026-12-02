namespace MySpace.Services;

/// <summary>Runs work on the UI thread (events from sync arrive on background threads).</summary>
public static class Ui
{
    public static void Post(Action action)
    {
        var queue = App.MainWindow?.DispatcherQueue;
        if (queue is null) return;
        if (queue.HasThreadAccess) action();
        else queue.TryEnqueue(() => action());
    }

    /// <summary>"just now", "5 min ago", "3 h ago", or a date.</summary>
    public static string Ago(DateTimeOffset when)
    {
        var span = DateTimeOffset.Now - when;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        return when.ToLocalTime().ToString("d MMM yyyy");
    }
}
