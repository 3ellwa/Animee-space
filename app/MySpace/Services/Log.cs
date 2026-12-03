namespace MySpace.Services;

/// <summary>
/// A small local log (%LOCALAPPDATA%\MySpace\logs). Never contains tokens, passwords or what you
/// watch: only app events and errors. Kept to the last 7 days.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static readonly string Folder = Path.Combine(AppServices.DataFolder, "logs");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? error = null) => Write("WARN", message, error);
    public static void Error(string message, Exception? error = null) => Write("ERROR", message, error);

    private static void Write(string level, string message, Exception? error)
    {
        var line = $"{DateTimeOffset.Now:O} {level} {message}{(error is null ? "" : $": {error.GetType().Name}: {error.Message}")}";
        // Errors are bugs: keep where they happened (the stack, and any inner exception).
        if (level == "ERROR" && error is not null) line += Environment.NewLine + "    " + error.ToString().Replace("\n", "\n    ");
        System.Diagnostics.Debug.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"{DateTime.Now:yyyy-MM-dd}.log"), line + Environment.NewLine);
            }
        }
        catch (IOException) { /* a log that can't be written must never break the app */ }
        catch (UnauthorizedAccessException) { }
    }

    public static void PruneOldFiles()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.EnumerateFiles(Folder, "*.log"))
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
