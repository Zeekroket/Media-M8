using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace MediaM8;

internal enum OutputProblem { InvalidOutput, Conflict, ArchiveUnavailable, ArchiveCommitFailed }

internal sealed class OutputProcessingException : IOException
{
    internal OutputProcessingException(OutputProblem problem, string message, Exception? inner = null)
        : base(message, inner) => Problem = problem;
    internal OutputProblem Problem { get; }
}

// An owned per-item workspace on the selected destination volume. No previous
// session's workspace is adopted, and failed/unknown artifacts are retained.
internal sealed class OutputWorkspace : IDisposable
{
    private static readonly string[] VideoExtensions =
        [".mp4", ".mkv", ".webm", ".mov", ".avi", ".flv", ".3gp", ".3g2", ".m4v",
         ".mpeg", ".mpg", ".ts", ".mts", ".m2ts", ".ogv", ".asf", ".wmv", ".vob",
         ".f4v", ".rm", ".rmvb", ".mxf", ".nut"];
    private const string Prefix = ".MediaM8-output-";
    private const string Marker = "owner.lock";
    private const string Ownership = "Media M8 output workspace v1";
    private readonly FileStream _lease;
    private readonly Action<string> _report;
    private bool _finished;

    private OutputWorkspace(string destination, string root, FileStream lease, Action<string> report)
    {
        Destination = destination;
        Root = root;
        _lease = lease;
        _report = report;
    }

    internal string Destination { get; }
    internal string Root { get; }
    internal string Media => Path.Combine(Root, "media");
    internal string Control => Path.Combine(Root, "control");
    internal string FinalSignal => Path.Combine(Control, "final.jsonl");
    internal string StagedArchive => Path.Combine(Control, "archive.txt");

    internal static OutputWorkspace Create(string destination, Action<string> report)
    {
        if (!Path.IsPathFullyQualified(destination))
            throw new IOException("An absolute output destination is required.");
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        CheckDirectory(destination);
        var root = Path.Combine(destination, Prefix + Guid.NewGuid().ToString("N"));
        if (File.Exists(root) || Directory.Exists(root))
            throw new IOException("Unexpected existing output workspace.");
        Directory.CreateDirectory(root);
        CheckDirectory(root);
        FileStream? lease = null;
        try
        {
            lease = new FileStream(Path.Combine(root, Marker), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None);
            lease.Write(Encoding.UTF8.GetBytes(Ownership));
            lease.Flush(flushToDisk: true);
            var workspace = new OutputWorkspace(destination, root, lease, report);
            Directory.CreateDirectory(workspace.Media);
            Directory.CreateDirectory(workspace.Control);
            workspace.CheckOwnedDirectories();
            return workspace;
        }
        catch
        {
            lease?.Dispose();
            report("Output workspace retained: " + root);
            throw;
        }
    }

    internal static void CheckDirectory(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Expected an ordinary output directory: " + path);
    }

    internal void CheckOwnedDirectories()
    {
        CheckDirectory(Destination);
        CheckDirectory(Root);
        CheckDirectory(Media);
        CheckDirectory(Control);
    }

    // Percent characters in an actual path must not become yt-dlp templates.
    internal static string LiteralTemplate(string path) => path.Replace("%", "%%", StringComparison.Ordinal);

    internal void AddArguments(List<string> arguments, int? playlistIndex, bool archiveEnabled)
    {
        CheckOwnedDirectories();
        arguments.AddRange([
            "--ignore-config", "--no-plugin-dirs", "--no-simulate", "--encoding", "UTF-8",
            "--print-to-file", "after_move:%(filepath)j", LiteralTemplate(FinalSignal),
            "--no-playlist",
            "-o", Path.Combine(LiteralTemplate(Media), playlistIndex is > 0
                ? $"{playlistIndex.Value:D3} - %(title)s.%(ext)s"
                : "%(title)s.%(ext)s")
        ]);
        if (archiveEnabled)
            arguments.AddRange(["--download-archive", StagedArchive]);
    }

    internal void PrepareAttempt()
    {
        CheckOwnedDirectories();
        // An earlier attempt that reached after_move must not be retried
        // as a new download or have its final evidence discarded.
        if (RuntimeToolRecovery.RegularFileExists(FinalSignal))
            throw Invalid("Previous attempt already produced final-path evidence.");
    }

