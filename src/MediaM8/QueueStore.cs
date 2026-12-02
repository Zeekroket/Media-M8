using System.Text.Json;

namespace MediaM8;

internal sealed record QueueSnapshot(int Version, bool IsPaused, QueueSnapshotItem[] Items);
internal sealed record QueueSnapshotItem(DownloadRequest Request, DownloadQueueState State, string? StatusDetail);

internal sealed class QueueStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly string _path;
    private FileStream? _lease;
    private bool _canSave;
    private string? _loadError;

    public QueueStore(string path) => _path = Path.GetFullPath(path);

    // One writer per application data directory. Other instances must not
    // overwrite this instance's queue or restore and run the same requests.
    public string? LoadInto(DownloadQueueModel queue)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            _lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);

            QueueSnapshot snapshot;
            try
            {
                using var stream = File.OpenRead(_path);
                snapshot = ReadSnapshot(stream);
            }
            catch (FileNotFoundException)
            {
                _canSave = true;
                return null;
            }

            queue.Restore(snapshot);
            _canSave = true;
            return null;
        }
        catch (Exception ex)
        {
            _canSave = false;
            _loadError = "The saved queue could not be opened. Queue changes in this session will not be saved. " +
                "Existing queue data has been left untouched. Close other Media M8 instances, or back up the unreadable queue file while Media M8 is closed, before trying again.\n\n" +
                _path + "\n\n" + ex.Message;
            return _loadError;
        }
    }

    public string? Save(DownloadQueueModel queue)
    {
        if (!_canSave || _lease is null)
            return _loadError ?? "Queue storage is unavailable.";

        string? temp = null;
        try
        {
            temp = Path.Combine(Path.GetDirectoryName(_path)!,
                "queue-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, queue.CreateSnapshot(), JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            // Same-directory replacement: never truncate or delete the last
            // snapshot before the new snapshot has been written and flushed.
            File.Move(temp, _path, overwrite: true);
            return null;
        }
        catch (Exception ex)
        {
            return "Queue changes could not be saved. The previous saved queue may reappear on restart.\n\n" +
                _path + "\n\n" + ex.Message;
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); } catch { }
            }
        }
    }

    internal static QueueSnapshot ReadSnapshot(Stream stream)
    {
        var snapshot = JsonSerializer.Deserialize<QueueSnapshot>(stream, JsonOptions);
        if (snapshot is null || snapshot.Version != 1 || snapshot.Items is null ||
            snapshot.Items.Any(item => !IsValid(item)))
            throw new InvalidDataException("The saved queue has an invalid or unsupported format.");
        return snapshot;
    }

    private static bool IsValid(QueueSnapshotItem? item) =>
        item?.Request is { } request &&
        item.State is (DownloadQueueState.Pending or DownloadQueueState.Downloading or DownloadQueueState.Stopped) &&
        Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrWhiteSpace(request.DisplayName) &&
        !string.IsNullOrWhiteSpace(request.Folder) &&
        !string.IsNullOrWhiteSpace(request.AudioQuality) &&
        !string.IsNullOrWhiteSpace(request.VideoQuality);

    public void Dispose()
    {
        _canSave = false;
        _lease?.Dispose();
        _lease = null;
    }
}
