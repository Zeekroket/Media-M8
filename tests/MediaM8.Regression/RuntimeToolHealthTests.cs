using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaM8;

internal static class RuntimeToolHealthTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Tool health: no receipt means legacy, never create retrospective evidence", () => WithRoot(root =>
        {
            SeedTools(root);
            var report = Check(root);
            Equal(RuntimeToolState.Legacy, report.OverallState);
            Equal(true, report.Items.All(i => i.Receipt?.State == ToolReceiptState.Legacy));
            Equal(false, Directory.Exists(Path.Combine(root, "provenance")));
        })),
        ("Tool health: actual acquisition receipt and all matching member bytes", () => WithRoot(root =>
        {
            foreach (var kind in Enum.GetValues<RuntimeToolKind>())
                ActivateFixture(root, kind);
            var report = Check(root);
            Equal(RuntimeToolState.Ready, report.OverallState);
            Equal(4, report.Items.Count);
            Equal(true, report.Items.All(i => i.Receipt?.State == ToolReceiptState.Match &&
                i.Receipt.Release is not null && i.Receipt.ObservedAtUtc is not null));
            Equal(true, report.Items.All(i => i.Receipt!.Detail.Contains("Independent publisher verification was not performed.")));
        })),
        ("Tool health: digest mismatch blocks startup even at the same file size", () => WithRoot(root =>
        {
            SeedTools(root);
            WriteReceipt(root, RuntimeToolKind.YtDlp);
            var path = Path.Combine(root, "yt-dlp.exe");
            var bytes = File.ReadAllBytes(path);
            bytes[0] ^= 0xff;
            File.WriteAllBytes(path, bytes);
            var started = new List<string>();
            var report = Check(root, started);
            Equal(RuntimeToolState.AttentionRequired, report.OverallState);
            Equal(ToolReceiptState.Changed, report.Items[0].Receipt!.State);
            Equal(false, started.Contains("yt-dlp.exe"));
            Equal(true, bytes.SequenceEqual(File.ReadAllBytes(path)));
        })),
        ("Tool health: FFmpeg pair mismatch blocks both member checks", () => WithRoot(root =>
        {
            SeedTools(root);
            WriteReceipt(root, RuntimeToolKind.FFmpeg);
            File.AppendAllText(Path.Combine(root, "ffprobe.exe"), "changed");
            var started = new List<string>();
            var report = Check(root, started);
            Equal(false, started.Contains("ffmpeg.exe"));
            Equal(false, started.Contains("ffprobe.exe"));
            Equal(true, report.Items.Where(i => i.Name is "FFmpeg" or "ffprobe")
                .All(i => i.Receipt?.State == ToolReceiptState.Changed));
        })),
        ("Tool health: malformed, duplicate, unsupported or contradictory receipts remain untouched", () => WithRoot(root =>
        {
            SeedTools(root);
            var kind = RuntimeToolKind.YtDlp;
            var receipt = WriteReceipt(root, kind);
            var valid = File.ReadAllText(receipt);
            var variants = new List<string> { "not json", valid.Replace("\"SchemaVersion\":1", "\"SchemaVersion\":1,\"SchemaVersion\":1"), "{}" };
            foreach (var mutate in new Action<JsonObject>[]
            {
                r => r["SchemaVersion"] = 2,
                r => r["Repository"] = "other/project",
                r => r["IndependentPublisherVerification"] = "Verified",
                r => r["Payload"]!["MeasuredSha256"] = new string('a',64),
                r => r["Members"]![0]!["Sha256"] = new string('b',64),
                r => r["Members"]![0]!["Name"] = "wrong.exe"
            })
            {
                var node = JsonNode.Parse(valid)!.AsObject();
                mutate(node);
                variants.Add(node.ToJsonString());
            }
            foreach (var text in variants)
            {
                File.WriteAllText(receipt, text);
                var started = new List<string>();
                var report = Check(root, started);
                Equal(ToolReceiptState.Invalid, report.Items[0].Receipt!.State);
                Equal(false, started.Contains("yt-dlp.exe"));
                Equal(text, File.ReadAllText(receipt));
            }
        })),
        ("Tool health: oversized or locked receipt cannot certify a tool", () => WithRoot(root =>
        {
            SeedTools(root);
            var receipt = WriteReceipt(root, RuntimeToolKind.Deno);
            File.WriteAllBytes(receipt, new byte[1024 * 1024 + 1]);
            Equal(ToolReceiptState.Invalid, RuntimeToolReceipt.Inspect(root, RuntimeToolKind.Deno, default).State);
            WriteReceipt(root, RuntimeToolKind.Deno);
            if (OperatingSystem.IsWindows())
            {
                using var locked = new FileStream(receipt, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Equal(ToolReceiptState.Invalid, RuntimeToolReceipt.Inspect(root, RuntimeToolKind.Deno, default).State);
            }
        })),
        ("Tool health: pending recovery is reported without launching any tools or changing markers", () => WithRoot(root =>
        {
            SeedTools(root);
            var marker = Path.Combine(root, ".mediam8-ffmpeg-activation.json");
            File.WriteAllText(marker, "interrupted");
            var started = new List<string>();
            var report = Check(root, started);
            Equal(RuntimeToolState.RecoveryRequired, report.OverallState);
            Equal(0, started.Count);
            Equal("interrupted", File.ReadAllText(marker));
            Equal(true, report.Items.Any(i => i.Name == "FFmpeg/ffprobe" && i.Detail.StartsWith("Recovery is pending")));
        })),
        ("Tool health: missing or non-starting tool cannot be ready", () => WithRoot(root =>
        {
            SeedTools(root);
            File.Delete(Path.Combine(root, "ffprobe.exe"));
            var report = Check(root, fail: "deno.exe");
            Equal(RuntimeToolState.Missing, report.OverallState);
            Equal(RuntimeToolState.Missing, report.Items.Single(i => i.Name == "FFmpeg").State);
            Equal(RuntimeToolState.Missing, report.Items.Single(i => i.Name == "Deno").State);
        })),
        ("Tool health: matching receipt is not a newer-version or online-check guarantee", () => WithRoot(root =>
        {
            SeedTools(root);
            foreach (var kind in Enum.GetValues<RuntimeToolKind>()) WriteReceipt(root, kind);
            var report = Check(root, latest: _ => throw new HttpRequestException("offline"));
            Equal(RuntimeToolState.VersionUnknown, report.OverallState);
            Equal(ToolReceiptState.Match, report.Items[0].Receipt!.State);
            Equal(null, report.Items[0].LatestVersion);
            Equal(RuntimeToolState.VersionUnknown, Check(root, latest: _ => "invalid").OverallState);
            var newer = Check(root, latest: url => url.Contains("yt-dlp") ? "2026.12.01" : "v2.9.9");
            Equal(RuntimeToolState.UpdateAvailable, newer.OverallState);
            Equal(ToolReceiptState.Match, newer.Items[0].Receipt!.State);
        })),
        ("Tool health: legacy provenance remains visible even when update is available", () => WithRoot(root =>
        {
            SeedTools(root);
            var report = Check(root, latest: url => url.Contains("yt-dlp") ? "2026.12.01" : "v2.9.9");
            Equal(RuntimeToolState.UpdateAvailable, report.OverallState);
            Equal(ToolReceiptState.Legacy, report.Items[0].Receipt!.State);
        })),
        ("Tool health: product roots do not share receipt state or repair each other", () => WithRoot(root =>
        {
            var installed = Directory.CreateDirectory(Path.Combine(root,"installed")).FullName;
            var portable = Directory.CreateDirectory(Path.Combine(root,"portable")).FullName;
            SeedTools(installed);
            SeedTools(portable);
            WriteReceipt(installed, RuntimeToolKind.YtDlp);
            Equal(ToolReceiptState.Match, Check(installed).Items[0].Receipt!.State);
            Equal(ToolReceiptState.Legacy, Check(portable).Items[0].Receipt!.State);
            Equal(false, Directory.Exists(Path.Combine(portable,"provenance")));
        })),
        ("Tool health: check honours exclusive update lease", () => WithRoot(root =>
        {
            if (!OperatingSystem.IsWindows()) return;
            SeedTools(root);
            using var lease = RuntimeToolUse.Open(root, exclusive: true);
            try { Check(root); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Health check bypassed exclusive update lease.");
        }))
    ];

    private static RuntimeToolHealthReport Check(string root, List<string>? started = null,
        string? fail = null, Func<string,string>? latest = null) =>
        RuntimeToolHealthChecker.CheckAsync(root, default,
            (path, _, _) =>
            {
                var name = Path.GetFileName(path);
                started?.Add(name);
                var version = name switch
                {
                    "yt-dlp.exe" => "2026.11.23",
                    "deno.exe" => "deno 2.9.8 (stable)",
                    _ => name + " version fixture"
                };
                return Task.FromResult((name != fail, version));
            },
            (url, _) => Task.FromResult(latest?.Invoke(url) ?? (url.Contains("yt-dlp") ? "2026.11.23" : "v2.9.8")))
            .GetAwaiter().GetResult();

    private static void SeedTools(string root)
    {
        foreach (var kind in Enum.GetValues<RuntimeToolKind>())
            foreach (var member in RuntimeToolSource.For(kind).Members)
                File.WriteAllText(Path.Combine(root, member), "synthetic " + member);
    }

    private static AcquiredRuntimeTools BuildAcquired(string directory, RuntimeToolKind kind)
    {
        var source = RuntimeToolSource.For(kind);
        var members = source.Members.Select(name =>
        {
            var bytes = File.ReadAllBytes(Path.Combine(directory,name));
            return new RuntimeToolMember(name, name, bytes.Length, Hash(bytes));
        }).ToArray();
        var payloadHash = kind == RuntimeToolKind.YtDlp ? members[0].Sha256 : new string('a',64);
        var checksumHash = new string('b',64);
        var release = new RuntimeToolRelease(source.Repository, 50, "fixture-release",
            new RuntimeToolAsset(102, source.PayloadName, kind == RuntimeToolKind.YtDlp ? members[0].Size : 100, payloadHash),
            new RuntimeToolAsset(101, source.ChecksumName, 100, checksumHash));
        return new AcquiredRuntimeTools(kind, release, payloadHash, checksumHash, members, directory);
    }

    private static void ActivateFixture(string root, RuntimeToolKind kind)
    {
        var stage = Directory.CreateDirectory(Path.Combine(root,"fixture-" + kind)).FullName;
        foreach (var name in RuntimeToolSource.For(kind).Members)
            File.WriteAllText(Path.Combine(stage,name), "synthetic " + name);
        RuntimeToolAcquisition.Activate(BuildAcquired(stage,kind),root,default,_ => { });
    }

    private static string WriteReceipt(string root, RuntimeToolKind kind)
    {
        var acquired = BuildAcquired(root,kind);
        var receipt = new
        {
            SchemaVersion = 1,
            ObservedAtUtc = DateTimeOffset.UtcNow,
            acquired.Release.Repository,
            ReleaseId = acquired.Release.Id,
            acquired.Release.Tag,
            Payload = new { acquired.Release.Payload.Id, acquired.Release.Payload.Name, acquired.Release.Payload.Size,
                ExpectedSha256 = acquired.Release.Payload.Sha256, MeasuredSha256 = acquired.MeasuredPayloadSha256 },
            Checksum = new { acquired.Release.Checksum.Id, acquired.Release.Checksum.Name, acquired.Release.Checksum.Size,
                ExpectedSha256 = acquired.Release.Checksum.Sha256, MeasuredSha256 = acquired.MeasuredChecksumSha256 },
            acquired.Members,
            Verification = "GitHub release metadata and named upstream checksum matched; installed member hashes matched",
            IndependentPublisherVerification = "Not performed"
        };
        var dir = Directory.CreateDirectory(Path.Combine(root,"provenance")).FullName;
        var path = Path.Combine(dir,kind.ToString().ToLowerInvariant()+".json");
        File.WriteAllText(path,JsonSerializer.Serialize(receipt));
        return path;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static void WithRoot(Action<string> test)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"MediaM8-health-"+Guid.NewGuid().ToString("N"))).FullName;
        try { test(root); }
        finally { Directory.Delete(root,true); }
    }

    private static void Equal<T>(T expected,T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected,actual))
            throw new Exception($"Expected {expected}, got {actual}");
    }
}
