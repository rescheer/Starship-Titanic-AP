namespace StarshipTitanicAp;

/// <summary>Copies the debug window's Log tab to a file in a <c>logs</c> folder next to the client: one file per
/// session, keeping only the newest <see cref="SessionsKept"/>. Writing is best effort: if the folder can't be
/// written, the log stays in the Log tab only.</summary>
internal sealed class DebugLogFile : IDisposable
{
    private const int SessionsKept = 5;
    private const string FilePrefix = "debug-";
    private const string FileExtension = ".log";

    private StreamWriter? _writer;

    /// <summary>The file this session writes to, or null if it couldn't be opened.</summary>
    public string? FilePath { get; }

    public DebugLogFile()
    {
        try
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(folder);
            DeleteOldSessions(folder, SessionsKept - 1);

            // The timestamp sorts by name; the counter separates two sessions started in the same second.
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string path = Path.Combine(folder, FilePrefix + stamp + FileExtension);
            for (int n = 2; File.Exists(path); n++)
                path = Path.Combine(folder, $"{FilePrefix}{stamp}_{n}{FileExtension}");

            var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            _writer = new StreamWriter(stream) { AutoFlush = true };
            FilePath = path;
            _writer.WriteLine($"{AppInfo.TitleBarText} - session started {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _writer = null;
        }
    }

    /// <summary>Deletes the oldest session files so that at most <paramref name="keep"/> remain.</summary>
    private static void DeleteOldSessions(string folder, int keep)
    {
        FileInfo[] old = new DirectoryInfo(folder)
            .GetFiles(FilePrefix + "*" + FileExtension)
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Skip(keep)
            .ToArray();
        foreach (FileInfo file in old)
        {
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void WriteLine(string line)
    {
        if (_writer is null)
            return;
        try
        {
            _writer.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            _writer = null;
        }
    }

    public void Dispose()
    {
        try { _writer?.Dispose(); }
        catch (IOException) { }
        _writer = null;
    }
}
