using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaM8;

// A stable lock name coordinates cooperating instances using the same data directory.
// Readers can coexist; acquisition/recovery requires exclusive access. Never unlink the lock.
internal static class RuntimeToolUse
{
    internal static FileStream Open(string toolsDirectory, bool exclusive)
    {
        try
        {
            RuntimeToolRecovery.EnsureDirectory(toolsDirectory);
            var path = Path.Combine(toolsDirectory, ".mediam8-tool-use.lock");
            if (!RuntimeToolRecovery.RegularFileExists(path))
            {
                try
                {
                    using var created = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
                }
                catch (IOException) when (RuntimeToolRecovery.RegularFileExists(path))
                {
                    // Another cooperating instance created the stable lock.
                }
            }
            return new FileStream(path, FileMode.Open,
                exclusive ? FileAccess.ReadWrite : FileAccess.Read,
                exclusive ? FileShare.None : FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                "Download tools are in use or their folder is inaccessible. Finish any preview, check or download, close other updating copies if needed, and retry. " +
                ex.Message, ex);
        }
    }
}

internal sealed record ToolActivationEntry(string? PreviousSha256, string CandidateSha256);
internal sealed record ToolActivationRecord(int Version, string Group, string WorkspaceId, ToolActivationEntry[] Entries);

internal static class RuntimeToolRecovery
{
    private static readonly JsonSerializerOptions RecordOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static string GroupName(RuntimeToolKind kind) => kind.ToString().ToLowerInvariant();
    private static string Marker(string tools, RuntimeToolKind kind) =>
        Path.Combine(tools, ".mediam8-" + GroupName(kind) + "-activation.json");
    private static string Workspace(string tools, string id) =>
        Path.Combine(tools, ".mediam8-activation-" + id);
    private static string[] Targets(string tools, RuntimeToolKind kind) =>
        [.. RuntimeToolSource.For(kind).Members.Select(name => Path.Combine(tools, name)),
            Path.Combine(tools, "provenance", GroupName(kind) + ".json")];

