using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaM8;

// Local child-process fixtures; no yt-dlp or network access required.
if (args is ["--playlist-fixture"])
{
    Console.WriteLine("fixture stdout");
    Console.Error.WriteLine("fixture stderr");
    return 0;
}
if (args is ["--playlist-fixture-wait", var readyPath])
{
    File.WriteAllText(readyPath, Environment.ProcessId.ToString());
    Thread.Sleep(TimeSpan.FromSeconds(30));
    return 0;
}

var tests = new (string Name, Action Run)[]
{
    ("Log cleanup: recognize only exact session names and valid calendar dates", () =>
    {
        Equal(true, SessionLogCleanup.IsSessionLogName("MediaM8-20261001-123456.log"));
        foreach (var name in new[] { "MediaM8-20260230-123456.log", "MediaM8-20261001-250000.log",
            "MediaM8-20261001-123456.log.bak", "Other-20261001-123456.log", "MediaM8-20261001-123456.txt",
            @"..\MediaM8-20261001-123456.log", "MediaM8-2026101-123456.log" })
            Equal(false, SessionLogCleanup.IsSessionLogName(name));
    }),
    ("Log cleanup: preview is non-destructive and selects only old direct session files", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.GetDirectoryName(path)!;
        var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        string Fixture(string name, DateTime stamp)
        {
            var file = Path.Combine(logs, name);
            File.WriteAllText(file, name);
            File.SetLastWriteTimeUtc(file, stamp);
            return file;
        }
        var old = Fixture("MediaM8-20261001-010000.log", now.AddDays(-31));
        var current = Fixture("MediaM8-20261001-020000.log", now.AddDays(-40));
        var boundary = Fixture("MediaM8-20261001-030000.log", now.AddDays(-30));
        var recent = Fixture("MediaM8-20261001-040000.log", now.AddDays(-1));
        var unrelated = Fixture("unrelated.log", now.AddDays(-90));
        var nested = Directory.CreateDirectory(Path.Combine(logs, "MediaM8-20261001-050000.log")).FullName;
        var child = Path.Combine(nested, "MediaM8-20261001-060000.log");
        File.WriteAllText(child, "child");
        File.SetLastWriteTimeUtc(child, now.AddDays(-90));
        File.WriteAllText(path, "queue");
        var plan = SessionLogCleanup.Preview(logs, current, now);
        Equal(1, plan.Candidates.Count);
        Equal(Path.GetFileName(old), plan.Candidates[0].Name);
        Equal(5, plan.NotSelected);
        Equal(0, plan.InspectionFailures.Count);
        Equal(true, File.Exists(old)); // cancel is simply not executing the plan
        var result = SessionLogCleanup.Execute(plan);
        Equal(1, result.Removed);
        Equal(0, result.Skipped);
        Equal(0, result.Failed);
        Equal(false, File.Exists(old));
        foreach (var file in new[] { current, boundary, recent, unrelated, child, path })
            Equal(true, File.Exists(file));
    })),
    ("Log cleanup: active writer and reader allowing deletion are still preserved", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var logs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path)!, "logs")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var writerPath = Path.Combine(logs, "MediaM8-20261001-010000.log");
        var readerPath = Path.Combine(logs, "MediaM8-20261001-020000.log");
        foreach (var file in new[] { writerPath, readerPath })
        {
            File.WriteAllText(file, "held");
            File.SetLastWriteTimeUtc(file, now.AddDays(-40));
        }
        using var writer = new FileStream(writerPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        using var reader = new FileStream(readerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var plan = SessionLogCleanup.Preview(logs, Path.Combine(logs, "current.log"), now);
        Equal(2, plan.Candidates.Count);
        var result = SessionLogCleanup.Execute(plan);
        Equal(0, result.Removed);
        Equal(2, result.Skipped);
        Equal(0, result.Failed);
        Equal(true, File.Exists(writerPath));
        Equal(true, File.Exists(readerPath));
    })),
    ("Log cleanup: confirmed snapshot skips changed or missing files and never adds new candidates", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var logs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path)!, "logs")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        string Fixture(string name)
        {
            var file = Path.Combine(logs, name);
            File.WriteAllText(file, "old");
            File.SetLastWriteTimeUtc(file, now.AddDays(-40));
            return file;
        }
        var changed = Fixture("MediaM8-20261001-010000.log");
        var missing = Fixture("MediaM8-20261001-020000.log");
        var unchanged = Fixture("MediaM8-20261001-030000.log");
        var plan = SessionLogCleanup.Preview(logs, Path.Combine(logs, "current.log"), now);
        File.AppendAllText(changed, "new content");
        File.SetLastWriteTimeUtc(changed, now.AddDays(-40));
        File.Delete(missing);
        var newFile = Fixture("MediaM8-20261001-040000.log");
        var result = SessionLogCleanup.Execute(plan);
        Equal(1, result.Removed);
        Equal(2, result.Skipped);
        Equal(0, result.Failed);
        Equal(true, File.Exists(changed));
        Equal(true, File.Exists(newFile));
        Equal(false, File.Exists(unchanged));
    })),
    ("Log cleanup: read-only failure is reported without modifying file attributes or contents", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var logs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(path)!, "logs")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var file = Path.Combine(logs, "MediaM8-20261001-010000.log");
        File.WriteAllText(file, "keep");
        File.SetLastWriteTimeUtc(file, now.AddDays(-40));
        File.SetAttributes(file, FileAttributes.ReadOnly);
        try
        {
            var plan = SessionLogCleanup.Preview(logs, Path.Combine(logs, "current.log"), now);
            Equal(1, plan.Candidates.Count);
            var result = SessionLogCleanup.Execute(plan);
            Equal(0, result.Removed);
            Equal(0, result.Skipped);
            Equal(1, result.Failed);
            Equal("keep", File.ReadAllText(file));
            Equal(true, (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0);
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
    })),
    ("Log cleanup: refuse a replaced logs directory", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.GetDirectoryName(path)!;
        var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var name = "MediaM8-20261001-010000.log";
        File.WriteAllText(Path.Combine(logs, name), "old");
        File.SetLastWriteTimeUtc(Path.Combine(logs, name), now.AddDays(-40));
        var plan = SessionLogCleanup.Preview(logs, Path.Combine(logs, "current.log"), now);
        Directory.Move(logs, Path.Combine(root, "old-logs"));
        Directory.CreateDirectory(logs);
        var replacement = Path.Combine(logs, name);
        File.WriteAllText(replacement, "unrelated replacement");
        File.SetLastWriteTimeUtc(replacement, now.AddDays(-40));
        Throws<IOException>(() => SessionLogCleanup.Execute(plan));
        Equal("unrelated replacement", File.ReadAllText(replacement));
        Equal("old", File.ReadAllText(Path.Combine(root, "old-logs", name)));
    })),
    ("Log cleanup: directory junctions are not followed", () => WithQueueFile(path =>
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.GetDirectoryName(path)!;
        var logs = Directory.CreateDirectory(Path.Combine(root, "logs")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        var now = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var target = Path.Combine(outside, "MediaM8-20261001-010000.log");
        File.WriteAllText(target, "outside");
        File.SetLastWriteTimeUtc(target, now.AddDays(-40));
        var junction = Path.Combine(logs, "MediaM8-20261001-020000.log");
        // NTFS directory junctions do not require symbolic-link privileges.
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe",
            $"/d /c mklink /J \"{junction}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true })
            ?? throw new Exception("Could not start junction fixture."))
        {
            process.WaitForExit();
            Equal(0, process.ExitCode);
        }
        try
        {
            Equal(true, (File.GetAttributes(junction) & FileAttributes.ReparsePoint) != 0);
            var plan = SessionLogCleanup.Preview(logs, Path.Combine(logs, "current.log"), now);
            Equal(0, plan.Candidates.Count);
            Equal(1, plan.NotSelected);
            Equal(0, plan.InspectionFailures.Count);
            Throws<IOException>(() => SessionLogCleanup.Preview(junction, Path.Combine(junction, "current.log"), now));
            Equal("outside", File.ReadAllText(target));
        }
        finally { Directory.Delete(junction, recursive: false); }
    })),
    ("History CSV: stable columns, UTC timestamp, formats and historical outcome", () =>
    {
        var date = new DateTimeOffset(2026, 11, 30, 13, 30, 0, TimeSpan.FromHours(1));
        var entry = new DownloadHistoryEntry(date, Request("title"), DownloadQueueState.CompletedWithSkips, null);
        var video = entry with { Request = entry.Request with { DownloadAsMp3 = false, VideoQuality = "1080p" }, State = DownloadQueueState.Failed };
        using var writer = new StringWriter();
        DownloadHistoryCsv.Write(writer, [entry, video]);
        var rows = writer.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Equal(3, rows.Length);
        Equal("\"RecordedAtUtc\",\"Outcome\",\"Title\",\"SourceUrl\",\"Format\",\"Quality\",\"Destination\",\"Verification\"", rows[0]);
        Equal("\"2026-11-30T12:30:00.0000000+00:00\",\"With skips\",\"title\",\"https://example.invalid/title\",\"MP3\",\"Best (VBR 0)\",\"fixture-folder\",\"Recorded outcome only; output files have not been verified.\"", rows[1]);
        Equal(true, rows[2].Contains("\"Failed\""));
        Equal(true, rows[2].Contains("\"Video\",\"1080p\""));
    }),
    ("History CSV: commas, quotes, Unicode and multiline fields", () =>
    {
        var entry = new DownloadHistoryEntry(DateTimeOffset.UnixEpoch,
            Request("a") with { DisplayName = "München, \"film\"\r\nnext", Folder = "folder,other" }, DownloadQueueState.Completed, null);
        using var writer = new StringWriter();
        DownloadHistoryCsv.Write(writer, [entry]);
        Equal(true, writer.ToString().Contains("\"München, \"\"film\"\"\r\nnext\""));
        Equal(true, writer.ToString().Contains("\"folder,other\""));
        Equal(true, writer.ToString().EndsWith("\r\n", StringComparison.Ordinal));
    }),
    ("History CSV: neutralize formula-like fields, including whitespace and controls", () =>
    {
        foreach (var value in new[] { "=1+1", "+1", "-1", "@SUM(A1)", "  =1", "\tvalue", "\rvalue", "\nvalue", "\uFEFF=1", "＝1", "＋1", "－1", "＠1" })
        {
            var request = Request("a") with { DisplayName = value, Folder = value, AudioQuality = value };
            using var writer = new StringWriter();
            DownloadHistoryCsv.Write(writer, [new(DateTimeOffset.UnixEpoch, request, DownloadQueueState.Completed, null)]);
            var escaped = "\"'" + value + "\"";
            Equal(3, writer.ToString().Split(escaped, StringSplitOptions.None).Length - 1);
            Equal(value, request.DisplayName);
        }
        var normal = Request("normal") with { DisplayName = "A + B", Folder = @"C:\Media" };
        using var safeWriter = new StringWriter();
        DownloadHistoryCsv.Write(safeWriter, [new(DateTimeOffset.UnixEpoch, normal, DownloadQueueState.Completed, null)]);
        Equal(true, safeWriter.ToString().Contains("\"A + B\""));
        Equal(true, safeWriter.ToString().Contains("\"C:\\Media\""));
    }),
    ("History CSV: exact filtered snapshot order and repeated requests", () =>
    {
        var entry = new DownloadHistoryEntry(DateTimeOffset.UnixEpoch, Request("match"), DownloadQueueState.Completed, null);
        var newer = entry with { RecordedAtUtc = entry.RecordedAtUtc.AddSeconds(1), Request = Request("match-new") };
        var hidden = entry with { State = DownloadQueueState.Failed, Request = Request("hidden") };
        var visible = DownloadHistoryFilter.Apply([entry, hidden, entry, newer], "match", DownloadQueueState.Completed);
        using var writer = new StringWriter();
        DownloadHistoryCsv.Write(writer, visible);
        var rows = writer.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Equal(4, rows.Length);
        Equal(true, rows[1].Contains("\"match-new\""));
        Equal(rows[2], rows[3]);
        Equal(false, writer.ToString().Contains("hidden"));
    }),
    ("History CSV: UTF-8 BOM, explicit replacement and history unchanged", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        var entry = new DownloadHistoryEntry(DateTimeOffset.UnixEpoch, Request("a") with { DisplayName = "één" }, DownloadQueueState.Completed, null);
        Equal<string?>(null, store.Record(entry));
        var before = File.ReadAllText(path);
        var destination = Path.Combine(Path.GetDirectoryName(path)!, "history.csv");
        DownloadHistoryCsv.Save(destination, [entry], overwrite: false);
        var bytes = File.ReadAllBytes(destination);
        Equal(true, bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }));
        Equal(true, File.ReadAllText(destination).Contains("één"));
        Throws<IOException>(() => DownloadHistoryCsv.Save(destination, [], overwrite: false));
        Equal(true, bytes.SequenceEqual(File.ReadAllBytes(destination)));
        DownloadHistoryCsv.Save(destination, [], overwrite: true);
        Equal(1, File.ReadAllLines(destination).Length);
        Equal(before, File.ReadAllText(path));
        Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, ".MediaM8-export-*.tmp").Length);
    })),
    ("History CSV: invalid destination and failed encoding leave existing data intact", () => WithQueueFile(path =>
    {
        File.WriteAllText(path, "existing history");
        var dir = Path.GetDirectoryName(path)!;
        var destination = Path.Combine(dir, "existing.csv");
        File.WriteAllText(destination, "existing export");
        var bad = new DownloadHistoryEntry(DateTimeOffset.UnixEpoch, Request("a") with { DisplayName = "\uD800" }, DownloadQueueState.Completed, null);
        Throws<ArgumentException>(() => DownloadHistoryCsv.Save(path, [], overwrite: true));
        Throws<System.Text.EncoderFallbackException>(() => DownloadHistoryCsv.Save(destination, [bad], overwrite: true));
        Equal("existing history", File.ReadAllText(path));
        Equal("existing export", File.ReadAllText(destination));
        Throws<DirectoryNotFoundException>(() => DownloadHistoryCsv.Save(Path.Combine(dir, "missing", "out.csv"), [], overwrite: false));
        Equal(0, Directory.GetFiles(dir, ".MediaM8-export-*.tmp").Length);
    })),
    ("History filter: case-insensitive trimmed title or URL search only", () =>
    {
        var date = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var title = new DownloadHistoryEntry(date, Request("a") with { DisplayName = "Mainzel Royal" }, DownloadQueueState.Completed, null);
        var url = new DownloadHistoryEntry(date, Request("MAINZEL-athletik") with { DisplayName = "Sport" }, DownloadQueueState.Failed, null);
        var other = new DownloadHistoryEntry(date, Request("b") with { Folder = "mainzel", DisplayName = "Other" }, DownloadQueueState.Stopped, "mainzel");
        var result = DownloadHistoryFilter.Apply([title, url, other], "  MAINZEL  ", null);
        Equal(2, result.Length);
        Equal(url, result[0]);
        Equal(title, result[1]);
        Equal(1, DownloadHistoryFilter.Apply([title, url, other], "royal", null).Length);
        Equal(0, DownloadHistoryFilter.Apply([title, url, other], "missing", null).Length);
    }),
    ("History filter: every recorded outcome stays distinct and combines with search", () =>
    {
        var date = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var outcomes = new[] { DownloadQueueState.Completed, DownloadQueueState.CompletedWithSkips,
            DownloadQueueState.Skipped, DownloadQueueState.Failed, DownloadQueueState.Stopped };
        Equal(string.Join(",", outcomes), string.Join(",", DownloadHistoryFilter.Outcomes));
        var entries = outcomes.Select(state => new DownloadHistoryEntry(date, Request("match"), state, null)).ToArray();
        foreach (var state in outcomes)
        {
            var result = DownloadHistoryFilter.Apply(entries, "MATCH", state);
            Equal(1, result.Length);
            Equal(state, result[0].State);
            Equal(0, DownloadHistoryFilter.Apply(entries, "absent", state).Length);
        }
        Equal(outcomes.Length, DownloadHistoryFilter.Apply(entries, "", null).Length);
    }),
    ("History filter: newest first, stable ties and repeated attempts", () =>
    {
        var date = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var early = new DownloadHistoryEntry(date, Request("same"), DownloadQueueState.Failed, null);
        var latest = early with { RecordedAtUtc = date.AddMinutes(2), State = DownloadQueueState.Completed };
        var tie = latest with { State = DownloadQueueState.Stopped };
        var entries = new[] { latest, early, tie, tie };
        var result = DownloadHistoryFilter.Apply(entries, "same", null);
        Equal(4, result.Length);
        Equal(tie, result[0]);
        Equal(tie, result[1]);
        Equal(latest, result[2]);
        Equal(early, result[3]);
        Equal(latest, entries[0]);
        Equal(early, entries[1]);
    }),
    ("History filter: empty history, no match and reset", () =>
    {
        var entry = new DownloadHistoryEntry(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
            Request("fixture"), DownloadQueueState.Completed, null);
        Equal(0, DownloadHistoryFilter.Apply([], "", null).Length);
        Equal(0, DownloadHistoryFilter.Apply([entry], "missing", null).Length);
        Equal(0, DownloadHistoryFilter.Apply([entry], "", DownloadQueueState.Failed).Length);
        Equal(entry, DownloadHistoryFilter.Apply([entry], " \t ", null).Single());
    }),
    ("History filter: stored records and bytes remain unchanged", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        var date = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        var first = new DownloadHistoryEntry(date, Request("first"), DownloadQueueState.Completed, null);
        var second = new DownloadHistoryEntry(date.AddMinutes(1), Request("second"), DownloadQueueState.Failed, "failure");
        Equal<string?>(null, store.Record(first));
        Equal<string?>(null, store.Record(second));
        var bytes = File.ReadAllText(path);
        Equal<string?>(null, store.Read(out var entries));
        Equal(first, DownloadHistoryFilter.Apply(entries, "first", DownloadQueueState.Completed).Single());
        Equal(0, DownloadHistoryFilter.Apply(entries, "missing", null).Length);
        Equal(second, DownloadHistoryFilter.Apply(entries, "", null)[0]);
        Equal(bytes, File.ReadAllText(path));
        Equal<string?>(null, store.Read(out var unchanged));
        Equal(first, unchanged[0]);
        Equal(second, unchanged[1]);
    })),
    ("Bulk links: trim, ignore empty lines and preserve input order", () =>
    {
        var input = BulkLinkQueue.Parse(" \r\n https://example.invalid/a \r\n\nhttp://example.invalid/b\nhttps://example.invalid/a\r");
        Equal(true, input.CanAdd);
        Equal("https://example.invalid/a|http://example.invalid/b|https://example.invalid/a", string.Join("|", input.Links));
        Equal(0, input.InvalidLines.Count);
    }),
    ("Bulk links: invalid line numbers and empty input", () =>
    {
        var input = BulkLinkQueue.Parse("\nhttps://example.invalid/a\nnot a link\nftp://example.invalid/a\n\nhttps://example.invalid/b extra\nhttps://example.invalid/c");
        Equal(false, input.CanAdd);
        Equal("3,4,6", string.Join(",", input.InvalidLines));
        Equal(2, input.Links.Count);
        Equal(false, BulkLinkQueue.Parse(" \r\n\t").CanAdd);
        Equal(false, BulkLinkQueue.Parse("https://example.invalid\\path").CanAdd);
        Equal(false, BulkLinkQueue.Parse("https://").CanAdd);
    }),
    ("Bulk links: reject concatenated web addresses without changing valid query URLs", () =>
    {
        var input = BulkLinkQueue.Parse("https://example.invalid/video-100https://example.invalid/video-200\nhttps://example.invalid/ok\nhttp://example.invalid/aHTTP://example.invalid/b");
        Equal(false, input.CanAdd);
        Equal("1,3", string.Join(",", input.InvalidLines));
        var queue = new DownloadQueueModel();
        Throws<ArgumentException>(() => BulkLinkQueue.Add(queue, input, Request("snapshot"), (_, _) => true));
        Equal(0, queue.Items.Count);
        foreach (var url in new[] {
            "https://example.invalid/watch?next=https://example.invalid/video",
            "https://example.invalid/watch#https://example.invalid/video",
            "https://example.invalid/path/https%3A%2F%2Fexample.invalid"
        })
        {
            var valid = BulkLinkQueue.Parse(url);
            Equal(true, valid.CanAdd);
            Equal(url, valid.Links[0]);
        }
    }),
    ("Bulk links: invalid input never mutates queue or prompts for duplicates", () =>
    {
        var q = new DownloadQueueModel();
        var original = q.Enqueue(Request("a"));
        var changes = 0;
        q.Changed += (_, _) => changes++;
        Throws<ArgumentException>(() => BulkLinkQueue.Add(q,
            BulkLinkQueue.Parse("https://example.invalid/a\ninvalid"), Request("snapshot"),
            (_, _) => throw new Exception("Unexpected confirmation")));
        Throws<ArgumentException>(() => BulkLinkQueue.Add(q,
            BulkLinkQueue.Parse(" "), Request("snapshot"), (_, _) => true));
        Equal(1, q.Items.Count);
        Equal(original, q.Items[0]);
        Equal(0, changes);
    }),
    ("Bulk links: snapshot settings and append order while paused", () =>
    {
        var q = new DownloadQueueModel();
        var existing = q.Enqueue(Request("first"));
        q.SetPaused(true);
        var snapshot = Request("snapshot") with { DownloadAsMp3 = false, VideoQuality = "1080p",
            DownloadPlaylist = true, SkipPreviouslyDownloaded = false, OpenFolderWhenFinished = true };
        var result = BulkLinkQueue.Add(q, BulkLinkQueue.Parse("https://example.invalid/b\nhttps://example.invalid/c"),
            snapshot, (_, _) => throw new Exception("Unexpected duplicate"));
        Equal(2, result.Accepted.Count);
        Equal(0, result.Declined);
        Equal(true, q.IsPaused);
        Equal(existing, q.Items[0]);
        Equal(snapshot with { Url = "https://example.invalid/b", DisplayName = "https://example.invalid/b" }, q.Items[1].Request);
        Equal(snapshot with { Url = "https://example.invalid/c", DisplayName = "https://example.invalid/c" }, q.Items[2].Request);
        Equal(DownloadQueueState.Pending, q.Items[2].State);
    }),
    ("Bulk links: pending, active and intra-batch duplicates use existing confirmation", () =>
    {
        var q = new DownloadQueueModel();
        var active = q.Enqueue(Request("active"));
        q.SetState(active, DownloadQueueState.Downloading);
        var pending = q.Enqueue(Request("pending"));
        var confirmations = new List<int>();
        var positions = new List<int>();
        var result = BulkLinkQueue.Add(q, BulkLinkQueue.Parse(
            "https://example.invalid/active\nhttps://example.invalid/pending\nhttps://example.invalid/new\nhttps://example.invalid/new"),
            Request("snapshot"), (duplicate, position) =>
            {
                confirmations.Add(duplicate.Id);
                positions.Add(position);
                return duplicate.Id == pending.Id;
            });
        Equal(2, result.Accepted.Count);
        Equal(2, result.Declined);
        Equal("1,2,4", string.Join(",", confirmations));
        Equal("1,2,4", string.Join(",", positions));
        Equal("https://example.invalid/pending", result.Accepted[0].Request.Url);
        Equal("https://example.invalid/new", result.Accepted[1].Request.Url);
        Equal(active, q.Items[0]);
        Equal(DownloadQueueState.Downloading, active.State);
        Equal(false, q.IsPaused);
    }),
    ("Bulk links: terminal entries do not cause duplicate prompts and all declined is non-destructive", () =>
    {
        var q = new DownloadQueueModel();
        var finished = q.Enqueue(Request("a"));
        q.SetState(finished, DownloadQueueState.Completed);
        var first = BulkLinkQueue.Add(q, BulkLinkQueue.Parse("https://example.invalid/a"),
            Request("snapshot"), (_, _) => throw new Exception("Unexpected confirmation"));
        Equal(1, first.Accepted.Count);
        var changes = 0;
        q.Changed += (_, _) => changes++;
        var second = BulkLinkQueue.Add(q, BulkLinkQueue.Parse("https://example.invalid/a\nhttps://example.invalid/a"),
            Request("snapshot"), (_, _) => false);
        Equal(0, second.Accepted.Count);
        Equal(2, second.Declined);
        Equal(2, q.Items.Count);
        Equal(0, changes);
    }),
    ("Recovery: bounded native retry options and no silent fragment skipping", () =>
    {
        var arguments = new List<string>();
        DownloadNetworkRecovery.AddNativeOptions(arguments);
        Equal("--retries|10|--fragment-retries|10|--extractor-retries|3|--abort-on-unavailable-fragments",
            string.Join("|", arguments));
    }),
    ("Recovery: explicit transient terminal network errors", () =>
    {
        foreach (var line in new[] {
            "ERROR: unable to download video data: [WinError 10054] Connection reset by peer",
            "ERROR: [youtube] abc: Unable to download webpage: The read operation timed out",
            "ERROR: unable to download video data: HTTP Error 503: Service Unavailable",
            "ERROR: [download] Got error: network is unreachable" })
        {
            var evidence = new NetworkRecoveryEvidence();
            evidence.Observe(line);
            Equal(true, evidence.CanRetry);
        }
    }),
    ("Recovery: permanent, ambiguous and unrelated messages do not retry", () =>
    {
        foreach (var line in new[] {
            "[download] Destination: connection reset.mp3",
            "WARNING: unable to download webpage: connection reset",
            "ERROR: unable to download video data: HTTP Error 403: Forbidden",
            "ERROR: unable to download video data: HTTP Error 429: Too Many Requests",
            "ERROR: unable to download webpage: certificate verify failed",
            "ERROR: unable to download webpage: no such host",
            "ERROR: unable to download video data: permission denied (connection reset)",
            "ERROR: [Errno 28] No space left on device",
            "ERROR: Unsupported URL", "ERROR: Sign in to confirm your age",
            "ERROR: 'NoneType' object has no attribute 'split'", "ERROR: unknown timeout" })
        {
            var evidence = new NetworkRecoveryEvidence();
            evidence.Observe(line);
            Equal(false, evidence.CanRetry);
        }
    }),
    ("Recovery: mixed errors or post-processing prevent retry", () =>
    {
        const string network = "ERROR: unable to download video data: connection reset";
        foreach (var blocker in new[] { "ERROR: Unknown fatal error",
            DownloadProgressParser.Marker + "postprocess|{}", "[Merger] Merging formats",
            "[ExtractAudio] Destination: output.mp3" })
        {
            var evidence = new NetworkRecoveryEvidence();
            evidence.Observe(network);
            evidence.Observe(blocker);
            for (var i = 0; i < 40; i++) evidence.Observe("ordinary log line");
            Equal(false, evidence.CanRetry);
        }
    }),
    ("Recovery: one retry returns actual successful result", () =>
    {
        var attempts = 0;
        var waits = 0;
        var notices = 0;
        var result = DownloadNetworkRecovery.RunAsync(
            () => Task.FromResult(++attempts == 1
                ? new DownloadProcessResult(1, "network", false, 0, true)
                : new DownloadProcessResult(0, "done", false, 0)),
            (delay, _) => { Equal(TimeSpan.FromSeconds(5), delay); waits++; return Task.CompletedTask; },
            _ => notices++, CancellationToken.None).GetAwaiter().GetResult();
        Equal(2, attempts);
        Equal(1, waits);
        Equal(1, notices);
        Equal(0, result.ExitCode);
        Equal("done", result.TechnicalDetails);
    }),
    ("Recovery: exhausted attempts preserve final cause and log initial diagnostics", () =>
    {
        var attempts = 0;
        string? initialDetails = null;
        var result = DownloadNetworkRecovery.RunAsync(
            () => Task.FromResult(new DownloadProcessResult(1, $"attempt {++attempts}", false, 0, true)),
            (_, _) => Task.CompletedTask, initial => initialDetails = initial.TechnicalDetails,
            CancellationToken.None).GetAwaiter().GetResult();
        Equal(2, attempts);
        Equal(1, result.ExitCode);
        Equal("attempt 1", initialDetails);
        Equal("attempt 2", result.TechnicalDetails);
    }),
    ("Recovery: split stderr prefix and exhausted native retry evidence", () =>
    {
        var evidence = new NetworkRecoveryEvidence();
        evidence.Observe("ERROR:");
        Equal(false, evidence.CanRetry);
        evidence.Observe("[download] Destination: file.mp3", standardError: false);
        evidence.Observe("[download] Got error: The read operation timed out. Giving up after 10 retries");
        Equal(true, evidence.CanRetry);

        var standalone = new NetworkRecoveryEvidence();
        standalone.Observe("[download] Got error: connection reset. Retrying (1/10)...");
        Equal(false, standalone.CanRetry);
        standalone.Observe("[download] Got error: connection reset. Giving up after 10 retries");
        Equal(true, standalone.CanRetry);
    }),
    ("Recovery: unpaired prefix, stdout text and storage exceptions fail closed", () =>
    {
        var stdout = new NetworkRecoveryEvidence();
        stdout.Observe("ERROR: unable to download video data: connection reset", standardError: false);
        Equal(false, stdout.CanRetry);
        var evidence = new NetworkRecoveryEvidence();
        evidence.Observe("ERROR: unable to download video data: connection reset");
        evidence.Observe("ERROR:");
        Equal(false, evidence.CanRetry);
        evidence.Observe("unexpected error");
        Equal(false, evidence.CanRetry);
        var storage = new NetworkRecoveryEvidence();
        storage.Observe("ERROR: unable to download video data: connection reset");
        storage.Observe("PermissionError: [Errno 13] Permission denied");
        Equal(false, storage.CanRetry);
    }),
    ("Recovery: success, archive skip and permanent failure do not restart", () =>
    {
        foreach (var initial in new[] { new DownloadProcessResult(0, "done", false, 0),
            new DownloadProcessResult(0, "skip", true, 1),
            new DownloadProcessResult(1, "permanent", false, 0) })
        {
            var attempts = 0;
            var result = DownloadNetworkRecovery.RunAsync(
                () => { attempts++; return Task.FromResult(initial); },
                (_, _) => throw new Exception("Unexpected wait"),
                _ => throw new Exception("Unexpected retry"), CancellationToken.None).GetAwaiter().GetResult();
            Equal(1, attempts);
            Equal(initial, result);
        }
    }),
    ("Recovery: cancellation before start or during delay prevents restart", () =>
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Throws<OperationCanceledException>(() => DownloadNetworkRecovery.RunAsync(
            () => throw new Exception("Unexpected attempt"), (_, _) => Task.CompletedTask,
            _ => { }, cancelled.Token).GetAwaiter().GetResult());

        using var waiting = new CancellationTokenSource();
        var attempts = 0;
        Throws<OperationCanceledException>(() => DownloadNetworkRecovery.RunAsync(
            () => { attempts++; return Task.FromResult(new DownloadProcessResult(1, "network", false, 0, true)); },
            (_, token) => { waiting.Cancel(); return Task.FromCanceled(token); },
            _ => { }, waiting.Token).GetAwaiter().GetResult());
        Equal(1, attempts);
    }),
    ("Recovery: cancellation during an attempt overrides process outcome", () =>
    {
        using var cancellation = new CancellationTokenSource();
        var attempts = 0;
        Throws<OperationCanceledException>(() => DownloadNetworkRecovery.RunAsync(
            () => { attempts++; cancellation.Cancel(); return Task.FromResult(new DownloadProcessResult(0, "done", false, 0)); },
            (_, _) => throw new Exception("Unexpected wait"), _ => { }, cancellation.Token).GetAwaiter().GetResult());
        Equal(1, attempts);
    }),
    ("Progress: bytes, speed and ETA", () =>
    {
        var p = Progress("download", """{"status":"downloading","downloaded_bytes":250,"total_bytes":1000,"speed":125,"eta":6}""");
        Equal(DownloadPhase.Downloading, p.Phase);
        Equal<double?>(25, p.Percentage);
        Equal<long?>(250, p.DownloadedBytes);
        Equal<long?>(1000, p.TotalBytes);
        Equal<double?>(125, p.SpeedBytesPerSecond);
        Equal<int?>(6, p.EtaSeconds);
    }),
    ("Progress: estimated bytes", () => Equal<double?>(50, Progress("download", """{"downloaded_bytes":500,"total_bytes_estimate":1000}""").Percentage)),
    ("Progress: fragments", () => Equal<double?>(30, Progress("download", """{"fragment_index":3,"fragment_count":10}""").Percentage)),
    ("Progress: fallback percentage clamped", () => Equal<double?>(100, Progress("download", """{"_percent":120}""").Percentage)),
    ("Progress: missing totals", () => Equal<double?>(null, Progress("download", """{"status":"downloading","downloaded_bytes":50}""").Percentage)),
    ("Progress: finished and post-processing", () =>
    {
        Equal<double?>(100, Progress("download", """{"status":"finished"}""").Percentage);
        Equal(DownloadPhase.Processing, Progress("postprocess", """{"status":"started"}""").Phase);
    }),
    ("Progress: unrelated or malformed lines", () =>
    {
        Equal(false, DownloadProgressParser.TryParse("ordinary log output", out _));
        Equal(false, DownloadProgressParser.TryParse(DownloadProgressParser.Marker + "download|{broken", out _));
    }),
    ("Queue: FIFO and state", () =>
    {
        var q = new DownloadQueueModel();
        var a = q.Enqueue(Request("a"));
        var b = q.Enqueue(Request("b"));
        Equal(2, q.PendingCount);
        Equal(a, q.GetNextPending());
        q.SetState(a, DownloadQueueState.Downloading);
        Equal(b, q.GetNextPending());
        q.SetState(a, DownloadQueueState.Completed, "done");
        Equal("done", a.StatusDetail);
        Equal(1, q.PendingCount);
    }),
    ("Queue: reorder pending, preserve active", () =>
    {
        var q = new DownloadQueueModel();
        var a = q.Enqueue(Request("a"));
        var b = q.Enqueue(Request("b"));
        var c = q.Enqueue(Request("c"));
        q.SetState(a, DownloadQueueState.Downloading);
        Equal(false, q.MovePending(a.Id, 1));
        Equal(false, q.CanMovePending(b.Id, -1));
        Equal(true, q.MovePending(c.Id, -1));
        Equal(c, q.GetNextPending());
        Equal(a, q.Items[0]);
        Equal(true, q.MovePending(c.Id, 1));
        Equal(b, q.GetNextPending());
    }),
    ("Queue: retry only failed/stopped", () =>
    {
        var q = new DownloadQueueModel();
        var a = q.Enqueue(Request("a"));
        Equal<DownloadQueueItem?>(null, q.Retry(a.Id));
        q.SetState(a, DownloadQueueState.Failed);
        var retry = q.Retry(a.Id) ?? throw new Exception("Missing retry.");
        Equal(a.Request, retry.Request);
        Equal(true, retry.Id != a.Id);
        Equal(DownloadQueueState.Pending, retry.State);
        Equal(DownloadQueueState.Failed, a.State);
        q.SetState(retry, DownloadQueueState.Stopped);
        Equal(true, q.Retry(retry.Id) is not null);
        q.SetState(a, DownloadQueueState.Completed);
        Equal<DownloadQueueItem?>(null, q.Retry(a.Id));
    }),
    ("Queue duplicate: pending and downloading, not terminal states", () =>
    {
        var q = new DownloadQueueModel();
        var request = Request("same");
        var item = q.TryEnqueue(request)!;
        Equal(item, q.FindDuplicate(request));
        q.SetState(item, DownloadQueueState.Downloading);
        Equal(item, q.FindDuplicate(request));
        foreach (var terminal in new[] { DownloadQueueState.Completed, DownloadQueueState.CompletedWithSkips,
                     DownloadQueueState.Skipped, DownloadQueueState.Failed, DownloadQueueState.Stopped })
        {
            q.SetState(item, terminal);
            Equal<DownloadQueueItem?>(null, q.FindDuplicate(request));
        }
    }),
    ("Queue duplicate: decline is non-destructive and approval adds one item", () =>
    {
        var q = new DownloadQueueModel();
        var request = Request("same");
        var existing = q.TryEnqueue(request)!;
        var changed = 0;
        var prompts = 0;
        q.Changed += (_, _) => changed++;
        Equal<DownloadQueueItem?>(null, q.TryEnqueue(request));
        Equal<DownloadQueueItem?>(null, q.TryEnqueue(request, match =>
        {
            Equal(existing, match);
            prompts++;
            return false;
        }));
        Equal(0, changed);
        Equal(1, q.Items.Count);
        Equal(true, q.TryEnqueue(request, match =>
        {
            Equal(existing, match);
            prompts++;
            return true;
        }) is not null);
        Equal(2, q.Items.Count);
        Equal(1, changed);
        Equal(2, prompts);
    }),
    ("Queue duplicate: compare actual download settings", () =>
    {
        var q = new DownloadQueueModel();
        var request = Request("same");
        var existing = q.TryEnqueue(request)!;
        Equal(existing, q.FindDuplicate(request with { DisplayName = "New title", OpenFolderWhenFinished = false,
            VideoQuality = "720p" }));
        foreach (var different in new[] {
            request with { Url = request.Url + "?v=1" },
            request with { Url = request.Url.ToUpperInvariant() },
            request with { Folder = "different-folder" },
            request with { DownloadPlaylist = true },
            request with { SkipPreviouslyDownloaded = false },
            request with { DownloadAsMp3 = false },
            request with { AudioQuality = "128 kbps" } })
            Equal<DownloadQueueItem?>(null, q.FindDuplicate(different));
        var video = request with { DownloadAsMp3 = false, VideoQuality = "720p" };
        var v = q.TryEnqueue(video)!;
        Equal(v, q.FindDuplicate(video with { AudioQuality = "320 kbps" }));
        Equal<DownloadQueueItem?>(null, q.FindDuplicate(video with { VideoQuality = "480p" }));
    }),
    ("Queue duplicate: conservative URL and normalized destination comparison", () =>
    {
        var q = new DownloadQueueModel();
        var folder = Path.Combine(Path.GetTempPath(), "MediaM8-fixture");
        var request = Request("same") with { Folder = folder };
        var item = q.TryEnqueue(request)!;
        Equal(item, q.FindDuplicate(request with { Url = " " + request.Url + " ",
            Folder = Path.Combine(folder, ".") + Path.DirectorySeparatorChar }));
        if (OperatingSystem.IsWindows())
            Equal(item, q.FindDuplicate(request with { Folder = folder.ToUpperInvariant() }));
        Equal<DownloadQueueItem?>(null, q.FindDuplicate(request with { Url = request.Url + "#fragment" }));
    }),
    ("Queue duplicate: retry uses the same explicit confirmation", () =>
    {
        var q = new DownloadQueueModel();
        var request = Request("same");
        var failed = q.TryEnqueue(request)!;
        q.SetState(failed, DownloadQueueState.Failed);
        var pending = q.Retry(failed.Id)!;
        Equal<DownloadQueueItem?>(null, q.Retry(failed.Id));
        Equal<DownloadQueueItem?>(null, q.Retry(failed.Id, match => false));
        Equal(2, q.Items.Count);
        Equal(true, q.Retry(failed.Id, match => match == pending) is not null);
        Equal(3, q.Items.Count);
        Equal(DownloadQueueState.Failed, failed.State);
    }),
    ("Queue duplicate: restored pending request is detected", () => WithQueueFile(path =>
    {
        var request = Request("restored");
        using (var store = new QueueStore(path))
        {
            var queue = new DownloadQueueModel();
            Equal<string?>(null, store.LoadInto(queue));
            queue.TryEnqueue(request);
            Equal<string?>(null, store.Save(queue));
        }
        using var reopened = new QueueStore(path);
        var restored = new DownloadQueueModel();
        Equal<string?>(null, reopened.LoadInto(restored));
        Equal(true, restored.IsPaused);
        Equal<DownloadQueueItem?>(null, restored.TryEnqueue(request));
        Equal(1, restored.PendingCount);
        Equal(true, restored.TryEnqueue(request, _ => true) is not null);
        Equal(2, restored.PendingCount);
    })),
    ("Queue: remove, clear and pause", () =>
    {
        var q = new DownloadQueueModel();
        var a = q.Enqueue(Request("a"));
        var b = q.Enqueue(Request("b"));
        var c = q.Enqueue(Request("c"));
        var d = q.Enqueue(Request("d"));
        q.SetState(a, DownloadQueueState.Completed);
        q.SetState(b, DownloadQueueState.Downloading);
        Equal(false, q.RemovePending(b.Id));
        Equal(true, q.RemovePending(c.Id));
        Equal(1, q.ClearFinished());
        Equal(2, q.Items.Count);
        Equal(d, q.GetNextPending());
        q.SetPaused(true);
        Equal(true, q.IsPaused);
        q.SetPaused(false);
        Equal(false, q.IsPaused);
    }),
    ("Archive: exact skip messages, including title", () =>
    {
        var tracker = new ArchiveSkipTracker();
        tracker.Observe("[download] fixture-id: has already been recorded in the archive");
        tracker.Observe("[download] fixture-id: Fixture title has already been recorded in the archive");
        for (var i = 0; i < 40; i++) tracker.Observe("[debug] fixture diagnostic");
        Equal(2, tracker.ArchiveSkipCount);
        Equal(true, tracker.IsArchiveOnly(true, 0));
        Equal(false, tracker.IsArchiveOnly(false, 0));
        Equal(false, tracker.IsArchiveOnly(true, 1));
    }),
    ("Archive: ordinary existing file and unrelated output are not archive skips", () =>
    {
        var tracker = new ArchiveSkipTracker();
        tracker.Observe("[download] fixture.mp3 has already been downloaded");
        tracker.Observe("WARNING: has already been recorded in the archive");
        tracker.Observe("[download] has already been recorded in the archive but more text follows");
        Equal(0, tracker.ArchiveSkipCount);
        Equal(false, tracker.IsArchiveOnly(true, 0));
    }),
    ("Archive: progress and skip in one process", () =>
    {
        var tracker = new ArchiveSkipTracker();
        tracker.Observe("[download] fixture-id: has already been recorded in the archive");
        tracker.Observe(DownloadProgressParser.Marker + "download|" + """{"status":"finished"}""");
        Equal(1, tracker.ArchiveSkipCount);
        Equal(false, tracker.IsArchiveOnly(true, 0));
    }),
    ("Archive: fully skipped, normal and mixed plans", () =>
    {
        var skipped = new DownloadItemResults();
        skipped.Record(true, 1);
        skipped.Record(true, 1);
        Equal(DownloadQueueState.Skipped, skipped.State);
        Equal(0, skipped.Completed);
        Equal(2, skipped.Skipped);
        var mixed = new DownloadItemResults();
        mixed.Record(false, 0);
        mixed.Record(true, 1);
        mixed.Record(false, 0);
        Equal(DownloadQueueState.CompletedWithSkips, mixed.State);
        Equal("2 completed, 1 skipped", mixed.Detail);
        var normal = new DownloadItemResults();
        normal.Record(false, 0);
        Equal(DownloadQueueState.Completed, normal.State);
    }),
    ("Archive: skip results are terminal and not retryable", () =>
    {
        var q = new DownloadQueueModel();
        var a = q.Enqueue(Request("a"));
        var b = q.Enqueue(Request("b"));
        var c = q.Enqueue(Request("c"));
        q.SetState(a, DownloadQueueState.Skipped);
        q.SetState(b, DownloadQueueState.CompletedWithSkips);
        Equal<DownloadQueueItem?>(null, q.Retry(a.Id));
        Equal<DownloadQueueItem?>(null, q.Retry(b.Id));
        Equal(c, q.GetNextPending());
        Equal(2, q.ClearFinished());
        Equal(1, q.Items.Count);
    }),
    ("Diagnosis: explicit HTTP access, missing resource, rate limit and server failure", () =>
    {
        foreach (var (line, title, action) in new[]
        {
            ("ERROR: HTTP Error 401: Unauthorized", "Sign-in is required", "without authentication"),
            ("ERROR: HTTP Error 403: Access denied", "Website refused access", "permitted"),
            ("ERROR: HTTP Error 404: Not Found", "This media is not available", "browser"),
            ("ERROR: HTTP Error 410: Gone", "This media is not available", "browser"),
            ("ERROR: HTTP Error 429: Too Many Requests", "Too many requests", "Wait"),
            ("ERROR: HTTP Error 503: Service Unavailable", "Website service problem", "Wait")
        })
        {
            var failure = FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", line));
            Equal(title, failure.Title);
            Equal(true, failure.NextAction.Contains(action, StringComparison.Ordinal));
        }
    }),
    ("Diagnosis: certificate, format and tool-specific guidance", () =>
    {
        foreach (var (line, title, action) in new[]
        {
            ("ERROR: unable to download webpage: [SSL: CERTIFICATE_VERIFY_FAILED] certificate verify failed", "Secure connection problem", "Do not disable"),
            ("ERROR: Requested format is not available", "Selected format unavailable", "different available format"),
            ("ERROR: Postprocessing: ffprobe and ffmpeg not found", "Required media tool unavailable", "Check download tools"),
            ("ERROR: Postprocessing: Conversion failed!", "Media processing failed", "Details")
        })
        {
            var failure = FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", line));
            Equal(title, failure.Title);
            Equal(true, failure.NextAction.Contains(action, StringComparison.Ordinal));
        }
    }),
    ("Diagnosis: ordinary log lines, stdout and URL text are not error evidence", () =>
    {
        var details = "[download] Destination: timeout private video.mp3\nWARNING: HTTP Error 429\nERROR: Unexpected response at https://example.invalid/timeout?x=private";
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", details)).Title);
        var evidence = new DownloadFailureEvidence();
        evidence.Observe("ERROR: HTTP Error 403: Forbidden", standardError: false);
        Equal(DownloadFailureKind.Unknown, evidence.Diagnosis);
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new InvalidOperationException("timeout")).Title);
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "ERROR: Unknown timeout")).Title);
        Equal("Connection problem", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "ERROR: unable to download webpage: operation timed out")).Title);
    }),
    ("Diagnosis: complete attempt evidence survives rolling output", () =>
    {
        var evidence = new DownloadFailureEvidence();
        evidence.Observe("ERROR: HTTP Error 429: Too Many Requests", standardError: true);
        for (var i = 0; i < 50; i++) evidence.Observe("ordinary progress", standardError: false);
        var exception = new DownloadFailureException("Failed.", "last output only", diagnosis: evidence.Diagnosis);
        Equal("Too many requests", FriendlyDownloadFailure.From(exception).Title);
        Equal("last output only", exception.TechnicalDetails);
    }),
    ("Diagnosis: split terminal stderr and conflicting evidence", () =>
    {
        var evidence = new DownloadFailureEvidence();
        evidence.Observe("ERROR:", standardError: true);
        evidence.Observe("[download] Destination: file.mp3", standardError: false);
        evidence.Observe("[download] Got error: connection reset. Giving up after 10 retries", standardError: true);
        Equal(DownloadFailureKind.Connection, evidence.Diagnosis);
        evidence.Observe("ERROR: HTTP Error 403: Forbidden", standardError: true);
        Equal(DownloadFailureKind.Unknown, evidence.Diagnosis);
        var failure = FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "ERROR: HTTP Error 403: Forbidden", diagnosis: evidence.Diagnosis));
        Equal("Download could not be completed", failure.Title);

        var unpaired = new DownloadFailureEvidence();
        unpaired.Observe("ERROR: HTTP Error 429: Too Many Requests", standardError: true);
        unpaired.Observe("ERROR:", standardError: true);
        unpaired.Observe("unexpected continuation", standardError: true);
        Equal(DownloadFailureKind.Unknown, unpaired.Diagnosis);
    }),
    ("Diagnosis: local output error takes precedence over incidental network words", () =>
    {
        var error = "ERROR: Postprocessing: unable to open for writing: [Errno 13] Permission denied (timeout.mp3)";
        Equal("Cannot write to download folder", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", error)).Title);
        Equal("Website refused access", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "ERROR: HTTP Error 403: Access denied")).Title);
    }),
    ("Diagnosis: recovery returns the final cause rather than initial network error", () =>
    {
        var attempts = 0;
        var result = DownloadNetworkRecovery.RunAsync(
            () => Task.FromResult(++attempts == 1
                ? new DownloadProcessResult(1, "ERROR: connection reset", false, 0, true, DownloadFailureKind.Connection)
                : new DownloadProcessResult(1, "ERROR: HTTP Error 403: Forbidden", false, 0, false, DownloadFailureKind.WebsiteDenied)),
            (_, _) => Task.CompletedTask, _ => { }, CancellationToken.None).GetAwaiter().GetResult();
        var failure = FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", result.TechnicalDetails, diagnosis: result.Diagnosis));
        Equal(2, attempts);
        Equal(1, result.ExitCode);
        Equal("Website refused access", failure.Title);
    }),
    ("Diagnosis: preserve VK context without retaining extra raw log data", () =>
    {
        var evidence = new DownloadFailureEvidence();
        evidence.Observe("[vk] fixture: Downloading MPD manifest", standardError: false);
        for (var i = 0; i < 50; i++) evidence.Observe("ordinary progress", standardError: false);
        evidence.Observe("ERROR: 'NoneType' object has no attribute 'split'", standardError: true);
        Equal(DownloadFailureKind.VkExtractor, evidence.Diagnosis);
    }),
    ("Failure: known VK extractor error", () =>
    {
        const string log = "[vk] fixture: Downloading MPD manifest\nERROR: 'NoneType' object has no attribute 'split'";
        var exception = new DownloadFailureException("The download process failed.", log);
        var failure = FriendlyDownloadFailure.From(exception);
        Equal("Download tool problem", failure.Title);
        Equal("Download tool problem.", failure.Status);
        Equal(true, failure.NextAction.Contains("Update download tools", StringComparison.Ordinal));
        Equal(log, exception.TechnicalDetails);
    }),
    ("Failure: VK traceback evidence", () =>
    {
        var exception = new DownloadFailureException("The download process failed.",
            "File \"C:/fixture/yt_dlp/extractor/vk.py\", line 100\nAttributeError: 'NoneType' object has no attribute 'split'");
        Equal("Download tool problem", FriendlyDownloadFailure.From(exception).Title);
    }),
    ("Failure: unknown exception or unrelated output keeps generic message", () =>
    {
        const string error = "ERROR: 'NoneType' object has no attribute 'split'";
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "[youtube] fixture\n" + error)).Title);
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "[vk] fixture\nERROR: 'NoneType' object has no attribute 'other'")).Title);
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", "[vk] fixture\nWARNING: " + error)).Title);
        Equal("Download could not be completed", FriendlyDownloadFailure.From(new InvalidOperationException("[vk] fixture\n" + error)).Title);
    }),
    ("Failure: existing private, access, connection and disk messages remain", () =>
    {
        foreach (var (details, expected) in new[]
        {
            ("ERROR: Private video", "This media is private"),
            ("ERROR: login required", "Sign-in is required"),
            ("ERROR: video unavailable", "This media is not available"),
            ("ERROR: Unsupported URL", "This link is not supported"),
            ("ERROR: Connection refused", "Connection problem"),
            ("ERROR: No space left on device", "Not enough free space")
        })
            Equal(expected, FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", details)).Title);
    }),
    ("Playlist process: normal exit drains both output streams", () =>
    {
        var output = PlaylistProcessRunner.RunAsync(
            PlaylistFixture("--playlist-fixture"), CancellationToken.None,
            ex => throw new Exception("Unexpected cancellation failure.", ex))
            .WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Equal(0, output.ExitCode);
        Equal("fixture stdout", output.Stdout.Trim());
        Equal("fixture stderr", output.Stderr.Trim());
    }),
    ("Playlist process: cancellation before start", () =>
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        // The deliberately invalid executable must never be started.
        var start = new ProcessStartInfo("nonexistent-media-m8-fixture-executable");
        Throws<OperationCanceledException>(() =>
            PlaylistProcessRunner.RunAsync(start, cts.Token, _ => { })
                .GetAwaiter().GetResult());
    }),
    ("Playlist process: STOP terminates active child and drains pipes", () =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "MediaM8-playlist-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var readyPath = Path.Combine(directory, "ready");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Exception? stopError = null;
        var task = PlaylistProcessRunner.RunAsync(
            PlaylistFixture("--playlist-fixture-wait", readyPath), cts.Token,
            ex => stopError = ex);
        int pid = 0;
        try
        {
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(10) && !task.IsCompleted)
            {
                if (File.Exists(readyPath) && int.TryParse(File.ReadAllText(readyPath), out pid))
                    break;
                Thread.Sleep(25);
            }
            if (pid <= 0)
                throw new Exception("The fixture did not start.");
            cts.Cancel();
            Throws<OperationCanceledException>(() =>
                task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            Equal<Exception?>(null, stopError);
            try
            {
                using var child = Process.GetProcessById(pid);
                Equal(true, child.HasExited);
            }
            catch (ArgumentException)
            {
                // The child no longer exists.
            }
        }
        finally
        {
            cts.Cancel();
            try { task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            catch (TimeoutException)
            {
                if (pid > 0)
                {
                    try
                    {
                        using var child = Process.GetProcessById(pid);
                        if (!child.HasExited) child.Kill(entireProcessTree: true);
                        child.WaitForExit(5000);
                    }
                    catch (ArgumentException) { }
                }
            }
            finally { Directory.Delete(directory, recursive: true); }
        }
    }),
    ("Exit: idle and finished-only queue needs no confirmation", () =>
    {
        var queue = new DownloadQueueModel();
        Equal<string?>(null, ExitConfirmation.GetMessage(false, queue.PendingCount));
        var item = queue.Enqueue(Request("finished"));
        queue.SetState(item, DownloadQueueState.Completed);
        Equal<string?>(null, ExitConfirmation.GetMessage(false, queue.PendingCount));
    }),
    ("Exit: active preparation or download requires confirmation", () =>
    {
        var warning = ExitConfirmation.GetMessage(true, 0) ?? throw new Exception("Missing warning.");
        Equal(true, warning.Contains("active download or playlist preparation will be stopped", StringComparison.Ordinal));
        Equal(false, warning.Contains("waiting download", StringComparison.Ordinal));
    }),
    ("Exit: paused pending queue still requires confirmation", () =>
    {
        var queue = new DownloadQueueModel();
        queue.Enqueue(Request("waiting"));
        queue.SetPaused(true);
        var warning = ExitConfirmation.GetMessage(false, queue.PendingCount) ?? throw new Exception("Missing warning.");
        Equal(true, warning.Contains("The waiting download will be kept and restored paused.", StringComparison.Ordinal));
        Equal(false, warning.Contains("active download", StringComparison.Ordinal));
        Equal(1, queue.PendingCount);
        Equal(true, queue.IsPaused);
    }),
    ("Exit: active and multiple pending items warn about both", () =>
    {
        var warning = ExitConfirmation.GetMessage(true, 3) ?? throw new Exception("Missing warning.");
        Equal(true, warning.Contains("active download or playlist preparation will be stopped", StringComparison.Ordinal));
        Equal(true, warning.Contains("All 3 waiting downloads will be kept and restored paused.", StringComparison.Ordinal));
    }),
    ("Exit: unsaved queue warns about possible loss and stale data", () =>
    {
        var warning = ExitConfirmation.GetMessage(false, 2, false) ?? throw new Exception("Missing warning.");
        Equal(true, warning.Contains("may be lost", StringComparison.Ordinal));
        Equal(true, warning.Contains("previous saved queue may reappear", StringComparison.Ordinal));
        Equal(true, ExitConfirmation.GetMessage(false, 0, false) is not null);
    }),
    ("Clipboard: plausible single HTTP and HTTPS links", () =>
    {
        foreach (var link in new[] {
            "https://example.invalid/watch?v=abc&list=123#start",
            "http://example.invalid/video",
            "HTTPS://example.invalid/media",
            "  https://example.invalid/video%20title  " })
            Equal(true, ClipboardLinkDetection.ShouldOffer("", true, () => link));
    }),
    ("Clipboard: ignore unrelated text and malformed links", () =>
    {
        foreach (var value in new string?[] { null, "", "   ", "hello world",
            "example.invalid/video", "ftp://example.invalid/media", "file:///C:/video.mp4",
            "https://", "https://example.invalid/a b", "See https://example.invalid/video",
            "https://example.invalid/a\nhttps://example.invalid/b",
            "https://example.invalid/\\video", "javascript:alert(1)" })
            Equal(false, ClipboardLinkDetection.ShouldOffer("", true, () => value));
    }),
    ("Clipboard: existing input prevents clipboard access", () =>
    {
        var reads = 0;
        Equal(false, ClipboardLinkDetection.ShouldOffer("existing link or draft", true, () =>
        {
            reads++;
            return "https://example.invalid/video";
        }));
        Equal(0, reads);
    }),
    ("Clipboard: inactive or busy state prevents clipboard access", () =>
    {
        var reads = 0;
        Equal(false, ClipboardLinkDetection.ShouldOffer("", false, () =>
        {
            reads++;
            return "https://example.invalid/video";
        }));
        Equal(0, reads);
    }),
    ("Clipboard: unavailable clipboard is ignored and next activation can retry", () =>
    {
        Equal(false, ClipboardLinkDetection.ShouldOffer("", true,
            () => throw new System.Runtime.InteropServices.ExternalException("Clipboard busy")));
        Equal(true, ClipboardLinkDetection.ShouldOffer("", true, () => "https://example.invalid/video"));
    }),
    ("Dialog: OK dismisses with OK", () =>
    {
        var policy = MessageDialogPolicy.Create(MessageChoices.Ok, false);
        Equal(MessageChoice.Ok, policy.First);
        Equal<MessageChoice?>(null, policy.Second);
        Equal(MessageChoice.Ok, policy.Default);
        Equal<MessageChoice?>(MessageChoice.Ok, policy.Dismiss);
    }),
    ("Dialog: OK/Cancel default and dismissal", () =>
    {
        var policy = MessageDialogPolicy.Create(MessageChoices.OkCancel, false);
        Equal(MessageChoice.Ok, policy.Default);
        Equal<MessageChoice?>(MessageChoice.Cancel, policy.Second);
        Equal<MessageChoice?>(MessageChoice.Cancel, policy.Dismiss);
        Equal(MessageChoice.Cancel, MessageDialogPolicy.Create(MessageChoices.OkCancel, true).Default);
    }),
    ("Dialog: Yes/No default No and no implicit dismissal", () =>
    {
        var policy = MessageDialogPolicy.Create(MessageChoices.YesNo, true);
        Equal(MessageChoice.Yes, policy.First);
        Equal<MessageChoice?>(MessageChoice.No, policy.Second);
        Equal(MessageChoice.No, policy.Default);
        Equal<MessageChoice?>(null, policy.Dismiss);
        Equal(MessageChoice.Yes, MessageDialogPolicy.Create(MessageChoices.YesNo, false).Default);
    }),
    ("Presets: supported format and quality combinations persist", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        Equal<string?>(null, store.Read(out var empty));
        Equal(0, empty.Length);
        var expected = new List<DownloadPreset>();
        foreach (var mp3 in new[] { true, false })
        foreach (var quality in mp3 ? DownloadPresetStore.AudioQualities : DownloadPresetStore.VideoQualities)
        {
            var name = $"{mp3}-{quality}";
            Equal<string?>(null, store.Add(name, mp3, quality));
            expected.Add(new(name, mp3, quality));
        }
        Equal<string?>(null, new DownloadPresetStore(path).Read(out var saved));
        Equal(expected.Count, saved.Length);
        for (var i = 0; i < saved.Length; i++) Equal(expected[i], saved[i]);
    })),
    ("Presets: name validation and duplicates do not overwrite", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        Equal<string?>(null, store.Add("  Music  ", true, "320 kbps"));
        var original = File.ReadAllText(path);
        foreach (var name in new[] { "", "   ", "music", "MUSIC", "a\nb", new string('x', 81) })
            Equal(true, store.Add(name, false, "720p") is not null);
        Equal(original, File.ReadAllText(path));
        Equal<string?>(null, store.Read(out var records));
        Equal(new DownloadPreset("Music", true, "320 kbps"), records[0]);
    })),
    ("Presets: reject unsupported quality without changing data", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        Equal<string?>(null, store.Add("Audio", true, "128 kbps"));
        var original = File.ReadAllText(path);
        Equal(true, store.Add("Wrong audio", true, "1080p") is not null);
        Equal(true, store.Add("Wrong video", false, "320 kbps") is not null);
        Equal(true, store.Add("Wrong value", false, "--custom") is not null);
        Equal(original, File.ReadAllText(path));
    })),
    ("Presets: remove selected preset only and persist removal", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        Equal<string?>(null, store.Add("First", true, "192 kbps"));
        Equal<string?>(null, store.Add("Second", false, "480p"));
        Equal(true, store.Remove(new("First", true, "320 kbps")) is not null);
        Equal<string?>(null, store.Remove(new("First", true, "192 kbps")));
        Equal<string?>(null, new DownloadPresetStore(path).Read(out var saved));
        Equal(1, saved.Length);
        Equal(new DownloadPreset("Second", false, "480p"), saved[0]);
    })),
    ("Presets: malformed and unsupported snapshots remain untouched", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        foreach (var invalid in new[] { "{broken", "null", """{"Version":2,"Presets":[]}""",
            """{"Version":1,"Presets":[null]}""",
            """{"Version":1,"Presets":[{"Name":"Broken","Quality":"Best"}]}""",
            """{"Version":1,"Presets":[{"Name":"Broken","DownloadAsMp3":true,"Quality":"1080p"}]}""",
            """{"Version":1,"Presets":[{"Name":"A","DownloadAsMp3":true,"Quality":"320 kbps"},{"Name":"a","DownloadAsMp3":false,"Quality":"480p"}]}""" })
        {
            File.WriteAllText(path, invalid);
            Equal(true, store.Read(out var saved) is not null);
            Equal(0, saved.Length);
            Equal(true, store.Add("New", true, "320 kbps") is not null);
            Equal(true, store.Remove(new("Broken", true, "1080p")) is not null);
            Equal(invalid, File.ReadAllText(path));
        }
    })),
    ("Presets: failed replacement preserves previous data", () => WithQueueFile(path =>
    {
        var store = new DownloadPresetStore(path);
        Equal<string?>(null, store.Add("First", true, "320 kbps"));
        var original = File.ReadAllText(path);
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Equal(true, store.Add("Second", false, "720p") is not null);
            Equal(true, store.Remove(new("First", true, "320 kbps")) is not null);
            Equal(original, File.ReadAllText(path));
            Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "presets-*.tmp").Length);
        }
    })),
    ("Presets: independent data locations", () => WithQueueFile(path =>
    {
        var a = new DownloadPresetStore(path);
        var b = new DownloadPresetStore(Path.Combine(Path.GetDirectoryName(path)!, "portable", "presets.json"));
        Equal<string?>(null, a.Add("Installed", true, "256 kbps"));
        Equal<string?>(null, b.Read(out var other));
        Equal(0, other.Length);
        Equal<string?>(null, b.Add("Portable", false, "720p"));
        Equal<string?>(null, a.Read(out var saved));
        Equal(1, saved.Length);
        Equal("Installed", saved[0].Name);
    })),
    ("History: missing data and terminal outcomes persist with request settings", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        Equal<string?>(null, store.Read(out var empty));
        Equal(0, empty.Length);
        var request = Request("history") with { DownloadAsMp3 = false, VideoQuality = "1080p", DownloadPlaylist = true };
        var date = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var states = new[] { DownloadQueueState.Completed, DownloadQueueState.CompletedWithSkips,
            DownloadQueueState.Skipped, DownloadQueueState.Failed, DownloadQueueState.Stopped };
        foreach (var state in states)
            Equal<string?>(null, store.Record(new(date, request, state, "recorded")));
        Equal<string?>(null, new DownloadHistoryStore(path).Read(out var records));
        Equal(states.Length, records.Length);
        for (var i = 0; i < states.Length; i++)
            Equal(new DownloadHistoryEntry(date, request, states[i], "recorded"), records[i]);
    })),
    ("History: reject pending and active requests", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        foreach (var state in new[] { DownloadQueueState.Pending, DownloadQueueState.Downloading })
            Equal(true, store.Record(new(DateTimeOffset.UtcNow, Request("pending"), state, null)) is not null);
        Equal<string?>(null, store.Read(out var records));
        Equal(0, records.Length);
    })),
    ("History: clear does not touch queue, archive or media", () => WithQueueFile(path =>
    {
        var dir = Path.GetDirectoryName(path)!;
        var history = new DownloadHistoryStore(Path.Combine(dir, "history.json"));
        var archive = Path.Combine(dir, "downloaded.txt");
        var media = Path.Combine(dir, "fixture.mp3");
        File.WriteAllText(path, "queue");
        File.WriteAllText(archive, "archive");
        File.WriteAllText(media, "media");
        Equal<string?>(null, history.Record(new(DateTimeOffset.UtcNow, Request("clear"), DownloadQueueState.Completed, null)));
        Equal<string?>(null, history.Clear());
        Equal<string?>(null, history.Read(out var records));
        Equal(0, records.Length);
        Equal("queue", File.ReadAllText(path));
        Equal("archive", File.ReadAllText(archive));
        Equal("media", File.ReadAllText(media));
    })),
    ("History: malformed and unsupported data preserved; recovery after backup", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        foreach (var invalid in new[] { "{broken", "null", """{"Version":2,"Entries":[]}""", """{"Version":1,"Entries":[null]}""" })
        {
            File.WriteAllText(path, invalid);
            Equal(true, store.Read(out var records) is not null);
            Equal(0, records.Length);
            Equal(true, store.Record(new(DateTimeOffset.UtcNow, Request("new"), DownloadQueueState.Completed, null)) is not null);
            Equal(true, store.Clear() is not null);
            Equal(invalid, File.ReadAllText(path));
        }
        File.Move(path, path + ".backup");
        Equal<string?>(null, store.Record(new(DateTimeOffset.UtcNow, Request("new"), DownloadQueueState.Completed, null)));
        Equal<string?>(null, store.Read(out var recovered));
        Equal(1, recovered.Length);
        Equal(true, File.Exists(path + ".backup"));
    })),
    ("History: locked snapshot keeps previous records", () => WithQueueFile(path =>
    {
        var store = new DownloadHistoryStore(path);
        var entry = new DownloadHistoryEntry(DateTimeOffset.UtcNow, Request("locked"), DownloadQueueState.Completed, null);
        Equal<string?>(null, store.Record(entry));
        var before = File.ReadAllText(path);
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Equal(true, store.Record(entry) is not null);
            Equal(true, store.Clear() is not null);
            Equal(before, File.ReadAllText(path));
            Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "history-*.tmp").Length);
        }
    })),
    ("History: separate locations and repeated attempts", () => WithQueueFile(path =>
    {
        var a = new DownloadHistoryStore(path);
        var b = new DownloadHistoryStore(Path.Combine(Path.GetDirectoryName(path)!, "portable", "history.json"));
        var entry = new DownloadHistoryEntry(DateTimeOffset.UtcNow, Request("retry"), DownloadQueueState.Stopped, null);
        Equal<string?>(null, a.Record(entry));
        Equal<string?>(null, a.Record(entry with { State = DownloadQueueState.Completed }));
        Equal<string?>(null, b.Read(out var other));
        Equal(0, other.Length);
        Equal<string?>(null, a.Read(out var records));
        Equal(2, records.Length);
        Equal(DownloadQueueState.Stopped, records[0].State);
        Equal(DownloadQueueState.Completed, records[1].State);
    })),
    ("Persistent queue: order, request settings and explicit resume", () => WithQueueFile(path =>
    {
        var queue = new DownloadQueueModel();
        var a = queue.Enqueue(Request("a"));
        var b = queue.Enqueue(Request("b") with { DownloadPlaylist = true, OpenFolderWhenFinished = true, DownloadAsMp3 = false, VideoQuality = "1080p" });
        queue.MovePending(b.Id, -1);
        using (var store = new QueueStore(path))
        {
            var empty = new DownloadQueueModel();
            Equal<string?>(null, store.LoadInto(empty));
            Equal<string?>(null, store.Save(queue));
        }
        using var reopened = new QueueStore(path);
        var restored = new DownloadQueueModel();
        Equal<string?>(null, reopened.LoadInto(restored));
        Equal(true, restored.IsPaused);
        Equal(2, restored.PendingCount);
        Equal(b.Request, restored.Items[0].Request);
        Equal(a.Request, restored.Items[1].Request);
        restored.SetPaused(false);
        Equal(b.Request, restored.GetNextPending()!.Request);
    })),
    ("Persistent queue: interrupted becomes stopped, finished excluded", () => WithQueueFile(path =>
    {
        var queue = new DownloadQueueModel();
        var active = queue.Enqueue(Request("active"));
        var done = queue.Enqueue(Request("done"));
        var failed = queue.Enqueue(Request("failed"));
        var waiting = queue.Enqueue(Request("waiting"));
        queue.SetState(active, DownloadQueueState.Downloading);
        queue.SetState(done, DownloadQueueState.Completed);
        queue.SetState(failed, DownloadQueueState.Failed);
        using (var store = new QueueStore(path))
        {
            Equal<string?>(null, store.LoadInto(new DownloadQueueModel()));
            Equal<string?>(null, store.Save(queue));
        }
        using var reopened = new QueueStore(path);
        var restored = new DownloadQueueModel();
        Equal<string?>(null, reopened.LoadInto(restored));
        Equal(2, restored.Items.Count);
        Equal(DownloadQueueState.Stopped, restored.Items[0].State);
        Equal("Interrupted in previous session", restored.Items[0].StatusDetail);
        Equal(waiting.Request, restored.GetNextPending()!.Request);
        Equal(true, restored.IsPaused);
        Equal(active.Request, restored.Retry(restored.Items[0].Id)!.Request);
    })),
    ("Persistent queue: paused empty, stopped retry and removal persist", () => WithQueueFile(path =>
    {
        var queue = new DownloadQueueModel();
        using (var store = new QueueStore(path))
        {
            Equal<string?>(null, store.LoadInto(queue));
            queue.SetPaused(true);
            var stopped = queue.Enqueue(Request("stopped"));
            queue.SetState(stopped, DownloadQueueState.Stopped, "Stopped by user");
            Equal<string?>(null, store.Save(queue));
        }
        using (var store = new QueueStore(path))
        {
            var restored = new DownloadQueueModel();
            Equal<string?>(null, store.LoadInto(restored));
            Equal(true, restored.IsPaused);
            Equal(0, restored.PendingCount);
            Equal("Stopped by user", restored.Items[0].StatusDetail);
            var retry = restored.Retry(restored.Items[0].Id)!;
            Equal(true, restored.RemovePending(retry.Id));
            Equal(1, restored.ClearFinished());
            Equal<string?>(null, store.Save(restored));
        }
        using var final = new QueueStore(path);
        var empty = new DownloadQueueModel();
        Equal<string?>(null, final.LoadInto(empty));
        Equal(0, empty.Items.Count);
        Equal(true, empty.IsPaused);
    })),
    ("Persistent queue: missing file starts empty and unpaused", () => WithQueueFile(path =>
    {
        using var store = new QueueStore(path);
        var queue = new DownloadQueueModel();
        Equal<string?>(null, store.LoadInto(queue));
        Equal(0, queue.Items.Count);
        Equal(false, queue.IsPaused);
    })),
    ("Persistent queue: malformed or unsupported snapshot is not overwritten", () => WithQueueFile(path =>
    {
        foreach (var invalid in new[] { "{broken", "null", """{"Version":2,"IsPaused":false,"Items":[]}""", """{"Version":1,"Items":[]}""", """{"Version":1,"IsPaused":false,"Items":[null]}""", """{"Version":1,"IsPaused":false,"Items":[{"Request":{},"State":0,"StatusDetail":null}]}""" })
        {
            File.WriteAllText(path, invalid);
            using var store = new QueueStore(path);
            var queue = new DownloadQueueModel();
            Equal(true, store.LoadInto(queue) is not null);
            Equal(0, queue.Items.Count);
            queue.Enqueue(Request("new"));
            Equal(true, store.Save(queue) is not null);
            Equal(invalid, File.ReadAllText(path));
        }
    })),
    ("Persistent queue: second writer cannot load or overwrite", () => WithQueueFile(path =>
    {
        using var first = new QueueStore(path);
        var queue = new DownloadQueueModel();
        Equal<string?>(null, first.LoadInto(queue));
        queue.Enqueue(Request("first"));
        Equal<string?>(null, first.Save(queue));
        var before = File.ReadAllText(path);
        using var second = new QueueStore(path);
        var other = new DownloadQueueModel();
        Equal(true, second.LoadInto(other) is not null);
        Equal(0, other.Items.Count);
        other.Enqueue(Request("second"));
        Equal(true, second.Save(other) is not null);
        Equal(before, File.ReadAllText(path));
    })),
    ("Persistent queue: failed replacement keeps previous snapshot", () => WithQueueFile(path =>
    {
        using var store = new QueueStore(path);
        var queue = new DownloadQueueModel();
        Equal<string?>(null, store.LoadInto(queue));
        queue.Enqueue(Request("first"));
        Equal<string?>(null, store.Save(queue));
        var before = File.ReadAllText(path);
        // Windows denies replacement when the destination is opened without delete sharing.
        if (OperatingSystem.IsWindows())
        {
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            queue.Enqueue(Request("second"));
            Equal(true, store.Save(queue) is not null);
            Equal(before, File.ReadAllText(path));
            Equal(0, Directory.GetFiles(Path.GetDirectoryName(path)!, "queue-*.tmp").Length);
        }
    })),
    ("Persistent queue: independent data locations", () => WithQueueFile(path =>
    {
        var otherPath = Path.Combine(Path.GetDirectoryName(path)!, "portable", "queue.json");
        using var installed = new QueueStore(path);
        using var portable = new QueueStore(otherPath);
        var a = new DownloadQueueModel();
        var b = new DownloadQueueModel();
        Equal<string?>(null, installed.LoadInto(a));
        a.Enqueue(Request("installed"));
        Equal<string?>(null, installed.Save(a));
        Equal<string?>(null, portable.LoadInto(b));
        Equal(0, b.Items.Count);
        b.Enqueue(Request("portable"));
        Equal<string?>(null, portable.Save(b));
        Equal(false, File.ReadAllText(path).Contains("portable", StringComparison.Ordinal));
        Equal(false, File.ReadAllText(otherPath).Contains("installed", StringComparison.Ordinal));
    })),
    ("Destination: create new folder, verify write access and preserve existing files", () =>
    {
        WithSettings((_, path) =>
        {
            var folder = Path.Combine(Path.GetDirectoryName(path)!, "downloads");
            DestinationFolder.Validate(folder, createIfMissing: true);
            Equal(true, Directory.Exists(folder));
            Equal(0, Directory.GetFiles(folder).Length);
            var existing = Path.Combine(folder, "existing.txt");
            File.WriteAllText(existing, "keep");
            DestinationFolder.Validate(folder, createIfMissing: false);
            Equal("keep", File.ReadAllText(existing));
            Equal(1, Directory.GetFiles(folder).Length);
        });
    }),
    ("Destination: missing queued folder is not recreated", () =>
    {
        WithSettings((_, path) =>
        {
            var folder = Path.Combine(Path.GetDirectoryName(path)!, "missing");
            DestinationFolder.Validate(folder, createIfMissing: true);
            Directory.Delete(folder);
            Throws<DestinationFolderException>(() => DestinationFolder.Validate(folder, createIfMissing: false));
            Equal(false, Directory.Exists(folder));
        });
    }),
    ("Destination: reject a file or relative path", () =>
    {
        WithSettings((_, path) =>
        {
            File.WriteAllText(path, "keep");
            Throws<DestinationFolderException>(() => DestinationFolder.Validate(path, createIfMissing: true));
            Throws<DestinationFolderException>(() => DestinationFolder.Validate("relative-fixture", createIfMissing: true));
            Equal("keep", File.ReadAllText(path));
        });
    }),
    ("Destination: classify exact filesystem HRESULTs", () =>
    {
        Equal(DestinationProblem.AccessDenied, DestinationFolder.Classify(new UnauthorizedAccessException()));
        Equal(DestinationProblem.AccessDenied, DestinationFolder.Classify(new IOException("write protected", unchecked((int)0x80070013))));
        Equal(DestinationProblem.DiskFull, DestinationFolder.Classify(new IOException("disk full", unchecked((int)0x80070070))));
        Equal(DestinationProblem.DiskFull, DestinationFolder.Classify(new IOException("disk full", unchecked((int)0x80070027))));
        Equal(DestinationProblem.Unavailable, DestinationFolder.Classify(new DirectoryNotFoundException()));
        Equal(DestinationProblem.Unavailable, DestinationFolder.Classify(new IOException("unknown")));
    }),
    ("Destination: validation failures preserve path and inner exception", () =>
    {
        var inner = new UnauthorizedAccessException("fixture permission error");
        var error = new DestinationFolderException("fixture-folder", DestinationProblem.AccessDenied, inner);
        Equal("Cannot write to download folder", FriendlyDownloadFailure.From(error).Title);
        Equal(true, error.ToString().Contains("fixture-folder", StringComparison.Ordinal));
        Equal<Exception?>(inner, error.InnerException);
        Equal("Download folder unavailable", FriendlyDownloadFailure.From(new DestinationFolderException("fixture", DestinationProblem.Unavailable, new IOException())).Title);
        Equal("Not enough free space", FriendlyDownloadFailure.From(new DestinationFolderException("fixture", DestinationProblem.DiskFull, new IOException())).Title);
    }),
    ("Destination: yt-dlp and ffmpeg filesystem failures", () =>
    {
        foreach (var (details, title) in new[]
        {
            ("ERROR: unable to open for writing: [Errno 13] Permission denied", "Cannot write to download folder"),
            ("ERROR: Postprocessing: output.mp3: Permission denied", "Cannot write to download folder"),
            ("ERROR: [WinError 5] Access is denied", "Cannot write to download folder"),
            ("ERROR: Postprocessing: No space left on device", "Not enough free space"),
            ("ERROR: [WinError 112] There is not enough space on the disk", "Not enough free space"),
            ("ERROR: unable to open for writing: [Errno 2] No such file or directory", "Download folder unavailable"),
            ("ERROR: unable to create directory: [WinError 21] The device is not ready", "Download folder unavailable"),
            ("ERROR: HTTP Error 403: Forbidden", "Website refused access"),
            ("ERROR: HTTP Error 403: Access denied", "Website refused access")
        })
            Equal(title, FriendlyDownloadFailure.From(new DownloadFailureException("Failed.", details)).Title);
    }),
    ("Settings: missing and invalid values", () => WithSettings((store, path) =>
    {
        Equal<string?>(null, store.Read("Appearance"));
        File.WriteAllText(path, """{"Appearance":42,"DownloadMode":"Video"}""");
        Equal<string?>(null, store.Read("Appearance"));
        Equal("Video", store.Read("DownloadMode"));
        File.WriteAllText(path, "{broken");
        Equal<string?>(null, store.Read("DownloadMode"));
        store.Write(("DownloadMode", "MP3"));
        Equal("MP3", store.Read("DownloadMode"));
        File.WriteAllText(path, "[]");
        Equal<string?>(null, store.Read("DownloadMode"));
    })),
    ("Settings: preserve other keys and reopen", () => WithSettings((store, path) =>
    {
        File.WriteAllText(path, """{"Appearance":"Dark","FutureKey":{"a":1}}""");
        store.Write(("DownloadFolder", "fixture-folder"), ("AudioQuality", "320 kbps"));
        store.Write(("Appearance", "Light"));
        var reopened = new SettingsStore(path);
        Equal("Light", reopened.Read("Appearance"));
        Equal("fixture-folder", reopened.Read("DownloadFolder"));
        Equal("320 kbps", reopened.Read("AudioQuality"));
        Equal(1, JsonNode.Parse(File.ReadAllText(path))!["FutureKey"]!["a"]!.GetValue<int>());
        Equal(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
    })),
    ("Update workspace: cancel cleans only owned artifacts", () =>
    {
        WithSettings((_, path) =>
        {
            var root = Path.GetDirectoryName(path)!;
            string directory;
            using (var workspace = UpdateWorkspace.Create(root))
            {
                directory = workspace.Directory;
                File.WriteAllText(Path.Combine(directory, "MediaM8-0.2.1-win-x64-portable.zip"), "fixture");
                File.WriteAllText(Path.Combine(directory, "MediaM8.new.exe"), "fixture");
                File.WriteAllText(Path.Combine(directory, "MediaM8-update-helper.exe"), "fixture");
            }
            UpdateWorkspace.Cleanup(root, directory);
            Equal(false, Directory.Exists(directory));
        });
    }),
    ("Update workspace: active leases block cleanup", () =>
    {
        WithSettings((_, path) =>
        {
            var root = Path.GetDirectoryName(path)!;
            string directory;
            using (var workspace = UpdateWorkspace.Create(root))
            {
                directory = workspace.Directory;
                using var helper = UpdateWorkspace.Open(root, directory);
                var asset = Path.Combine(directory, "MediaM8-0.2.1-win-x64-setup.exe");
                File.WriteAllText(asset, "fixture");
                workspace.MarkFinished();
                UpdateWorkspace.Cleanup(root, directory);
                Equal(true, File.Exists(asset));
                UpdateWorkspace.CleanupAbandoned(root, DateTime.UtcNow.AddDays(2));
                Equal(true, File.Exists(asset));
            }
            UpdateWorkspace.CleanupAbandoned(root, DateTime.UtcNow);
            Equal(false, Directory.Exists(directory));
        });
    }),
    ("Update workspace: young handoff preserved, abandoned workspace removed", () =>
    {
        WithSettings((_, path) =>
        {
            var root = Path.GetDirectoryName(path)!;
            string directory;
            using (var workspace = UpdateWorkspace.Create(root))
                directory = workspace.Directory;
            var now = DateTime.UtcNow;
            UpdateWorkspace.CleanupAbandoned(root, now);
            Equal(true, Directory.Exists(directory));
            UpdateWorkspace.CleanupAbandoned(root, now.AddDays(2));
            Equal(false, Directory.Exists(directory));
        });
    }),
    ("Update workspace: unrelated directories, unknown files and backups preserved", () =>
    {
        WithSettings((_, path) =>
        {
            var root = Path.GetDirectoryName(path)!;
            var unrelated = Path.Combine(root, "MediaM8-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(unrelated);
            var untouched = Path.Combine(unrelated, "MediaM8.new.exe");
            File.WriteAllText(untouched, "unmarked");
            string directory;
            using (var workspace = UpdateWorkspace.Create(root))
            {
                directory = workspace.Directory;
                File.WriteAllText(Path.Combine(directory, "notes.txt"), "keep");
                File.WriteAllText(Path.Combine(directory, ".MediaM8-backup-fixture.exe"), "backup");
                File.WriteAllText(Path.Combine(directory, "MediaM8.new.exe"), "owned");
                workspace.MarkFinished();
            }
            UpdateWorkspace.CleanupAbandoned(root, DateTime.UtcNow.AddDays(2));
            Equal(true, File.Exists(untouched));
            Equal("keep", File.ReadAllText(Path.Combine(directory, "notes.txt")));
            Equal("backup", File.ReadAllText(Path.Combine(directory, ".MediaM8-backup-fixture.exe")));
            Equal(false, File.Exists(Path.Combine(directory, "MediaM8.new.exe")));
        });
    }),
    ("Update workspace: package names must match distribution and version", () =>
    {
        Equal(true, UpdateWorkspace.IsPackageName("MediaM8-0.2.1-win-x64-setup.exe", false));
        Equal(true, UpdateWorkspace.IsPackageName("MediaM8-0.2.1-win-x64-portable.zip", true));
        Equal(false, UpdateWorkspace.IsPackageName("MediaM8-0.2.1-win-x64-portable.zip", false));
        Equal(false, UpdateWorkspace.IsPackageName("MediaM8-not-a-version-win-x64-setup.exe", false));
    }),
    ("Update: newer, equal and older versions", () =>
    {
        using var d = JsonDocument.Parse(Release());
        Equal(UpdateAvailability.NewVersionAvailable, UpdateChecker.ParseRelease(d.RootElement, new Version(0, 2, 0)).Availability);
        Equal(UpdateAvailability.UpToDate, UpdateChecker.ParseRelease(d.RootElement, new Version(0, 2, 1)).Availability);
        Equal(UpdateAvailability.UpToDate, UpdateChecker.ParseRelease(d.RootElement, new Version(0, 3, 0)).Availability);
    }),
    ("Update notification: portable restart argument", () =>
    {
        Equal(true, PortableUpdateNotification.ShouldShow([PortableUpdateNotification.StartupArgument], true));
    }),
    ("Update notification: normal startup and installed mode", () =>
    {
        Equal(false, PortableUpdateNotification.ShouldShow([], true));
        Equal(false, PortableUpdateNotification.ShouldShow([PortableUpdateNotification.StartupArgument], false));
    }),
    ("Update notification: helper, unknown or extra arguments ignored", () =>
    {
        Equal(false, PortableUpdateNotification.ShouldShow(["--apply-portable-update"], true));
        Equal(false, PortableUpdateNotification.ShouldShow(["--apply-installed-update"], true));
        Equal(false, PortableUpdateNotification.ShouldShow(["--unknown"], true));
        Equal(false, PortableUpdateNotification.ShouldShow([PortableUpdateNotification.StartupArgument, "--unknown"], true));
        Equal(false, PortableUpdateNotification.ShouldShow([PortableUpdateNotification.StartupArgument, PortableUpdateNotification.StartupArgument], true));
    }),
    ("Update: invalid release metadata", () =>
    {
        using var d = JsonDocument.Parse("""{"tag_name":"not-a-version","html_url":"https://example.invalid"}""");
        Throws<InvalidOperationException>(() => UpdateChecker.ParseRelease(d.RootElement, new Version(0, 2, 0)));
    }),
    ("Update: choose exact distribution and digest", () =>
    {
        var p = Select(Release(), true);
        var i = Select(Release(), false);
        Equal("MediaM8-0.2.1-win-x64-portable.zip", p.Name);
        Equal("MediaM8-0.2.1-win-x64-setup.exe", i.Name);
        Equal(new string('a', 64), p.Sha256);
        Equal(new string('b', 64), i.Sha256);
    }),
    ("Update: reject missing asset or digest", () =>
    {
        Throws<InvalidOperationException>(() => Select(Release(portable: false), true));
        Throws<InvalidOperationException>(() => Select(Release(validDigest: false), true));
    }),
    ("Update: reject draft, prerelease, wrong version and foreign URL", () =>
    {
        Throws<InvalidOperationException>(() => Select(Release(draft: true), true));
        Throws<InvalidOperationException>(() => Select(Release(prerelease: true), true));
        Throws<InvalidOperationException>(() => Select(Release(tag: "v0.2.2"), true));
        Throws<InvalidOperationException>(() => Select(Release(foreignUrl: true), true));
    })
}.Concat(RuntimeToolAcquisitionTests.Cases).Concat(DiagnosticPrivacyTests.Cases).Concat(StorageMigrationTests.Cases).Concat(OutputPreservationTests.Cases).Concat(RuntimeToolHealthTests.Cases).ToArray();

var failures = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"PASS  {name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine($"{tests.Length - failures}/{tests.Length} regression tests passed.");
return failures == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}, got {actual}.");
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}

