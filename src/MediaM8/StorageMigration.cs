using System.Text.Json.Nodes;

namespace MediaM8;

// Normal startup only. A shared lifetime lease permits normal new-version
// sessions, but an exclusive lease is required to move legacy durable state.
internal static class StorageMigration
{
    private static readonly string[] Names =
        ["settings.json", "presets.json", "history.json", "queue.json"];
    private static readonly string[] Locks =
        ["presets.json.lock", "history.json.lock", "queue.json.lock"];

    internal static IDisposable Open(StoragePaths paths, Action<string> warning)
    {
        EnsureDirectory(paths.Root);
        EnsureDirectory(paths.DataDirectory);
        var guard = Path.Combine(paths.DataDirectory, "storage.lock");
        var shared = OpenGuard(guard, FileShare.ReadWrite);
        try
        {
            foreach (var name in Names.Concat(Locks))
                _ = OrdinaryFile(Path.Combine(paths.DataDirectory, name));

            if (Names.Concat(Locks).Any(name => Attributes(Path.Combine(paths.Root, name)) is not null))
            {
                shared.Dispose();
                using (OpenGuard(guard, FileShare.None))
                    MoveDurable(paths, warning);
                shared = OpenGuard(guard, FileShare.ReadWrite);
            }

            // Cache is rebuildable. Never replace a competing or unreadable
            // legacy cache, and do not block access to healthy durable state.
            try
            {
                EnsureCache(paths);
                var old = Path.Combine(paths.Root, "update-check.json");
                if (OrdinaryFile(old))
                {
                    if (OrdinaryFile(paths.UpdateCachePath))
                        warning("Both old and new update caches exist; the old cache was retained.");
                    else
                    {
                        using var source = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Delete);
                        File.Move(old, paths.UpdateCachePath, overwrite: false);
                    }
                }
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                warning("The legacy update cache could not be moved: " + ex.Message);
            }

            foreach (var name in Names.Concat(Locks))
                _ = OrdinaryFile(Path.Combine(paths.DataDirectory, name));

            return shared;
        }
        catch
        {
            shared.Dispose();
            throw;
        }
    }

    internal static void EnsureCache(StoragePaths paths)
    {
        EnsureDirectory(paths.CacheDirectory);
        _ = OrdinaryFile(paths.UpdateCachePath);
    }

    private static FileStream OpenGuard(string path, FileShare share)
    {
        _ = OrdinaryFile(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, share);
    }

    private static void MoveDurable(StoragePaths paths, Action<string> warning)
    {
        var leases = new List<(string Path, FileStream Stream)>();
        var moves = new List<(string Source, string Target, FileStream Stream)>();
        try
        {
            // Validate every source/target pair before making any change.
            foreach (var name in Names)
            {
                var old = Path.Combine(paths.Root, name);
                var target = Path.Combine(paths.DataDirectory, name);
                var legacyExists = OrdinaryFile(old);
                var targetExists = OrdinaryFile(target);
                if (legacyExists && targetExists)
                    throw new IOException("Both legacy and current state exist: " + name +
                        ". Back up both and resolve the conflict while Media M8 is closed.");
            }

            // Participate in the old stores' locking protocol while moving.
            // FileShare.Delete permits moving/deleting an exclusively held
            // file on Windows, but denies concurrent readers and writers.
            foreach (var name in Locks)
            {
                var old = Path.Combine(paths.Root, name);
                var state = old[..^5];
                if (!OrdinaryFile(old) && !OrdinaryFile(state))
                    continue;
                leases.Add((old, new FileStream(old, FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.Delete)));
            }

            foreach (var name in Names)
            {
                var old = Path.Combine(paths.Root, name);
                var target = Path.Combine(paths.DataDirectory, name);
                if (!OrdinaryFile(old))
                {
                    if (OrdinaryFile(target))
                    {
                        using var current = File.OpenRead(target);
                        Validate(name, current);
                    }
                    continue;
                }
                if (OrdinaryFile(target))
                    throw new IOException("Conflicting storage file: " + target);
                var source = new FileStream(old, FileMode.Open, FileAccess.Read, FileShare.Delete);
                moves.Add((old, target, source));
                Validate(name, source);
            }

            // No reserialization, overwrite, or rollback of newer state.
            // If interrupted, the remaining old files are moved next startup.
            foreach (var move in moves)
                File.Move(move.Source, move.Target, overwrite: false);

            foreach (var lease in leases)
            {
                if (lease.Stream.Length != 0)
                {
                    warning("Nonempty legacy lock retained: " + lease.Path);
                    continue;
                }
                try
                {
                    if (OrdinaryFile(lease.Path))
                        File.Delete(lease.Path);
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    warning("Inactive legacy lock retained: " + ex.Message);
                }
            }
        }
        finally
        {
            foreach (var move in moves) move.Stream.Dispose();
            foreach (var lease in leases) lease.Stream.Dispose();
        }
    }

    private static void Validate(string name, Stream source)
    {
        switch (name)
        {
            case "settings.json":
                if (JsonNode.Parse(source) is not JsonObject settings)
                    throw new InvalidDataException("Invalid legacy settings.");
                _ = settings.Count; // Materialize the object; reject duplicate property names.
                break;
            case "presets.json": _ = DownloadPresetStore.ReadSnapshot(source); break;
            case "history.json": _ = DownloadHistoryStore.ReadSnapshot(source); break;
            case "queue.json": _ = QueueStore.ReadSnapshot(source); break;
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool OrdinaryFile(string path)
    {
        var attributes = Attributes(path);
        if (attributes is null) return false;
        if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Expected an ordinary storage file, not a directory or link: " + path);
        return true;
    }

    private static void EnsureDirectory(string path)
    {
        var attributes = Attributes(path);
        if (attributes is null)
        {
            Directory.CreateDirectory(path);
            attributes = Attributes(path);
        }
        if (attributes is null ||
            (attributes.Value & FileAttributes.Directory) == 0 ||
            (attributes.Value & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Expected an ordinary storage directory: " + path);
    }

    private static bool IsStorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;
}
