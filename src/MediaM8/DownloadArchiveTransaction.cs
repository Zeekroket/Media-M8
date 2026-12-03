using System.Security.Cryptography;
using System.Text;

namespace MediaM8;

// Keep yt-dlp's native record format, but write only a private staged copy
// until the corresponding final media has been delivered.
internal sealed class DownloadArchiveTransaction : IDisposable
{
    private readonly OutputWorkspace _workspace;
    private readonly string _live;
    private readonly FileStream _coordination;
    private readonly FileStream? _original;
    private readonly byte[]? _originalHash;
    private readonly long _originalLength;

    private DownloadArchiveTransaction(OutputWorkspace workspace, string live,
        FileStream coordination, FileStream? original, byte[]? originalHash, StoragePaths storage)
    {
        _workspace = workspace;
        _storage = storage;
        _live = live;
        _coordination = coordination;
        _original = original;
        _originalHash = originalHash;
        _originalLength = original?.Length ?? 0;
    }

    // Logical Windows destination identity, not physical filesystem identity.
    // The version prefix fixes the normalization/hash policy for existing data.
    internal static string DestinationKey(string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
            throw new IOException("An absolute archive destination is required.");
        var normalized = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        // Canonicalize roots too: a UNC share with and without a final slash
        // must select the same archive. Restore the separator for drive roots.
        if (normalized.Length == 0 || (OperatingSystem.IsWindows() && normalized.EndsWith(':')))
            normalized += Path.DirectorySeparatorChar;
        if (OperatingSystem.IsWindows())
            normalized = normalized.ToUpperInvariant();
        return "v1-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }

    internal static string SelectPath(StoragePaths storage, DownloadRequest request) =>
        Path.Combine(storage.ArchivesDirectory, DestinationKey(request.Folder),
            request.DownloadAsMp3 ? "downloaded-mp3.txt" : "downloaded-video.txt");

    internal static string PreparePath(StoragePaths storage, DownloadRequest request)
    {
        var path = SelectPath(storage, request);
        // Validate each owned ancestor before creating the next directory.
        OutputWorkspace.CheckDirectory(storage.Root);
        RuntimeToolRecovery.EnsureDirectory(storage.DataDirectory);
        RuntimeToolRecovery.EnsureDirectory(storage.ArchivesDirectory);
        RuntimeToolRecovery.EnsureDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private readonly StoragePaths _storage;

    internal static DownloadArchiveTransaction? Open(OutputWorkspace workspace, DownloadRequest request,
        StoragePaths storage)
    {
        if (!request.SkipPreviouslyDownloaded) return null;
        FileStream? coordination = null;
        FileStream? original = null;
        try
        {
            workspace.CheckOwnedDirectories();
            var live = PreparePath(storage, request);
            var lockPath = live + ".mediam8.lock";
            _ = RuntimeToolRecovery.RegularFileExists(lockPath);
            coordination = new FileStream(lockPath, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            // Do not unlink the stable lock. All cooperating application
            // copies using the same product root and destination/format share it.
            if (coordination.Length != 0)
                throw new IOException("Unexpected nonempty archive coordination file.");
            byte[]? hash = null;
            if (RuntimeToolRecovery.RegularFileExists(live))
            {
                // Exclude ordinary external writers; allow the final replace.
                original = new FileStream(live, FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete);
                hash = SHA256.HashData(original);
                original.Position = 0;
            }
            using (var staged = new FileStream(workspace.StagedArchive,
                FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                original?.CopyTo(staged);
                staged.Flush(flushToDisk: true);
            }
            return new DownloadArchiveTransaction(workspace, live, coordination, original, hash, storage);
        }
        catch (Exception ex)
        {
            original?.Dispose();
            coordination?.Dispose();
            throw new OutputProcessingException(OutputProblem.ArchiveUnavailable,
                "The archive could not be opened safely. Close other downloading copies and inspect the archive.", ex);
        }
    }

    internal void VerifyUnchanged()
    {
        VerifyStage(expectRecord: false);
        VerifyLive();
    }

    internal void VerifyNewRecord()
    {
        VerifyStage(expectRecord: true);
        VerifyLive();
    }

    private void VerifyStage(bool expectRecord)
    {
        _workspace.CheckOwnedDirectories();
        if (!RuntimeToolRecovery.RegularFileExists(_workspace.StagedArchive))
            throw Invalid("The staged archive is missing.");
        using var stage = new FileStream(_workspace.StagedArchive,
            FileMode.Open, FileAccess.Read, FileShare.Read);
        var delta = stage.Length - _originalLength;
        if (expectRecord ? delta is <= 0 or > 65536 : delta != 0)
            throw Invalid("The staged archive has an unexpected number or size of new records.");
        if (_original is not null)
        {
            _original.Position = 0;
            var expected = new byte[65536];
            var actual = new byte[65536];
            long remaining = _originalLength;
            byte last = 0;
            while (remaining > 0)
            {
                var size = (int)Math.Min(remaining, expected.Length);
                _original.ReadExactly(expected.AsSpan(0, size));
                stage.ReadExactly(actual.AsSpan(0, size));
                if (!expected.AsSpan(0, size).SequenceEqual(actual.AsSpan(0, size)))
                    throw Invalid("The tool changed earlier archive records.");
                last = expected[size - 1];
                remaining -= size;
            }
            if (expectRecord && _originalLength > 0 && last != (byte)'\n')
                throw Invalid("The original archive lacks a final newline; no record will be committed.");
        }
        if (!expectRecord) return;
        var bytes = new byte[(int)delta];
        stage.ReadExactly(bytes);
        string record;
        try { record = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException ex) { throw Invalid("Invalid archive record encoding.", ex); }
        if (!record.EndsWith('\n'))
            throw Invalid("Incomplete native archive record.");
        record = record[..^1];
        if (record.EndsWith('\r')) record = record[..^1];
        var separator = record.IndexOf(' ');
        if (separator <= 0 || separator == record.Length - 1 ||
            record.Any(char.IsControl) || string.IsNullOrWhiteSpace(record[(separator + 1)..]))
            throw Invalid("Expected one native extractor/media archive record.");
    }

    private void VerifyLive()
    {
        OutputWorkspace.CheckDirectory(_storage.Root);
        OutputWorkspace.CheckDirectory(_storage.DataDirectory);
        OutputWorkspace.CheckDirectory(_storage.ArchivesDirectory);
        OutputWorkspace.CheckDirectory(Path.GetDirectoryName(_live)!);
        if (!RuntimeToolRecovery.RegularFileExists(_live))
        {
            if (_originalHash is null) return;
            throw Invalid("The original archive disappeared.");
        }
        if (_originalHash is null)
            throw Invalid("An archive appeared after the transaction started.");
        using var current = new FileStream(_live, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (!SHA256.HashData(current).AsSpan().SequenceEqual(_originalHash))
            throw Invalid("The live archive changed during processing.");
    }

    // Only call after successful no-overwrite publication. Retain the staged
    // archive on failure; never undo delivered media or retry its download.
    internal void Commit(string deliveredPath)
    {
        string? temp = null;
        bool created = false;
        try
        {
            VerifyNewRecord();
            temp = Path.Combine(Path.GetDirectoryName(_live)!,
                ".MediaM8-archive-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (var input = new FileStream(_workspace.StagedArchive,
                FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None))
            {
                created = true;
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            VerifyLive();
            if (_originalHash is null)
                File.Move(temp, _live, overwrite: false);
            else
                File.Replace(temp, _live, null);
            created = false;
        }
        catch (Exception ex)
        {
            throw new OutputProcessingException(OutputProblem.ArchiveCommitFailed,
                "Media was delivered, but its archive could not be saved. Do not retry blindly. Delivered file: " +
                deliveredPath + "; recovery workspace: " + _workspace.Root, ex);
        }
        finally
        {
            if (created && temp is not null)
            {
                try { File.Delete(temp); } catch { /* Retain evidence if inaccessible. */ }
            }
        }
    }

    public void Dispose()
    {
        _original?.Dispose();
        _coordination.Dispose();
    }

    private static OutputProcessingException Invalid(string message, Exception? inner = null) =>
        new(OutputProblem.ArchiveUnavailable, message, inner);
}
