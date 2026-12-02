using System.Text.Json;

namespace MediaM8;

internal sealed record DownloadHistoryEntry(DateTimeOffset RecordedAtUtc, DownloadRequest Request,
    DownloadQueueState State, string? Detail);
internal sealed record DownloadHistorySnapshot(int Version, DownloadHistoryEntry[] Entries);

internal sealed class DownloadHistoryStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly string _path;

    public DownloadHistoryStore(string path) => _path = Path.GetFullPath(path);

    public static bool IsOutcome(DownloadQueueState state) =>
        state is DownloadQueueState.Completed or DownloadQueueState.CompletedWithSkips or
            DownloadQueueState.Skipped or DownloadQueueState.Failed or DownloadQueueState.Stopped;

    public string? Read(out DownloadHistoryEntry[] entries)
    {
        entries = [];
        try
        {
            using var lease = Acquire();
            entries = Load();
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    public string? Record(DownloadHistoryEntry entry)
    {
        if (!IsValid(entry))
            return "Invalid download history outcome.";

        try
        {
            using var lease = Acquire();
            var entries = Load();
            Save([.. entries, entry]);
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    public string? Clear()
    {
        try
        {
            using var lease = Acquire();
            // Never overwrite unreadable data, even when clearing the visible history.
            _ = Load();
            Save([]);
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    private FileStream Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private DownloadHistoryEntry[] Load()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return ReadSnapshot(stream).Entries;
        }
        catch (FileNotFoundException) { return []; }

    }

    internal static DownloadHistorySnapshot ReadSnapshot(Stream stream)
    {
        var snapshot = JsonSerializer.Deserialize<DownloadHistorySnapshot>(stream, Options);
        if (snapshot is null || snapshot.Version != 1 || snapshot.Entries is null ||
            snapshot.Entries.Any(entry => !IsValid(entry)))
            throw new InvalidDataException("Invalid or unsupported history format.");

        return snapshot;
    }

    private static bool IsValid(DownloadHistoryEntry? entry) =>
        entry?.Request is { } request && entry.RecordedAtUtc != default && IsOutcome(entry.State) &&
        Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(request.DisplayName) &&
        !string.IsNullOrWhiteSpace(request.Folder) &&
        !string.IsNullOrWhiteSpace(request.AudioQuality) &&
        !string.IsNullOrWhiteSpace(request.VideoQuality);

    private void Save(DownloadHistoryEntry[] entries)
    {
        var temp = Path.Combine(Path.GetDirectoryName(_path)!,
            "history-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new DownloadHistorySnapshot(1, entries), Options);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }

    private string DescribeError(Exception ex) =>
        "Download history could not be accessed. Existing history has been left untouched. " +
        "If the file is unreadable, close Media M8 and move it to a backup location before reopening.\n\n" +
        _path + "\n\n" + ex.Message;
}

internal static class DownloadHistoryFilter
{
    public static IReadOnlyList<DownloadQueueState> Outcomes { get; } =
        Array.AsReadOnly(new[] { DownloadQueueState.Completed, DownloadQueueState.CompletedWithSkips,
            DownloadQueueState.Skipped, DownloadQueueState.Failed, DownloadQueueState.Stopped });

    // Search only recorded title and URL. Do not fetch metadata, mutate the
    // input or collapse separate attempts. For equal timestamps, latest
    // appended record comes first, matching the original history window.
    public static DownloadHistoryEntry[] Apply(IEnumerable<DownloadHistoryEntry> entries,
        string search, DownloadQueueState? outcome)
    {
        var query = search.Trim();
        return entries.Reverse()
            .Where(entry => (!outcome.HasValue || entry.State == outcome.Value) &&
                (query.Length == 0 ||
                 entry.Request.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 entry.Request.Url.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(entry => entry.RecordedAtUtc)
            .ToArray();
    }
}