    internal string ReadFinalPath(bool mp3)
    {
        CheckOwnedDirectories();
        if (!RuntimeToolRecovery.RegularFileExists(FinalSignal))
            throw Invalid("The download tool did not report a final output path.");
        using var stream = new FileStream(FinalSignal, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 131072)
            throw Invalid("Invalid final-path evidence size.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        var line = reader.ReadLine();
        if (line is null || reader.ReadLine() is not null)
            throw Invalid("Expected exactly one final output path per planned item.");
        string? path;
        try { path = JsonSerializer.Deserialize<string>(line); }
        catch (JsonException ex) { throw Invalid("Invalid final output path evidence.", ex); }
        return ValidateFinalPath(path, mp3);
    }

    internal string ValidateFinalPath(string? path, bool mp3)
    {
        CheckOwnedDirectories();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw Invalid("The reported output path is not absolute.");
        var full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var name = Path.GetFileName(full);
        if (!string.Equals(full, path, comparison) ||
            !string.Equals(Path.GetDirectoryName(full), Media, comparison) ||
            name.Length == 0 || name.Contains(':') || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw Invalid("The reported output is not an ordinary direct workspace file.");
        var extension = Path.GetExtension(name);
        if (mp3 ? !extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) :
            !VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            throw Invalid("The reported output extension does not match the requested media.");
        if (!RuntimeToolRecovery.RegularFileExists(full) || new FileInfo(full).Length == 0)
            throw Invalid("The reported output is missing or empty.");
        return full;
    }

    internal async Task VerifyMediaAsync(string ffprobe, string path, bool mp3,
        CancellationToken cancellationToken)
    {
        path = ValidateFinalPath(path, mp3);
        var startInfo = new ProcessStartInfo
        {
            FileName = ffprobe, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "-v", "error", "-show_entries",
            "stream=codec_type,codec_name:stream_disposition=attached_pic:format=format_name",
            "-of", "json", "-i", path })
            startInfo.ArgumentList.Add(argument);
        var result = await PlaylistProcessRunner.RunAsync(startInfo, cancellationToken,
            ex => _report("Could not stop media verification: " + ex.Message),
            "Could not start ffprobe for final output verification.");
        if (result.ExitCode != 0 || !MatchesMedia(result.Stdout, mp3))
            throw Invalid("ffprobe could not verify the requested final media.");
    }

    internal static bool MatchesMedia(string json, bool mp3)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var streams = root.GetProperty("streams").EnumerateArray().ToArray();
            bool Video(JsonElement stream) =>
                stream.GetProperty("codec_type").GetString() == "video" &&
                !(stream.TryGetProperty("disposition", out var disposition) &&
                    disposition.TryGetProperty("attached_pic", out var attached) &&
                    attached.GetInt32() == 1);
            if (!mp3) return streams.Any(Video);
            return root.GetProperty("format").GetProperty("format_name").GetString() == "mp3" &&
                streams.Any(s => s.GetProperty("codec_type").GetString() == "audio" &&
                    s.GetProperty("codec_name").GetString() == "mp3") && !streams.Any(Video);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException) { return false; }
    }

    internal string Publish(string path, bool mp3, CancellationToken cancellationToken)
    {
        path = ValidateFinalPath(path, mp3);
        var target = Path.Combine(Destination, Path.GetFileName(path));
        cancellationToken.ThrowIfCancellationRequested();
        // Deny writes during the final move. The existing target is never opened
        // for writing; File.Move itself enforces no-overwrite at the commit point.
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try
        {
            if (RuntimeToolRecovery.RegularFileExists(target))
                throw new OutputProcessingException(OutputProblem.Conflict,
                    "Output already exists; both files retained. Destination: " + target);
            File.Move(path, target, overwrite: false);
        }
        catch (IOException ex) when (ex is not OutputProcessingException &&
            (File.Exists(target) || Directory.Exists(target)))
        {
            throw new OutputProcessingException(OutputProblem.Conflict,
                "Output name conflict; existing file retained. Destination: " + target, ex);
        }
        return target;
    }

    internal void VerifySkip()
    {
        CheckOwnedDirectories();
        if (RuntimeToolRecovery.RegularFileExists(FinalSignal) || Directory.EnumerateFileSystemEntries(Media).Any())
            throw Invalid("Archive skip conflicts with workspace media or final-path evidence.");
    }

    internal void Finish() => _finished = true;

    public void Dispose()
    {
        // Never recursively delete a workspace, even on success. Unknown or
        // residual media is reported and retained for manual inspection.
        try
        {
            if (!_finished) return;
            CheckOwnedDirectories();
            var allowed = new[] { FinalSignal, StagedArchive };
            var files = Directory.EnumerateFileSystemEntries(Control).ToArray();
            if (Directory.EnumerateFileSystemEntries(Media).Any() ||
                files.Any(p => !allowed.Contains(p, StringComparer.Ordinal) ||
                    !RuntimeToolRecovery.RegularFileExists(p)) ||
                Directory.EnumerateFileSystemEntries(Root).Any(p =>
                    p != Media && p != Control && p != Path.Combine(Root, Marker)))
                return;
            foreach (var file in files) File.Delete(file);
            Directory.Delete(Media, recursive: false);
            Directory.Delete(Control, recursive: false);
        }
        catch (Exception ex) { _report("Output workspace cleanup incomplete: " + ex.Message); }
        finally
        {
            _lease.Dispose();
            try
            {
                if (_finished && Directory.Exists(Root) &&
                    Directory.EnumerateFileSystemEntries(Root).SequenceEqual([Path.Combine(Root, Marker)]))
                {
                    CheckDirectory(Root);
                    var marker = Path.Combine(Root, Marker);
                    if (RuntimeToolRecovery.RegularFileExists(marker) && File.ReadAllText(marker) == Ownership)
                    {
                        File.Delete(marker);
                        Directory.Delete(Root, recursive: false);
                    }
                }
            }
            catch (Exception ex) { _report("Output workspace cleanup incomplete: " + ex.Message); }
            if (Directory.Exists(Root)) _report("Output workspace retained: " + Root);
        }
    }

    private static OutputProcessingException Invalid(string detail, Exception? inner = null) =>
        new(OutputProblem.InvalidOutput, detail, inner);
}
