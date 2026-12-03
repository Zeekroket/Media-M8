using System.Diagnostics;
using System.Text;
using System.Text.Json;
using MediaM8;

internal static class OutputPreservationTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Archive identity: deterministic versioned SHA256 and captured format, not quality", () => WithRoot(root =>
        {
            var storage = Storage(root);
            var request = Request(root);
            var path = DownloadArchiveTransaction.SelectPath(storage, request);
            var expected = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (OperatingSystem.IsWindows()) expected = expected.ToUpperInvariant();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(expected))).ToLowerInvariant();
            Equal(Path.Combine(root, "data", "archives", "v1-" + hash, "downloaded-mp3.txt"), path);
            Equal(path, DownloadArchiveTransaction.SelectPath(storage, request with { AudioQuality = "128 kbps", VideoQuality = "480p" }));
            Equal(path, DownloadArchiveTransaction.SelectPath(storage, request with { Url = "https://example.invalid/another", DisplayName = "Other", DownloadPlaylist = true }));
            Equal(Path.Combine(Path.GetDirectoryName(path)!, "downloaded-video.txt"),
                DownloadArchiveTransaction.SelectPath(storage, request with { DownloadAsMp3 = false }));
            Equal(false, Directory.Exists(storage.ArchivesDirectory));
        })),
        ("Archive identity: Windows case, separators, relative segments, roots and UNC", () => WithRoot(root =>
        {
            string Key(string folder) => DownloadArchiveTransaction.DestinationKey(folder);
            Equal(Key(root), Key(Path.Combine(root, ".")));
            Equal(Key(root), Key(root + Path.DirectorySeparatorChar));
            Equal(Key(root), Key(Path.Combine(root, "sub", "..")));
            Equal(false, Key(root) == Key(Path.Combine(root, "other")));
            Throws<IOException>(() => Key("relative"));
            if (OperatingSystem.IsWindows())
            {
                Equal(Key(root), Key(root.ToLowerInvariant()));
                Equal(Key(root), Key(root.Replace('\\', '/')));
                Equal(Key(@"C:\"), Key("c:/"));
                Equal(false, Key(@"C:\") == Key(@"D:\"));
                Equal(Key(@"\\server\share\"), Key(@"\\SERVER\SHARE"));
                Equal(Key(@"\\server\share\"), Key(@"\\server\share"));
                Equal(Key(@"\\server\share\folder"), Key(@"\\SERVER\SHARE\FOLDER\"));
                Equal(false, Key(@"\\server\share\") == Key(@"\\server\other\"));
                Throws<IOException>(() => Key("C:relative"));
            }
        })),
        ("Archive identity: independent installed and portable roots", () => WithRoot(root =>
        {
            var portable = Directory.CreateDirectory(Path.Combine(root, "portable")).FullName;
            var installed = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
            var folder = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var p = new StoragePaths(portable, installed, true);
            var i = new StoragePaths(portable, installed, false);
            var request = Request(folder);
            using var first = OutputWorkspace.Create(folder, _ => { });
            using var second = OutputWorkspace.Create(folder, _ => { });
            using var a = DownloadArchiveTransaction.Open(first, request, p)!;
            using var b = DownloadArchiveTransaction.Open(second, request, i)!;
            Equal(false, DownloadArchiveTransaction.SelectPath(p, request) == DownloadArchiveTransaction.SelectPath(i, request));
            File.AppendAllText(first.StagedArchive, "generic one\n");
            a.Commit(first.Publish(Final(first, "one.mp3"), true, default));
            b.VerifyUnchanged();
            Equal(0L, new FileInfo(second.StagedArchive).Length);
            Equal(false, File.Exists(DownloadArchiveTransaction.SelectPath(i, request)));
        })),
        ("Archive identity: both format directions and same-format quality repeats", () => WithRoot(root =>
        {
            var storage = Storage(root);
            foreach (var firstMp3 in new[] { true, false })
            {
                var folder = Directory.CreateDirectory(Path.Combine(root, firstMp3 ? "audio-first" : "video-first")).FullName;
                foreach (var mp3 in new[] { firstMp3, !firstMp3 })
                {
                    var request = Request(folder) with { DownloadAsMp3 = mp3 };
                    using (var workspace = OutputWorkspace.Create(folder, _ => { }))
                    using (var archive = DownloadArchiveTransaction.Open(workspace, request, storage)!)
                    {
                        Equal(0L, new FileInfo(workspace.StagedArchive).Length);
                        File.AppendAllText(workspace.StagedArchive, "generic same-id\n");
                        archive.Commit(workspace.Publish(Final(workspace, mp3 ? "Media.mp3" : "Media.mp4"), mp3, default));
                    }
                    using var repeat = OutputWorkspace.Create(folder, _ => { });
                    using var existing = DownloadArchiveTransaction.Open(repeat, request with { AudioQuality = "128 kbps", VideoQuality = "720p" }, storage)!;
                    Equal("generic same-id\n", File.ReadAllText(repeat.StagedArchive));
                    existing.VerifyUnchanged();
                }
                Equal("fixture media", File.ReadAllText(Path.Combine(folder, "Media.mp3")));
                Equal("fixture media", File.ReadAllText(Path.Combine(folder, "Media.mp4")));
            }
        })),
        ("Archive identity: legacy files and locks are never read, imported or modified", () => WithRoot(root =>
        {
            var legacy = Path.Combine(root, "downloaded.txt");
            var legacyLock = legacy + ".mediam8.lock";
            File.WriteAllBytes(legacy, [0xff, 0x00, 0x42]);
            File.WriteAllText(legacyLock, "legacy coordination");
            using var locked = new FileStream(legacy, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            Equal(0L, new FileInfo(workspace.StagedArchive).Length);
            File.AppendAllText(workspace.StagedArchive, "generic new\n");
            archive.Commit(workspace.Publish(Final(workspace, "Media.mp3"), true, default));
            locked.Position = 0;
            Equal(255, locked.ReadByte());
            Equal(0, locked.ReadByte());
            Equal(66, locked.ReadByte());
            Equal(-1, locked.ReadByte());
            Equal("legacy coordination", File.ReadAllText(legacyLock));
        })),
        ("Archive identity: disabled skipping does not touch inaccessible archive storage", () => WithRoot(root =>
        {
            var storage = Storage(root);
            File.WriteAllText(storage.DataDirectory, "not a directory");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            Equal<DownloadArchiveTransaction?>(null, DownloadArchiveTransaction.Open(workspace, Request(root, false), storage));
            Equal(false, File.Exists(workspace.StagedArchive));
            Equal("not a directory", File.ReadAllText(storage.DataDirectory));
            var ex = Throws<OutputProcessingException>(() => DownloadArchiveTransaction.Open(workspace, Request(root), storage)?.Dispose());
            Equal(OutputProblem.ArchiveUnavailable, ex.Problem);
            Equal("not a directory", File.ReadAllText(storage.DataDirectory));
        })),
        ("Archive identity: separate formats and destinations use independent locks in one root", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            var storage = Storage(root);
            var folder = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
            var other = Directory.CreateDirectory(Path.Combine(root, "other")).FullName;
            var request = Request(folder);
            using var one = OutputWorkspace.Create(folder, _ => { });
            using var two = OutputWorkspace.Create(folder, _ => { });
            using var three = OutputWorkspace.Create(other, _ => { });
            using var four = OutputWorkspace.Create(folder, _ => { });
            using var a = DownloadArchiveTransaction.Open(one, request, storage)!;
            using var b = DownloadArchiveTransaction.Open(two, request with { DownloadAsMp3 = false }, storage)!;
            using var c = DownloadArchiveTransaction.Open(three, Request(other), storage)!;
            Throws<OutputProcessingException>(() => DownloadArchiveTransaction.Open(four, request with { Folder = folder.ToUpperInvariant() }, storage)?.Dispose());
            a.VerifyUnchanged();
            b.VerifyUnchanged();
            c.VerifyUnchanged();
        })),
        ("Archive identity: directory masquerading as archive or lock is preserved", () => WithRoot(root =>
        {
            var storage = Storage(root);
            var request = Request(root);
            var path = DownloadArchiveTransaction.PreparePath(storage, request);
            foreach (var conflict in new[] { path, path + ".mediam8.lock" })
            {
                Directory.CreateDirectory(conflict);
                var sentinel = Path.Combine(conflict, "untouched.txt");
                File.WriteAllText(sentinel, "keep");
                using var workspace = OutputWorkspace.Create(root, _ => { });
                var ex = Throws<OutputProcessingException>(() => DownloadArchiveTransaction.Open(workspace, request, storage)?.Dispose());
                Equal(OutputProblem.ArchiveUnavailable, ex.Problem);
                Equal("keep", File.ReadAllText(sentinel));
                Directory.Delete(conflict, true);
                if (File.Exists(path + ".mediam8.lock")) File.Delete(path + ".mediam8.lock");
            }
        })),
        ("Archive identity: linked archives ancestor is rejected without touching target", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            var storage = Storage(root);
            Directory.CreateDirectory(storage.DataDirectory);
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe",
                $"/d /c mklink /J \"{storage.ArchivesDirectory}\" \"{outside}\"")
                { UseShellExecute = false, CreateNoWindow = true }) ?? throw new Exception("Junction fixture failed."))
            {
                process.WaitForExit();
                Equal(0, process.ExitCode);
            }
            try
            {
                using var workspace = OutputWorkspace.Create(root, _ => { });
                Throws<OutputProcessingException>(() => DownloadArchiveTransaction.Open(workspace, Request(root), storage)?.Dispose());
                Equal(1, Directory.GetFileSystemEntries(outside).Length);
                Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.txt")));
            }
            finally { Directory.Delete(storage.ArchivesDirectory, false); }
        })),
        ("Output: private per-item workspace, normal names and literal percent paths", () => WithRoot(root =>
        {
            var destination = Directory.CreateDirectory(Path.Combine(root, "100% media")).FullName;
            using var a = OutputWorkspace.Create(destination, _ => { });
            using var b = OutputWorkspace.Create(destination, _ => { });
            Equal(false, a.Root == b.Root);
            var arguments = new List<string>();
            a.AddArguments(arguments, 2, archiveEnabled: true);
            Equal(true, arguments.Contains("--ignore-config"));
            Equal(true, arguments.Contains("--no-plugin-dirs"));
            Equal(true, arguments.Contains("--no-simulate"));
            Equal(Path.Combine(OutputWorkspace.LiteralTemplate(a.Media), "002 - %(title)s.%(ext)s"),
                arguments[arguments.IndexOf("-o") + 1]);
            Equal(a.StagedArchive, arguments[arguments.IndexOf("--download-archive") + 1]);
            Equal(OutputWorkspace.LiteralTemplate(a.FinalSignal),
                arguments[arguments.IndexOf("--print-to-file") + 2]);
            Equal(false, arguments.Contains(Path.Combine(destination, "downloaded.txt")));
        })),
        ("Output: skip disabled creates no archive or coordination file", () => WithRoot(root =>
        {
            var live = Path.Combine(root, "downloaded.txt");
            File.WriteAllText(live, "legacy data");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var transaction = DownloadArchiveTransaction.Open(workspace, Request(root, skip: false), Storage(root));
            Equal<DownloadArchiveTransaction?>(null, transaction);
            var arguments = new List<string>();
            workspace.AddArguments(arguments, null, archiveEnabled: false);
            Equal(false, arguments.Contains("--download-archive"));
            Equal(false, File.Exists(workspace.StagedArchive));
            Equal(false, File.Exists(live + ".mediam8.lock"));
            Equal(false, Directory.Exists(Storage(root).ArchivesDirectory));
            Equal("legacy data", File.ReadAllText(live));
        })),
        ("Output: successful publication preserves existing other format and cleans owned workspace", () => WithRoot(root =>
        {
            var original = Path.Combine(root, "Media.mp4");
            File.WriteAllText(original, "original video");
            var workspace = OutputWorkspace.Create(root, _ => { });
            var file = Final(workspace, "Media.mp3");
            var reported = workspace.ReadFinalPath(mp3: true);
            Equal(file, reported);
            Equal(Path.Combine(root, "Media.mp3"), workspace.Publish(reported, true, default));
            Equal("original video", File.ReadAllText(original));
            Equal("fixture media", File.ReadAllText(Path.Combine(root, "Media.mp3")));
            workspace.Finish();
            workspace.Dispose();
            Equal(false, Directory.Exists(workspace.Root));
        })),
        ("Output: reverse cross-format publication preserves the MP3", () => WithRoot(root =>
        {
            File.WriteAllText(Path.Combine(root, "Media.mp3"), "original audio");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            var path = Final(workspace, "Media.mp4");
            workspace.Publish(path, false, default);
            Equal("original audio", File.ReadAllText(Path.Combine(root, "Media.mp3")));
            Equal("fixture media", File.ReadAllText(Path.Combine(root, "Media.mp4")));
        })),
        ("Output: same-name conflict retains both files including byte-identical targets", () => WithRoot(root =>
        {
            var destination = Path.Combine(root, "Media.mp3");
            foreach (var original in new[] { "different existing audio", "fixture media" })
            {
                File.WriteAllText(destination, original);
                using var workspace = OutputWorkspace.Create(root, _ => { });
                var path = Final(workspace, "Media.mp3");
                var ex = Throws<OutputProcessingException>(() => workspace.Publish(path, true, default));
                Equal(OutputProblem.Conflict, ex.Problem);
                Equal(original, File.ReadAllText(destination));
                Equal("fixture media", File.ReadAllText(path));
                Equal("Output file already exists.", FriendlyDownloadFailure.From(ex).Status);
            }
        })),
        ("Output: competing publication cannot overwrite the winning file", () => WithRoot(root =>
        {
            using var a = OutputWorkspace.Create(root, _ => { });
            using var b = OutputWorkspace.Create(root, _ => { });
            var x = Final(a, "Media.mp4");
            var y = Final(b, "Media.mp4");
            File.WriteAllText(x, "a");
            File.WriteAllText(y, "b");
            var wins = 0;
            var conflicts = 0;
            Parallel.Invoke(() => Try(a, x), () => Try(b, y));
            void Try(OutputWorkspace workspace, string path)
            {
                try { workspace.Publish(path, false, default); Interlocked.Increment(ref wins); }
                catch (OutputProcessingException ex) when (ex.Problem == OutputProblem.Conflict)
                { Interlocked.Increment(ref conflicts); }
            }
            Equal(1, wins);
            Equal(1, conflicts);
            var winner = File.ReadAllText(Path.Combine(root, "Media.mp4"));
            Equal(true, winner == "a" ? File.Exists(y) : winner == "b" && File.Exists(x));
        })),
        ("Output: reject absent, malformed, duplicate or wrong-format final evidence", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            Throws<OutputProcessingException>(() => workspace.ReadFinalPath(true));
            File.WriteAllText(workspace.FinalSignal, "not json");
            Throws<OutputProcessingException>(() => workspace.ReadFinalPath(true));
            var file = Final(workspace, "Media.mp4");
            Throws<OutputProcessingException>(() => workspace.ReadFinalPath(true));
            File.AppendAllText(workspace.FinalSignal, JsonSerializer.Serialize(file) + "\n");
            Throws<OutputProcessingException>(() => workspace.ReadFinalPath(false));
        })),
        ("Output: reject paths outside workspace, traversal, missing and empty output", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            var outside = Path.Combine(root, "Media.mp3");
            File.WriteAllText(outside, "untouched");
            Throws<OutputProcessingException>(() => workspace.ValidateFinalPath(outside, true));
            Throws<OutputProcessingException>(() => workspace.ValidateFinalPath(Path.Combine(workspace.Media, "..", "Media.mp3"), true));
            Throws<OutputProcessingException>(() => workspace.ValidateFinalPath("relative.mp3", true));
            var empty = Path.Combine(workspace.Media, "empty.mp3");
            File.WriteAllBytes(empty, []);
            Throws<OutputProcessingException>(() => workspace.ValidateFinalPath(empty, true));
            Throws<OutputProcessingException>(() => workspace.ValidateFinalPath(Path.Combine(workspace.Media, "missing.mp3"), true));
            Equal("untouched", File.ReadAllText(outside));
        })),
        ("Output: ffprobe evidence distinguishes MP3, actual video and cover art", () =>
        {
            const string mp3 = """{"streams":[{"codec_type":"audio","codec_name":"mp3"}],"format":{"format_name":"mp3"}}""";
            const string video = """{"streams":[{"codec_type":"video","codec_name":"h264","disposition":{"attached_pic":0}},{"codec_type":"audio","codec_name":"aac"}],"format":{"format_name":"mov,mp4"}}""";
            const string cover = """{"streams":[{"codec_type":"video","codec_name":"mjpeg","disposition":{"attached_pic":1}},{"codec_type":"audio","codec_name":"mp3"}],"format":{"format_name":"mp3"}}""";
            Equal(true, OutputWorkspace.MatchesMedia(mp3, true));
            Equal(false, OutputWorkspace.MatchesMedia(mp3, false));
            Equal(true, OutputWorkspace.MatchesMedia(video, false));
            Equal(false, OutputWorkspace.MatchesMedia(video, true));
            Equal(true, OutputWorkspace.MatchesMedia(cover, true));
            Equal(false, OutputWorkspace.MatchesMedia(cover, false));
            Equal(false, OutputWorkspace.MatchesMedia("not json", true));
            Equal(false, OutputWorkspace.MatchesMedia("""{"streams":[]}""", false));
        }),
        ("Output: cancellation before publication retains final artifact", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            var path = Final(workspace, "Media.mp3");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Throws<OperationCanceledException>(() => workspace.Publish(path, true, cts.Token));
            Equal(true, File.Exists(path));
            Equal(false, File.Exists(Path.Combine(root, "Media.mp3")));
        })),
        ("Output: retry can reuse partial workspace but cannot discard final evidence", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            var partial = Path.Combine(workspace.Media, "Media.mp4.part");
            File.WriteAllText(partial, "partial");
            workspace.PrepareAttempt();
            Equal("partial", File.ReadAllText(partial));
            _ = Final(workspace, "Media.mp4");
            Throws<OutputProcessingException>(workspace.PrepareAttempt);
        })),
        ("Output: STOP and failed attempts retain workspace; unknown files prevent success cleanup", () => WithRoot(root =>
        {
            var messages = new List<string>();
            var failed = OutputWorkspace.Create(root, messages.Add);
            var partial = Path.Combine(failed.Media, "Media.mp4.part");
            File.WriteAllText(partial, "partial");
            failed.Dispose();
            Equal("partial", File.ReadAllText(partial));
            Equal(true, messages.Any(m => m.Contains(failed.Root)));
            var done = OutputWorkspace.Create(root, messages.Add);
            var unknown = Path.Combine(done.Control, "unknown.txt");
            File.WriteAllText(unknown, "keep");
            done.Finish();
            done.Dispose();
            Equal("keep", File.ReadAllText(unknown));
        })),
        ("Output: archive-only skip must not contain media or final-path evidence", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            workspace.VerifySkip();
            _ = Final(workspace, "Media.mp3");
            Throws<OutputProcessingException>(workspace.VerifySkip);
        })),
        ("Output: archive is staged and unchanged until verified media publication", () => WithRoot(root =>
        {
            var live = Live(root);
            File.WriteAllText(live, "generic previous\n");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            archive.VerifyUnchanged();
            File.AppendAllText(workspace.StagedArchive, "generic next\n");
            archive.VerifyNewRecord();
            Equal("generic previous\n", File.ReadAllText(live));
            var delivered = workspace.Publish(Final(workspace, "Media.mp3"), true, default);
            archive.Commit(delivered);
            Equal("generic previous\ngeneric next\n", File.ReadAllText(live));
            Equal("fixture media", File.ReadAllText(delivered));
        })),
        ("Output: first archive is created only after publication", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            Equal(false, File.Exists(Live(root)));
            File.AppendAllText(workspace.StagedArchive, "generic first\n");
            archive.VerifyNewRecord();
            Equal(false, File.Exists(Live(root)));
            var delivered = workspace.Publish(Final(workspace, "Media.mp4"), false, default);
            archive.Commit(delivered);
            Equal("generic first\n", File.ReadAllText(Live(root)));
        })),
        ("Output: output conflict never commits staged archive records", () => WithRoot(root =>
        {
            var live = Live(root);
            File.WriteAllText(live, "generic previous\n");
            File.WriteAllText(Path.Combine(root, "Media.mp3"), "original");
            using (var workspace = OutputWorkspace.Create(root, _ => { }))
            using (var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!)
            {
                File.AppendAllText(workspace.StagedArchive, "generic next\n");
                archive.VerifyNewRecord();
                Throws<OutputProcessingException>(() => workspace.Publish(Final(workspace, "Media.mp3"), true, default));
            }
            Equal("generic previous\n", File.ReadAllText(live));
            Equal("original", File.ReadAllText(Path.Combine(root, "Media.mp3")));
        })),
        ("Output: cancellation before publication never commits a staged record", () => WithRoot(root =>
        {
            var live = Live(root);
            File.WriteAllText(live, "generic previous\n");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            File.AppendAllText(workspace.StagedArchive, "generic next\n");
            archive.VerifyNewRecord();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var path = Final(workspace, "Media.mp3");
            Throws<OperationCanceledException>(() => workspace.Publish(path, true, cts.Token));
            Equal("generic previous\n", File.ReadAllText(live));
            Equal("generic previous\ngeneric next\n", File.ReadAllText(workspace.StagedArchive));
            Equal(true, File.Exists(path));
        })),
        ("Output: archive skip preserves original bytes and record count", () => WithRoot(root =>
        {
            var live = Live(root);
            File.WriteAllText(live, "generic already\r\n");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            workspace.VerifySkip();
            archive.VerifyUnchanged();
            Equal("generic already\r\n", File.ReadAllText(live));
        })),
        ("Output: refuse rewritten, absent, multiple or malformed archive deltas", () => WithRoot(root =>
        {
            File.WriteAllText(Live(root), "generic previous\n");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            foreach (var staged in new[] { "generic changed\ngeneric next\n", "generic previous\n",
                "generic previous\ngeneric next\ngeneric extra\n", "generic previous\nincomplete",
                "generic previous\nmissingseparator\n" })
            {
                File.WriteAllText(workspace.StagedArchive, staged);
                Throws<OutputProcessingException>(archive.VerifyNewRecord);
            }
            Equal("generic previous\n", File.ReadAllText(Live(root)));
        })),
        ("Output: missing final newline in existing archive is retained and cannot be appended ambiguously", () => WithRoot(root =>
        {
            File.WriteAllText(Live(root), "generic previous");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            File.AppendAllText(workspace.StagedArchive, "generic next\n");
            Throws<OutputProcessingException>(archive.VerifyNewRecord);
            Equal("generic previous", File.ReadAllText(Live(root)));
        })),
        ("Output: same product archive excludes other writers and cooperating transactions", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            File.WriteAllText(Live(root), "generic previous\n");
            using var first = OutputWorkspace.Create(root, _ => { });
            using var second = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(first, Request(root), Storage(root))!;
            Throws<OutputProcessingException>(() => DownloadArchiveTransaction.Open(second, Request(root), Storage(root))?.Dispose());
            Throws<IOException>(() => File.AppendAllText(Live(root), "external next\n"));
            Equal("generic previous\n", File.ReadAllText(Live(root)));
        })),
        ("Output: separate destinations have independent archive transactions", () => WithRoot(root =>
        {
            var a = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
            var b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
            using var first = OutputWorkspace.Create(a, _ => { });
            using var second = OutputWorkspace.Create(b, _ => { });
            using var one = DownloadArchiveTransaction.Open(first, Request(a), Storage(a))!;
            using var two = DownloadArchiveTransaction.Open(second, Request(b), Storage(b))!;
            File.AppendAllText(first.StagedArchive, "generic a\n");
            File.AppendAllText(second.StagedArchive, "generic b\n");
            one.Commit(first.Publish(Final(first, "Media.mp4"), false, default));
            two.Commit(second.Publish(Final(second, "Media.mp4"), false, default));
            Equal("generic a\n", File.ReadAllText(Live(a)));
            Equal("generic b\n", File.ReadAllText(Live(b)));
        })),
        ("Output: competing archive creation after media delivery preserves both records and delivered file", () => WithRoot(root =>
        {
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            File.AppendAllText(workspace.StagedArchive, "generic ours\n");
            archive.VerifyNewRecord();
            var delivered = workspace.Publish(Final(workspace, "Media.mp3"), true, default);
            File.WriteAllText(Live(root), "generic external\n");
            var ex = Throws<OutputProcessingException>(() => archive.Commit(delivered));
            Equal(OutputProblem.ArchiveCommitFailed, ex.Problem);
            Equal("Media delivered; archive not saved.", FriendlyDownloadFailure.From(ex).Status);
            Equal("generic external\n", File.ReadAllText(Live(root)));
            Equal("generic ours\n", File.ReadAllText(workspace.StagedArchive));
            Equal("fixture media", File.ReadAllText(delivered));
        })),
        ("Output: externally replaced live archive is detected without overwriting it", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            File.WriteAllText(Live(root), "generic previous\n");
            using var workspace = OutputWorkspace.Create(root, _ => { });
            using var archive = DownloadArchiveTransaction.Open(workspace, Request(root), Storage(root))!;
            File.AppendAllText(workspace.StagedArchive, "generic ours\n");
            var moved = Path.Combine(root, "old-archive.txt");
            File.Move(Live(root), moved);
            File.WriteAllText(Live(root), "generic external\n");
            Throws<OutputProcessingException>(archive.VerifyNewRecord);
            Equal("generic external\n", File.ReadAllText(Live(root)));
            Equal("generic previous\n", File.ReadAllText(moved));
        })),
        ("Output: linked workspace directories are rejected and unknown external files retained", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            using var workspace = OutputWorkspace.Create(root, _ => { });
            var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
            var outsideFile = Path.Combine(outside, "Media.mp3");
            File.WriteAllText(outsideFile, "outside");
            Directory.Delete(workspace.Media);
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe",
                $"/d /c mklink /J \"{workspace.Media}\" \"{outside}\"")
                { UseShellExecute = false, CreateNoWindow = true }) ?? throw new Exception("Junction fixture failed."))
            {
                process.WaitForExit();
                Equal(0, process.ExitCode);
            }
            try
            {
                Throws<IOException>(workspace.PrepareAttempt);
                Equal("outside", File.ReadAllText(outsideFile));
            }
            finally { Directory.Delete(workspace.Media, recursive: false); }
        }))
    ];

    private static StoragePaths Storage(string root) => new(root, root, portable: true);
    private static string Live(string root) => DownloadArchiveTransaction.PreparePath(Storage(root), Request(root));
    private static DownloadRequest Request(string root, bool skip = true) =>
        new("https://example.invalid/fixture", "Media", root, false, skip, false, true, "320 kbps", "Best");
    private static string Final(OutputWorkspace workspace, string name)
    {
        var path = Path.Combine(workspace.Media, name);
        File.WriteAllText(path, "fixture media");
        File.WriteAllText(workspace.FinalSignal, JsonSerializer.Serialize(path) + "\n");
        return path;
    }
    private static void WithRoot(Action<string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "MediaM8-output-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { test(root); }
        finally { Directory.Delete(root, recursive: true); }
    }
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }
    private static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T ex) { return ex; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
