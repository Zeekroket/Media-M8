using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaM8;

internal static class RuntimeToolAcquisitionTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Tools: resolve exact repository, mutable tag and asset IDs", () =>
        {
            foreach (var kind in Enum.GetValues<RuntimeToolKind>())
            {
                var fixture = new Fixture(kind);
                var release = fixture.Parse();
                Equal(fixture.Source.Repository, release.Repository);
                Equal(50L, release.Id);
                Equal(fixture.Tag, release.Tag);
                Equal(101L, release.Checksum.Id);
                Equal(102L, release.Payload.Id);
                Equal(Hash(fixture.Payload), release.Payload.Sha256);
            }
        }),
        ("Tools: reject missing, duplicate and case-variant asset names", () =>
        {
            var f = new Fixture(RuntimeToolKind.YtDlp);
            RejectMetadata(f, root => root["assets"]!.AsArray().RemoveAt(1));
            RejectMetadata(f, root => root["assets"]!.AsArray().Add(root["assets"]![1]!.DeepClone()));
            RejectMetadata(f, root => root["assets"]![1]!["name"] = "YT-DLP.EXE");
        }),
        ("Tools: reject draft, prerelease, unexpected tag and invalid identity", () =>
        {
            var f = new Fixture(RuntimeToolKind.FFmpeg);
            RejectMetadata(f, root => root["draft"] = true);
            RejectMetadata(f, root => root["prerelease"] = true);
            RejectMetadata(f, root => root["tag_name"] = "v1");
            RejectMetadata(f, root => root["tag_name"] = "../latest");
            RejectMetadata(f, root => root["id"] = 0);
            RejectMetadata(f, root => root["assets"]![1]!["id"] = 101);
        }),
        ("Tools: reject wrong source, missing/invalid digest, state and size", () =>
        {
            var f = new Fixture(RuntimeToolKind.Deno);
            RejectMetadata(f, root => root["assets"]![1]!["url"] = "https://example.invalid/102");
            RejectMetadata(f, root => root["assets"]![1]!["browser_download_url"] = "https://github.com/other/repo/releases/download/v1/deno-x86_64-pc-windows-msvc.zip");
            RejectMetadata(f, root => root["assets"]![1]!.AsObject().Remove("digest"));
            RejectMetadata(f, root => root["assets"]![1]!["digest"] = "sha256:abc");
            RejectMetadata(f, root => root["assets"]![1]!["digest"] = "md5:" + new string('a', 64));
            RejectMetadata(f, root => root["assets"]![1]!["state"] = "new");
            RejectMetadata(f, root => root["assets"]![1]!["size"] = 0);
            RejectMetadata(f, root => root["assets"]![1]!["size"] = 2L * 1024 * 1024 * 1024);
            RejectMetadata(f, root => root["assets"]![0]!["size"] = 1024 * 1024 + 1);
        }),
        ("Tools: reject duplicate metadata properties", () =>
        {
            var f = new Fixture(RuntimeToolKind.YtDlp);
            using var json = JsonDocument.Parse(f.Metadata().ToJsonString().Replace("\"id\":50", "\"id\":51,\"id\":50"));
            Throws<InvalidOperationException>(() => RuntimeToolAcquisition.ParseRelease(f.Kind, json.RootElement));
        }),
        ("Tools: named checksum exact target, case and binary marker", () =>
        {
            var hash = new string('a', 64);
            Equal(hash, RuntimeToolAcquisition.ParseChecksum(RuntimeToolKind.YtDlp,
                hash + "  other.exe\r\n" + hash.ToUpperInvariant() + " *yt-dlp.exe\r\n"));
            foreach (var text in new[] { hash + "  not-yt-dlp.exe", hash + "  YT-DLP.EXE",
                hash + "  yt-dlp.exe.bak", hash, "garbage " + hash + " yt-dlp.exe",
                hash + "  yt-dlp.exe\n" + hash + "  yt-dlp.exe",
                hash + "  yt-dlp.exe\n" + new string('b', 64) + "  yt-dlp.exe",
                hash + "  yt-dlp.exe\n" + hash + "  YT-DLP.EXE" })
                Throws<InvalidOperationException>(() => RuntimeToolAcquisition.ParseChecksum(RuntimeToolKind.YtDlp, text));
        }),
        ("Tools: Deno PowerShell checksum uses exact fields and filename", () =>
        {
            var f = new Fixture(RuntimeToolKind.Deno);
            var text = Encoding.UTF8.GetString(f.Checksum);
            Equal(Hash(f.Payload), RuntimeToolAcquisition.ParseChecksum(f.Kind, text));
            foreach (var bad in new[] { text.Replace("SHA256", "SHA512"),
                text.Replace(f.Source.PayloadName, "not-" + f.Source.PayloadName),
                text + "\nHash : " + new string('a', 64),
                text.Replace("Hash :", "Something :"), text.Replace("Path :", "Hash :"),
                text + "\nOther : " + new string('a', 64) })
                Throws<InvalidOperationException>(() => RuntimeToolAcquisition.ParseChecksum(f.Kind, bad));
        }),
        ("Tools: same release snapshot used for checksum and executable, receipt records installed hashes", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                var seen = new List<string>();
                using var client = f.Client((request, _) =>
                {
                    seen.Add(request.RequestUri!.AbsolutePath);
                    return f.Response(request);
                });
                File.WriteAllText(Path.Combine(tools, "unrelated.txt"), "keep");
                var acquired = Acquire(client, f, stage);
                Equal(3, seen.Count);
                Equal("/repos/yt-dlp/yt-dlp/releases/latest", seen[0]);
                Equal("/repos/yt-dlp/yt-dlp/releases/assets/101", seen[1]);
                Equal("/repos/yt-dlp/yt-dlp/releases/assets/102", seen[2]);
                Equal(false, File.Exists(Path.Combine(tools, "yt-dlp.exe")));
                RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None);
                Equal(Hash(f.Payload), Hash(File.ReadAllBytes(Path.Combine(tools, "yt-dlp.exe"))));
                var receipt = File.ReadAllText(Path.Combine(tools, "provenance", "ytdlp.json"));
                using var json = JsonDocument.Parse(receipt);
                Equal(1, json.RootElement.GetProperty("SchemaVersion").GetInt32());
                Equal(50L, json.RootElement.GetProperty("ReleaseId").GetInt64());
                Equal("Not performed", json.RootElement.GetProperty("IndependentPublisherVerification").GetString());
                Equal(Hash(f.Payload), json.RootElement.GetProperty("Payload").GetProperty("MeasuredSha256").GetString());
                Equal(Hash(f.Checksum), json.RootElement.GetProperty("Checksum").GetProperty("MeasuredSha256").GetString());
                Equal(false, receipt.Contains(stage, StringComparison.Ordinal));
                Equal("keep", File.ReadAllText(Path.Combine(tools, "unrelated.txt")));
            })),
        ("Tools: FFmpeg resolves mutable latest once and extracts only expected members", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.FFmpeg, Zip(("release/bin/ffmpeg.exe", "ffmpeg"),
                    ("release/bin/ffprobe.exe", "ffprobe"), ("release/README.txt", "ignore"), ("../outside.txt", "ignore")));
                var seen = new List<string>();
                using var client = f.Client((request, _) =>
                {
                    seen.Add(request.RequestUri!.AbsolutePath);
                    return f.Response(request);
                });
                var acquired = Acquire(client, f, stage);
                Equal(3, seen.Count);
                Equal("/repos/yt-dlp/FFmpeg-Builds/releases/tags/latest", seen[0]);
                Equal(2, acquired.Members.Length);
                Equal("release/bin/ffmpeg.exe", acquired.Members[0].ArchiveMember);
                RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None);
                Equal("ffmpeg", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal("ffprobe", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
                Equal(false, File.Exists(Path.Combine(tools, "README.txt")));
                Equal(false, File.Exists(Path.Combine(Path.GetDirectoryName(stage)!, "outside.txt")));
            })),
        ("Tools: Deno verified archive and structured checksum", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.Deno, Zip(("deno.exe", "deno")));
                using var client = f.Client();
                var acquired = Acquire(client, f, stage);
                RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None);
                Equal("deno", File.ReadAllText(Path.Combine(tools, "deno.exe")));
                Equal(true, File.Exists(Path.Combine(tools, "provenance", "deno.json")));
            })),
        ("Tools: changed checksum bytes cannot reach payload or activation", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                var changed = f.Checksum.ToArray();
                changed[0] = changed[0] == (byte)'a' ? (byte)'b' : (byte)'a';
                var calls = 0;
                using var client = f.Client((request, _) =>
                {
                    calls++;
                    return calls == 2 ? Bytes(changed) : f.Response(request);
                });
                File.WriteAllText(Path.Combine(tools, "yt-dlp.exe"), "old");
                Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                Equal(2, calls);
                Equal("old", File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")));
                Equal(false, Directory.Exists(Path.Combine(tools, "provenance")));
            })),
        ("Tools: verified checksum must agree with snapshot payload digest", () =>
            WithDirectory((stage, _) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp, checksumOverride: new string('a', 64) + "  yt-dlp.exe\n");
                var calls = 0;
                using var client = f.Client((request, _) => { calls++; return f.Response(request); });
                Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                Equal(2, calls);
            })),
        ("Tools: reject replacement payload bytes of the same size", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                File.WriteAllText(Path.Combine(tools, "yt-dlp.exe"), "old");
                using var client = f.Client((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/102")
                    ? Bytes(new byte[f.Payload.Length]) : f.Response(request));
                Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                Equal("old", File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")));
            })),
        ("Tools: reject incorrect Content-Length or incomplete/oversized transfer", () =>
        {
            foreach (var delta in new[] { -1, 1 })
                WithDirectory((stage, _) =>
                {
                    var f = new Fixture(RuntimeToolKind.YtDlp);
                    using var client = f.Client((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/102")
                        ? Bytes(new byte[f.Payload.Length + delta]) : f.Response(request));
                    Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                });
        }),
        ("Tools: reject absent, duplicate or unsafe expected archive members", () =>
        {
            foreach (var zip in new[] { Zip(("bin/ffmpeg.exe", "a")),
                Zip(("bin/ffmpeg.exe", "a"), ("bin/ffprobe.exe", "b"), ("other/ffprobe.exe", "c")),
                Zip(("bin/ffmpeg.exe", "a"), ("../ffprobe.exe", "b")),
                Zip(("bin/FFMPEG.EXE", "a"), ("bin/ffprobe.exe", "b")),
                Zip(("bin/ffmpeg.exe", "a"), ("bin/ffprobe.exe", "")) })
                WithDirectory((stage, tools) =>
                {
                    var f = new Fixture(RuntimeToolKind.FFmpeg, zip);
                    using var client = f.Client();
                    Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                    Equal(0, Directory.GetFiles(tools).Length);
                });
        }),
        ("Tools: allow only documented HTTPS asset redirect origins", () =>
        {
            Equal(true, RuntimeToolAcquisition.IsAllowedAssetRedirect(new Uri("https://release-assets.githubusercontent.com/object?fixture=1")));
            Equal(true, RuntimeToolAcquisition.IsAllowedAssetRedirect(new Uri("https://objects.githubusercontent.com/object")));
            foreach (var uri in new[] { "http://release-assets.githubusercontent.com/object",
                "https://release-assets.githubusercontent.com.evil.invalid/object",
                "https://user@release-assets.githubusercontent.com/object",
                "https://release-assets.githubusercontent.com:444/object", "https://github.com/other/repo",
                "https://release-assets.githubusercontent.com/object#fragment" })
                Equal(false, RuntimeToolAcquisition.IsAllowedAssetRedirect(new Uri(uri)));
        }),
        ("Tools: follow approved asset redirect without resolving latest again", () =>
            WithDirectory((stage, _) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                var calls = 0;
                using var client = f.Client((request, _) =>
                {
                    calls++;
                    if (request.RequestUri!.AbsolutePath.EndsWith("/101"))
                    {
                        Equal("application/octet-stream", request.Headers.Accept.Single().MediaType);
                        return Redirect("https://release-assets.githubusercontent.com/checksum");
                    }
                    if (request.RequestUri.Host == "release-assets.githubusercontent.com")
                        return Bytes(f.Checksum);
                    return f.Response(request);
                });
                Acquire(client, f, stage);
                Equal(4, calls);
            })),
        ("Tools: reject unexpected redirect, missing asset and API limit without fallback", () =>
        {
            foreach (var response in new Func<HttpResponseMessage>[]
                { () => Redirect("https://example.invalid/checksum"),
                  () => new(HttpStatusCode.NotFound), () => new(HttpStatusCode.Forbidden) })
                WithDirectory((stage, _) =>
                {
                    var f = new Fixture(RuntimeToolKind.YtDlp);
                    var calls = 0;
                    using var client = f.Client((request, _) => ++calls == 2 ? response() : f.Response(request));
                    Throws<InvalidOperationException>(() => Acquire(client, f, stage));
                    Equal(2, calls);
                });
        }),
        ("Tools: offline or cancelled acquisition leaves active tools unchanged", () =>
        {
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                File.WriteAllText(Path.Combine(tools, "yt-dlp.exe"), "old");
                using var client = f.Client((_, _) => throw new HttpRequestException("offline fixture"));
                Throws<HttpRequestException>(() => Acquire(client, f, stage));
                Equal("old", File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")));
            });
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                File.WriteAllText(Path.Combine(tools, "yt-dlp.exe"), "old");
                using var cts = new CancellationTokenSource();
                using var client = f.Client((request, token) =>
                {
                    if (request.RequestUri!.AbsolutePath.EndsWith("/102")) cts.Cancel();
                    token.ThrowIfCancellationRequested();
                    return f.Response(request);
                });
                Throws<OperationCanceledException>(() => Acquire(client, f, stage, cts.Token));
                Equal("old", File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")));
            });
        }),
        ("Tools: changed staged member leaves all active group members untouched", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.FFmpeg, Zip(("bin/ffmpeg.exe", "new-a"), ("bin/ffprobe.exe", "new-b")));
                using var client = f.Client();
                var acquired = Acquire(client, f, stage);
                File.WriteAllText(Path.Combine(tools, "ffmpeg.exe"), "old-a");
                File.WriteAllText(Path.Combine(tools, "ffprobe.exe"), "old-b");
                File.WriteAllText(Path.Combine(stage, "ffprobe.exe"), "bad-b");
                Throws<InvalidOperationException>(() => RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None));
                Equal("old-a", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal("old-b", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
                Equal(false, Directory.Exists(Path.Combine(tools, "provenance")));
            })),
        ("Tools: cancellation before activation cannot replace old bytes or receipt", () =>
            WithDirectory((stage, tools) =>
            {
                var f = new Fixture(RuntimeToolKind.YtDlp);
                using var client = f.Client();
                var acquired = Acquire(client, f, stage);
                File.WriteAllText(Path.Combine(tools, "yt-dlp.exe"), "old");
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                Throws<OperationCanceledException>(() => RuntimeToolAcquisition.Activate(acquired, tools, cts.Token));
                Equal("old", File.ReadAllText(Path.Combine(tools, "yt-dlp.exe")));
                Equal(false, Directory.Exists(Path.Combine(tools, "provenance")));
            })),
        ("Tools recovery: restore members and receipt after every partial replacement boundary", () =>
        {
            foreach (var boundary in new[] { 0, 1, 2 })
                WithDirectory((stage, tools) =>
                {
                    var acquired = Pair(stage);
                    SeedPair(tools);
                    File.WriteAllText(Path.Combine(tools, "unrelated.txt"), "keep");
                    Throws<InvalidOperationException>(() => RuntimeToolAcquisition.Activate(acquired, tools,
                        CancellationToken.None, afterReplacement: i =>
                        {
                            if (i == boundary) throw new IOException("injected replacement boundary");
                        }));
                    AssertOldPair(tools);
                    Equal("keep", File.ReadAllText(Path.Combine(tools, "unrelated.txt")));
                    Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
                    Equal(0, Directory.GetDirectories(tools, ".mediam8-activation-*").Length);
                });
        }),
        ("Tools recovery: failed initial group activation removes only newly placed files", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                File.WriteAllText(Path.Combine(tools, "unrelated.txt"), "keep");
                Throws<InvalidOperationException>(() => RuntimeToolAcquisition.Activate(acquired, tools,
                    CancellationToken.None, afterReplacement: i =>
                    {
                        if (i == 2) throw new IOException("injected receipt boundary");
                    }));
                Equal(false, File.Exists(Path.Combine(tools, "ffmpeg.exe")));
                Equal(false, File.Exists(Path.Combine(tools, "ffprobe.exe")));
                Equal(false, File.Exists(Receipt(tools)));
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
                Equal("keep", File.ReadAllText(Path.Combine(tools, "unrelated.txt")));
            })),
        ("Tools recovery: locked existing target fails before activation", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                using (var locked = new FileStream(Path.Combine(tools, "ffprobe.exe"), FileMode.Open,
                    FileAccess.Read, FileShare.None))
                    Throws<IOException>(() => RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None));
                AssertOldPair(tools);
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
            })),
        ("Tools recovery: blocked rollback retains evidence and blocks pair until retry", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                FileStream? locked = null;
                try
                {
                    Throws<InvalidOperationException>(() => RuntimeToolAcquisition.Activate(acquired, tools,
                        CancellationToken.None, afterReplacement: i =>
                        {
                            if (i != 0) return;
                            locked = new FileStream(Path.Combine(tools, "ffmpeg.exe"), FileMode.Open,
                                FileAccess.Read, FileShare.None);
                            throw new IOException("injected rollback contention");
                        }));
                    Equal(true, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
                    var blocked = RuntimeToolManager.GetToolPaths(tools);
                    Equal<string?>(null, blocked.FFmpeg);
                    Equal<string?>(null, blocked.FFprobe);
                    Equal(true, Directory.GetDirectories(tools, ".mediam8-activation-*").Length == 1);
                }
                finally { locked?.Dispose(); }
                RuntimeToolRecovery.Recover(tools, RuntimeToolKind.FFmpeg);
                AssertOldPair(tools);
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
                Equal(true, RuntimeToolManager.GetToolPaths(tools).FFmpeg is not null);
            })),
        ("Tools recovery: restart restores a persisted partial activation", () =>
            WithDirectory((stage, tools) =>
            {
                SeedPair(tools);
                var id = Guid.NewGuid().ToString("N");
                var workspace = Directory.CreateDirectory(Path.Combine(tools, ".mediam8-activation-" + id)).FullName;
                var targets = new[] { Path.Combine(tools, "ffmpeg.exe"), Path.Combine(tools, "ffprobe.exe"), Receipt(tools) };
                var entries = targets.Select((target, i) =>
                {
                    var old = File.ReadAllBytes(target);
                    File.WriteAllBytes(Path.Combine(workspace, "old-" + i), old);
                    return new ToolActivationEntry(Hash(old), Hash(Encoding.UTF8.GetBytes("candidate-" + i)));
                }).ToArray();
                var record = new ToolActivationRecord(1, "ffmpeg", id, entries);
                var serialized = JsonSerializer.Serialize(record);
                File.WriteAllText(Path.Combine(workspace, "record.json"), serialized);
                File.WriteAllText(Path.Combine(tools, ".mediam8-ffmpeg-activation.json"), serialized);
                File.WriteAllText(targets[0], "candidate-0");
                Equal<string?>(null, RuntimeToolManager.GetToolPaths(tools).FFmpeg);
                RuntimeToolRecovery.Recover(tools, RuntimeToolKind.FFmpeg);
                AssertOldPair(tools);
                Equal(false, Directory.Exists(workspace));
            })),
        ("Tools recovery: unknown active bytes fail closed and remain untouched", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                Throws<InvalidOperationException>(() => RuntimeToolAcquisition.Activate(acquired, tools,
                    CancellationToken.None, afterReplacement: i =>
                    {
                        if (i != 0) return;
                        File.WriteAllText(Path.Combine(tools, "ffmpeg.exe"), "unexpected-user-bytes");
                        throw new IOException("injected external change");
                    }));
                Equal("unexpected-user-bytes", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal("old-b", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
                Equal("old-receipt", File.ReadAllText(Receipt(tools)));
                Equal(true, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
                Throws<InvalidOperationException>(() => RuntimeToolRecovery.Recover(tools, RuntimeToolKind.FFmpeg));
                Equal(true, Directory.GetDirectories(tools, ".mediam8-activation-*").Length == 1);
            })),
        ("Tools recovery: malformed record and unrelated directory are retained", () =>
            WithDirectory((stage, tools) =>
            {
                SeedPair(tools);
                var marker = Path.Combine(tools, ".mediam8-ffmpeg-activation.json");
                File.WriteAllText(marker, "{invalid");
                var unrelated = Directory.CreateDirectory(Path.Combine(tools, ".mediam8-activation-user")).FullName;
                File.WriteAllText(Path.Combine(unrelated, "user.txt"), "keep");
                Throws<InvalidOperationException>(() => RuntimeToolRecovery.Recover(tools, RuntimeToolKind.FFmpeg));
                Equal("{invalid", File.ReadAllText(marker));
                Equal("keep", File.ReadAllText(Path.Combine(unrelated, "user.txt")));
                Equal<string?>(null, RuntimeToolManager.GetToolPaths(tools).FFmpeg);
                AssertOldPair(tools);
            })),
        ("Tools recovery: cancellation after activation boundary completes verified group", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                using var cts = new CancellationTokenSource();
                RuntimeToolAcquisition.Activate(acquired, tools, cts.Token,
                    afterReplacement: i => { if (i == 0) cts.Cancel(); });
                Equal(true, cts.IsCancellationRequested);
                Equal("new-a", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal("new-b", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
                using var receipt = JsonDocument.Parse(File.ReadAllText(Receipt(tools)));
                Equal(1, receipt.RootElement.GetProperty("SchemaVersion").GetInt32());
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
            })),
        ("Tools recovery: cooperating readers share and writers exclude within one directory", () =>
            WithDirectory((stage, tools) =>
            {
                using (var a = RuntimeToolUse.Open(tools, exclusive: false))
                using (var b = RuntimeToolUse.Open(tools, exclusive: false))
                using (var independent = RuntimeToolUse.Open(stage, exclusive: true))
                    Throws<InvalidOperationException>(() => RuntimeToolUse.Open(tools, exclusive: true).Dispose());
                using (var writer = RuntimeToolUse.Open(tools, exclusive: true))
                {
                    Throws<InvalidOperationException>(() => RuntimeToolUse.Open(tools, exclusive: false).Dispose());
                    Throws<InvalidOperationException>(() => RuntimeToolUse.Open(tools, exclusive: true).Dispose());
                }
                using var reader = RuntimeToolUse.Open(tools, exclusive: false);
            })),
        ("Tools recovery: receipt path conflict preserves existing executables", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                File.Delete(Receipt(tools));
                Directory.CreateDirectory(Receipt(tools));
                File.WriteAllText(Path.Combine(Receipt(tools), "keep.txt"), "keep");
                Throws<IOException>(() => RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None));
                Equal("old-a", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal("old-b", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
                Equal("keep", File.ReadAllText(Path.Combine(Receipt(tools), "keep.txt")));
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
            })),
        ("Tools recovery: owned cleanup leaves unrelated workspace files intact", () =>
            WithDirectory((stage, tools) =>
            {
                var acquired = Pair(stage);
                SeedPair(tools);
                string? unrelated = null;
                RuntimeToolAcquisition.Activate(acquired, tools, CancellationToken.None,
                    afterReplacement: i =>
                    {
                        if (i != 0) return;
                        var directory = Directory.GetDirectories(tools, ".mediam8-activation-*").Single();
                        unrelated = Path.Combine(directory, "user.txt");
                        File.WriteAllText(unrelated, "keep");
                    });
                Equal("keep", File.ReadAllText(unrelated!));
                Equal("new-a", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
                Equal(false, RuntimeToolRecovery.IsPending(tools, RuntimeToolKind.FFmpeg));
            })),
        ("Tools recovery: incomplete legacy pair is not returned for execution", () =>
            WithDirectory((stage, tools) =>
            {
                File.WriteAllText(Path.Combine(tools, "ffmpeg.exe"), "old-a");
                var paths = RuntimeToolManager.GetToolPaths(tools);
                Equal<string?>(null, paths.FFmpeg);
                Equal<string?>(null, paths.FFprobe);
            }))
    ];

    private static AcquiredRuntimeTools Pair(string stage)
    {
        var fixture = new Fixture(RuntimeToolKind.FFmpeg, Zip(("bin/ffmpeg.exe", "new-a"), ("bin/ffprobe.exe", "new-b")));
        using var client = fixture.Client();
        return Acquire(client, fixture, stage);
    }

    private static string Receipt(string tools) => Path.Combine(tools, "provenance", "ffmpeg.json");

    private static void SeedPair(string tools)
    {
        File.WriteAllText(Path.Combine(tools, "ffmpeg.exe"), "old-a");
        File.WriteAllText(Path.Combine(tools, "ffprobe.exe"), "old-b");
        Directory.CreateDirectory(Path.Combine(tools, "provenance"));
        File.WriteAllText(Receipt(tools), "old-receipt");
    }

    private static void AssertOldPair(string tools)
    {
        Equal("old-a", File.ReadAllText(Path.Combine(tools, "ffmpeg.exe")));
        Equal("old-b", File.ReadAllText(Path.Combine(tools, "ffprobe.exe")));
        Equal("old-receipt", File.ReadAllText(Receipt(tools)));
    }

    private static AcquiredRuntimeTools Acquire(HttpClient client, Fixture f, string stage,
        CancellationToken token = default) =>
        RuntimeToolAcquisition.AcquireAsync(client, f.Kind, stage, (_, _, _, _) => { }, token).GetAwaiter().GetResult();

    private static void RejectMetadata(Fixture f, Action<JsonObject> change)
    {
        var root = f.Metadata();
        change(root);
        using var json = JsonDocument.Parse(root.ToJsonString());
        Throws<InvalidOperationException>(() => RuntimeToolAcquisition.ParseRelease(f.Kind, json.RootElement));
    }

    private static HttpResponseMessage Bytes(byte[] data) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };

    private static HttpResponseMessage Redirect(string url)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(url);
        return response;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        return memory.ToArray();
    }

    private static void WithDirectory(Action<string, string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "MediaM8-acquisition-test-" + Guid.NewGuid().ToString("N"));
        var stage = Directory.CreateDirectory(Path.Combine(root, "stage")).FullName;
        var tools = Directory.CreateDirectory(Path.Combine(root, "tools")).FullName;
        try { action(stage, tools); }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private sealed class Fixture
    {
        internal RuntimeToolKind Kind { get; }
        internal RuntimeToolSource Source { get; }
        internal string Tag { get; }
        internal byte[] Payload { get; }
        internal byte[] Checksum { get; }

        internal Fixture(RuntimeToolKind kind, byte[]? payload = null, string? checksumOverride = null)
        {
            Kind = kind;
            Source = RuntimeToolSource.For(kind);
            Tag = kind == RuntimeToolKind.FFmpeg ? "latest" : "v1.2.3";
            Payload = payload ?? Encoding.UTF8.GetBytes("synthetic tool bytes; never execute");
            var checksum = checksumOverride ?? (kind == RuntimeToolKind.Deno
                ? $"\r\nAlgorithm : SHA256\r\nHash : {Hash(Payload).ToUpperInvariant()}\r\nPath : C:\\a\\fixture\\{Source.PayloadName}\r\n\r\n"
                : $"{Hash(Payload)}  {Source.PayloadName}\n");
            Checksum = Encoding.UTF8.GetBytes(checksum);
        }

        internal JsonObject Metadata()
        {
            JsonObject Asset(long id, string name, byte[] bytes) => new()
            {
                ["id"] = id, ["name"] = name, ["size"] = bytes.Length, ["state"] = "uploaded",
                ["digest"] = "sha256:" + Hash(bytes),
                ["url"] = $"https://api.github.com/repos/{Source.Repository}/releases/assets/{id}",
                ["browser_download_url"] = $"https://github.com/{Source.Repository}/releases/download/{Tag}/{name}"
            };
            return new()
            {
                ["id"] = 50, ["tag_name"] = Tag, ["draft"] = false, ["prerelease"] = false,
                ["assets"] = new JsonArray(Asset(101, Source.ChecksumName, Checksum),
                    Asset(102, Source.PayloadName, Payload))
            };
        }

        internal RuntimeToolRelease Parse()
        {
            using var json = JsonDocument.Parse(Metadata().ToJsonString());
            return RuntimeToolAcquisition.ParseRelease(Kind, json.RootElement);
        }

        internal HttpResponseMessage Response(HttpRequestMessage request)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/repos/{Source.Repository}/releases/{Source.ReleaseEndpoint}")
                return Bytes(Encoding.UTF8.GetBytes(Metadata().ToJsonString()));
            if (path == $"/repos/{Source.Repository}/releases/assets/101") return Bytes(Checksum);
            if (path == $"/repos/{Source.Repository}/releases/assets/102") return Bytes(Payload);
            throw new Exception("Unexpected fixture request: " + path);
        }

        internal HttpClient Client(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage>? response = null) =>
            new(new FixtureHandler(response ?? ((request, _) => Response(request))));
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> response)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request, cancellationToken));
    }
}