    // Do not follow reparse points or treat a directory as an executable/receipt.
    internal static bool RegularFileExists(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Unexpected file type: " + path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void CheckDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected directory type: " + path);
    }

    internal static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        CheckDirectory(path);
    }

    private static string Hash(string path)
    {
        if (!RegularFileExists(path)) throw new FileNotFoundException("Required file is missing.", path);
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string? ExistingHash(string path) => RegularFileExists(path) ? Hash(path) : null;

    internal static bool IsPending(string tools, RuntimeToolKind kind)
    {
        try
        {
            if (Directory.Exists(tools)) CheckDirectory(tools);
            return RegularFileExists(Marker(tools, kind));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An inaccessible or unexpected marker must not permit execution.
            return true;
        }
    }

    private static void CopyDurable(string source, string destination)
    {
        if (!RegularFileExists(source)) throw new FileNotFoundException("Required file is missing.", source);
        using var input = File.OpenRead(source);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static void WriteDurable(string destination, string value)
    {
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(Encoding.UTF8.GetBytes(value));
        output.Flush(flushToDisk: true);
    }

    private static bool ValidHash(string? value) =>
        value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static ToolActivationRecord ReadRecord(string tools, RuntimeToolKind kind)
    {
        var marker = Marker(tools, kind);
        if (!RegularFileExists(marker) || new FileInfo(marker).Length > 16 * 1024)
            throw new IOException("Missing or invalid recovery record: " + marker);
        var record = JsonSerializer.Deserialize<ToolActivationRecord>(File.ReadAllText(marker), RecordOptions);
        if (record is null || record.Version != 1 || record.Group != GroupName(kind) ||
            !Guid.TryParseExact(record.WorkspaceId, "N", out var id) || id.ToString("N") != record.WorkspaceId ||
            record.Entries is null || record.Entries.Length != Targets(tools, kind).Length ||
            record.Entries.Any(e => e is null || !ValidHash(e.CandidateSha256) ||
                (e.PreviousSha256 is not null && !ValidHash(e.PreviousSha256))))
            throw new IOException("Invalid recovery record: " + marker);
        var directory = Workspace(tools, record.WorkspaceId);
        CheckDirectory(directory);
        var owner = Path.Combine(directory, "record.json");
        if (!RegularFileExists(owner) || new FileInfo(owner).Length > 16 * 1024 ||
            Hash(owner) != Hash(marker))
            throw new IOException("Recovery workspace ownership record does not match: " + directory);
        return record;
    }

    private static void Report(Action<string>? report, string message)
    {
        try { report?.Invoke(message); } catch { /* Reporting cannot change the recovery outcome. */ }
    }

    // Only delete the names owned by this exact transaction. Never recursively delete a tools folder.
    private static void Cleanup(string directory, int count, Action<string>? report)
    {
        try
        {
            CheckDirectory(directory);
            for (var i = 0; i < count; i++)
                foreach (var prefix in new[] { "old-", "new-", "restore-" })
                {
                    var path = Path.Combine(directory, prefix + i);
                    if (RegularFileExists(path)) File.Delete(path);
                }
            foreach (var name in new[] { "record.json", "publish.json" })
            {
                var record = Path.Combine(directory, name);
                if (RegularFileExists(record)) File.Delete(record);
            }
            Directory.Delete(directory, recursive: false);
        }
        catch (Exception ex)
        {
            Report(report, "Owned tool recovery workspace retained: " + directory + ". " + ex.Message);
        }
    }

    private static void RequireHash(string path, string? expected)
    {
        if (ExistingHash(path) != expected)
            throw new IOException("Unexpected tool activation bytes: " + path);
    }

    private static void Restore(string tools, RuntimeToolKind kind, ToolActivationRecord record,
        Action<string>? report)
    {
        var directory = Workspace(tools, record.WorkspaceId);
        CheckDirectory(tools);
        CheckDirectory(directory);
        EnsureDirectory(Path.Combine(tools, "provenance"));
        var targets = Targets(tools, kind);

        // Validate every backup and all target identities before modifying anything.
        for (var i = 0; i < targets.Length; i++)
        {
            var entry = record.Entries[i];
            if (entry.PreviousSha256 is not null)
                RequireHash(Path.Combine(directory, "old-" + i), entry.PreviousSha256);
            var current = ExistingHash(targets[i]);
            if (current != entry.PreviousSha256 && current != entry.CandidateSha256)
                throw new IOException("Recovery will not overwrite unexpected bytes: " + targets[i]);
        }

        for (var i = targets.Length - 1; i >= 0; i--)
        {
            var entry = record.Entries[i];
            if (ExistingHash(targets[i]) == entry.PreviousSha256) continue;
            RequireHash(targets[i], entry.CandidateSha256);
            if (entry.PreviousSha256 is null)
                File.Delete(targets[i]);
            else
            {
                var restore = Path.Combine(directory, "restore-" + i);
                // An interrupted previous restore can leave its private temporary copy.
                if (RegularFileExists(restore)) File.Delete(restore);
                CopyDurable(Path.Combine(directory, "old-" + i), restore);
                RequireHash(restore, entry.PreviousSha256);
                File.Move(restore, targets[i], overwrite: true);
            }
        }
        for (var i = 0; i < targets.Length; i++) RequireHash(targets[i], record.Entries[i].PreviousSha256);
        File.Delete(Marker(tools, kind));
        Cleanup(directory, targets.Length, report);
    }

    // Must run under the exclusive use lease before any new acquisition.
    internal static void Recover(string tools, RuntimeToolKind kind, Action<string>? report = null)
    {
        if (!IsPending(tools, kind)) return;
        try
        {
            Restore(tools, kind, ReadRecord(tools, kind), report);
            Report(report, RuntimeToolSource.For(kind).DisplayName + " previous tool state restored.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Tool recovery is incomplete. Affected tools are unavailable; recovery files have been retained. " +
                "Close any processes using them, check available space and folder permissions, then retry setup/update. " +
                "Do not remove the recovery record. " + ex.Message, ex);
        }
    }

    // Prepare publishes the recovery record only after all candidates and old copies are verified.
    // The test seam afterReplacement is never supplied by the application.
    internal static void Activate(AcquiredRuntimeTools acquired, string tools, string receipt,
        CancellationToken token, Action<string>? report = null, Action<int>? afterReplacement = null)
    {
        token.ThrowIfCancellationRequested();
        var kind = acquired.Kind;
        var source = RuntimeToolSource.For(kind);
        if (!acquired.Members.Select(m => m.Name).SequenceEqual(source.Members))
            throw new InvalidOperationException("Unexpected tool member set.");
        foreach (var member in acquired.Members)
        {
            var path = Path.Combine(acquired.StagingDirectory, member.Name);
            if (new FileInfo(path).Length != member.Size || Hash(path) != member.Sha256.ToLowerInvariant())
                throw new InvalidOperationException("Staged member no longer matches verified bytes: " + member.Name);
        }
        token.ThrowIfCancellationRequested();
        EnsureDirectory(tools);
        if (IsPending(tools, kind))
            throw new InvalidOperationException("Complete pending tool recovery before activation.");
        EnsureDirectory(Path.Combine(tools, "provenance"));
        var targets = Targets(tools, kind);
        var id = Guid.NewGuid().ToString("N");
        var directory = Workspace(tools, id);
        // Never reuse a pre-existing directory.
        if (Directory.Exists(directory) || File.Exists(directory))
            throw new IOException("Tool recovery workspace already exists.");
        Directory.CreateDirectory(directory);
        CheckDirectory(directory);
        var published = false;
        try
        {
            var entries = new ToolActivationEntry[targets.Length];
            for (var i = 0; i < targets.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var candidate = Path.Combine(directory, "new-" + i);
                if (i < acquired.Members.Length)
                {
                    var member = acquired.Members[i];
                    CopyDurable(Path.Combine(acquired.StagingDirectory, member.Name), candidate);
                    RequireHash(candidate, member.Sha256.ToLowerInvariant());
                    if (new FileInfo(candidate).Length != member.Size)
                        throw new IOException("Unexpected staged member size.");
                }
                else WriteDurable(candidate, receipt);

                var previous = ExistingHash(targets[i]);
                if (previous is not null)
                {
                    var backup = Path.Combine(directory, "old-" + i);
                    CopyDurable(targets[i], backup);
                    RequireHash(backup, previous);
                }
                entries[i] = new(previous, Hash(candidate));
            }
            var record = new ToolActivationRecord(1, GroupName(kind), id, entries);
            var recordPath = Path.Combine(directory, "record.json");
            var publishPath = Path.Combine(directory, "publish.json");
            WriteDurable(recordPath, JsonSerializer.Serialize(record, RecordOptions));
            CopyDurable(recordPath, publishPath);
            RequireHash(publishPath, Hash(recordPath));
            for (var i = 0; i < targets.Length; i++) RequireHash(targets[i], entries[i].PreviousSha256);
            token.ThrowIfCancellationRequested();
            File.Move(publishPath, Marker(tools, kind));
            published = true;

            // Cancellation after this point must not interrupt group consistency.
            for (var i = 0; i < targets.Length; i++)
            {
                var candidate = Path.Combine(directory, "new-" + i);
                RequireHash(targets[i], entries[i].PreviousSha256);
                RequireHash(candidate, entries[i].CandidateSha256);
                File.Move(candidate, targets[i], overwrite: true);
                afterReplacement?.Invoke(i);
            }
            for (var i = 0; i < targets.Length; i++) RequireHash(targets[i], entries[i].CandidateSha256);
            File.Delete(Marker(tools, kind));
            published = false;
        }
        catch (Exception ex)
        {
            if (published)
            {
                try { Recover(tools, kind, report); published = false; }
                catch (Exception recovery)
                {
                    throw new InvalidOperationException(recovery.Message,
                        new AggregateException(ex, recovery));
                }
                throw new InvalidOperationException("Tool replacement failed; previous group restored. " + ex.Message, ex);
            }
            throw;
        }
        finally
        {
            // Recovery cleans its own workspace; a failed recovery must retain it.
            if (!published && !IsPending(tools, kind) && Directory.Exists(directory))
                Cleanup(directory, targets.Length, report);
        }
    }
}