static DownloadProgressSnapshot Progress(string kind, string json)
{
    if (!DownloadProgressParser.TryParse(DownloadProgressParser.Marker + kind + "|" + json, out var p) || p is null)
        throw new Exception("Progress was not parsed.");
    return p;
}

static ProcessStartInfo PlaylistFixture(params string[] arguments)
{
    var executable = Environment.ProcessPath ?? throw new Exception("Missing fixture executable.");
    var start = new ProcessStartInfo(executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
    if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach (var argument in arguments)
        start.ArgumentList.Add(argument);
    return start;
}

static DownloadRequest Request(string id) =>
    new("https://example.invalid/" + id, id, "fixture-folder", false, true, false, true, "Best (VBR 0)", "Best");

static void WithQueueFile(Action<string> test)
{
    var directory = Path.Combine(Path.GetTempPath(), "MediaM8-regression-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try { test(Path.Combine(directory, "queue.json")); }
    finally { Directory.Delete(directory, recursive: true); }
}

static void WithSettings(Action<SettingsStore, string> test)
{
    var directory = Path.Combine(Path.GetTempPath(), "MediaM8-regression-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        var path = Path.Combine(directory, "settings.json");
        test(new SettingsStore(path), path);
    }
    finally { Directory.Delete(directory, recursive: true); }
}

static UpdateAsset Select(string json, bool portable)
{
    using var d = JsonDocument.Parse(json);
    return UpdateAssetSelector.Select(d.RootElement, new Version(0, 2, 1), new Version(0, 2, 0), portable);
}

static string Release(bool portable = true, bool validDigest = true, bool draft = false,
    bool prerelease = false, string tag = "v0.2.1", bool foreignUrl = false)
{
    const string baseUrl = "https://github.com/Zeekroket/Media-M8/releases/download/v0.2.1/";
    const string portableName = "MediaM8-0.2.1-win-x64-portable.zip";
    const string setupName = "MediaM8-0.2.1-win-x64-setup.exe";
    var assets = new List<object>
    {
        new { name = setupName, digest = "sha256:" + new string('b', 64), browser_download_url = baseUrl + setupName }
    };
    if (portable)
        assets.Add(new { name = portableName, digest = validDigest ? "sha256:" + new string('a', 64) : null,
            browser_download_url = (foreignUrl ? "https://example.invalid/" : baseUrl) + portableName });
    return JsonSerializer.Serialize(new { tag_name = tag, html_url = "https://github.com/Zeekroket/Media-M8/releases/tag/" + tag, draft, prerelease, assets });
}
