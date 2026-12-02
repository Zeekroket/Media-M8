using System.Diagnostics;
using System.Text.Json;
using MediaM8;

internal static class StorageMigrationTests
{
    internal static (string Name, Action Run)[] Cases =>
    [
        ("Storage: portable and installed roots remain independent", () => WithRoot(root =>
        {
            var portable = Path.Combine(root, "portable");
            var installed = Path.Combine(root, "installed");
            var a = new StoragePaths(portable, installed, true);
            var b = new StoragePaths(portable, installed, false);
            Equal(Path.Combine(portable, "data", "settings.json"), a.SettingsPath);
            Equal(Path.Combine(installed, "data", "queue.json"), b.QueuePath);
            Equal(Path.Combine(portable, "cache", "update-check.json"), a.UpdateCachePath);
            Equal(Path.Combine(installed, "tools"), b.ToolsDirectory);
            Equal(Path.Combine(portable, "logs"), a.LogsDirectory);
            Equal(false, Directory.Exists(portable));
            Equal(false, Directory.Exists(installed));
            Throws<IOException>(() => new StoragePaths(portable, "relative", false));
        })),
        ("Storage: clean startup creates only product-owned categories", () => WithPaths(paths =>
        {
            using var lease = Open(paths);
            Equal(true, Directory.Exists(paths.DataDirectory));
            Equal(true, Directory.Exists(paths.CacheDirectory));
            Equal(false, File.Exists(paths.SettingsPath));
            Equal(false, Directory.Exists(paths.ToolsDirectory));
            Equal(false, File.Exists(Old(paths, "queue.json.lock")));
            Equal(false, File.Exists(Old(paths, "downloaded.txt")));
        })),
        ("Storage: legacy state and cache move byte-for-byte, unrelated files stay", () => WithPaths(paths =>
        {
            var request = Request(paths);
            var fixtures = new Dictionary<string, string>
            {
                ["settings.json"] = "{ \"Appearance\": \"Dark\", \"unknown\": 42 }",
                ["queue.json"] = JsonSerializer.Serialize(new QueueSnapshot(1, true,
                    [new(request, DownloadQueueState.Pending, null)])),
                ["history.json"] = JsonSerializer.Serialize(new DownloadHistorySnapshot(1,
                    [new(DateTimeOffset.UnixEpoch, request, DownloadQueueState.Completed, null)])),
                ["presets.json"] = JsonSerializer.Serialize(new PresetSnapshot(1,
                    [new("Music", true, "320 kbps")])),
                ["update-check.json"] = "{ \"cache\": true }"
            };
            foreach (var (name, value) in fixtures) File.WriteAllText(Old(paths, name), value);
            foreach (var name in new[] { "history.json.lock", "queue.json.lock", "presets.json.lock" })
                File.WriteAllBytes(Old(paths, name), []);
            foreach (var name in new[] { "portable.flag", "SHA256SUMS.txt", "downloaded.txt", "unrelated.mp3", "queue-orphan.tmp" })
                File.WriteAllText(Old(paths, name), name);
            Directory.CreateDirectory(paths.ToolsDirectory);
            File.WriteAllText(Path.Combine(paths.ToolsDirectory, "fixture"), "tool");
            Directory.CreateDirectory(paths.LogsDirectory);
            File.WriteAllText(Path.Combine(paths.LogsDirectory, "fixture"), "log");

            using (Open(paths))
            {
                foreach (var (name, value) in fixtures)
                {
                    var target = name == "update-check.json" ? paths.UpdateCachePath : Path.Combine(paths.DataDirectory, name);
                    Equal(value, File.ReadAllText(target));
                    Equal(false, File.Exists(Old(paths, name)));
                }
                Equal("Dark", new SettingsStore(paths.SettingsPath).Read("Appearance"));
                using var queue = new QueueStore(paths.QueuePath);
                var model = new DownloadQueueModel();
                Equal<string?>(null, queue.LoadInto(model));
                Equal(request, model.Items.Single().Request);
                Equal(true, model.IsPaused);
                Equal<string?>(null, new DownloadHistoryStore(paths.HistoryPath).Read(out var history));
                Equal(request, history.Single().Request);
                Equal<string?>(null, new DownloadPresetStore(paths.PresetsPath).Read(out var presets));
                Equal("Music", presets.Single().Name);
            }
            foreach (var name in new[] { "history.json.lock", "queue.json.lock", "presets.json.lock" })
                Equal(false, File.Exists(Old(paths, name)));
            foreach (var name in new[] { "portable.flag", "SHA256SUMS.txt", "downloaded.txt", "unrelated.mp3", "queue-orphan.tmp" })
                Equal(name, File.ReadAllText(Old(paths, name)));
            Equal("tool", File.ReadAllText(Path.Combine(paths.ToolsDirectory, "fixture")));
            Equal("log", File.ReadAllText(Path.Combine(paths.LogsDirectory, "fixture")));
            using var restarted = Open(paths);
            Equal(fixtures["history.json"], File.ReadAllText(paths.HistoryPath));
        })),
        ("Storage: conflicts preserve both versions and prevent partial migration", () => WithPaths(paths =>
        {
            Directory.CreateDirectory(paths.DataDirectory);
            File.WriteAllText(paths.SettingsPath, "{\"Appearance\":\"Light\"}");
            File.WriteAllText(Old(paths, "settings.json"), "{\"Appearance\":\"Dark\"}");
            File.WriteAllText(Old(paths, "queue.json"), "{\"Version\":1,\"IsPaused\":true,\"Items\":[]}");
            Throws<IOException>(() => Open(paths).Dispose());
            Equal("{\"Appearance\":\"Light\"}", File.ReadAllText(paths.SettingsPath));
            Equal("{\"Appearance\":\"Dark\"}", File.ReadAllText(Old(paths, "settings.json")));
            Equal(true, File.Exists(Old(paths, "queue.json")));
            Equal(false, File.Exists(paths.QueuePath));
        })),
        ("Storage: malformed settings prevent activation without rewriting bytes", () => WithPaths(paths =>
        {
            File.WriteAllText(Old(paths, "settings.json"), "[]");
            Throws<InvalidDataException>(() => Open(paths).Dispose());
            Equal("[]", File.ReadAllText(Old(paths, "settings.json")));
            Equal(false, File.Exists(paths.SettingsPath));
        })),
        ("Storage: invalid queue schema blocks all moves", () => WithPaths(paths =>
        {
            File.WriteAllText(Old(paths, "settings.json"), "{}");
            File.WriteAllText(Old(paths, "queue.json"), "{\"Version\":2,\"IsPaused\":true,\"Items\":[]}");
            Throws<InvalidDataException>(() => Open(paths).Dispose());
            Equal("{}", File.ReadAllText(Old(paths, "settings.json")));
            Equal(true, File.Exists(Old(paths, "queue.json")));
            Equal(false, File.Exists(paths.SettingsPath));
        })),
        ("Storage: invalid history and preset schemas use existing validators", () =>
        {
            foreach (var (name, value) in new[]
            {
                ("history.json", "{\"Version\":2,\"Entries\":[]}"),
                ("presets.json", "{\"Version\":2,\"Presets\":[]}")
            }) WithPaths(paths =>
            {
                File.WriteAllText(Old(paths, name), value);
                Throws<InvalidDataException>(() => Open(paths).Dispose());
                Equal(value, File.ReadAllText(Old(paths, name)));
            });
        }),
        ("Storage: simulated interrupted migration resumes without replacing moved state", () => WithPaths(paths =>
        {
            Directory.CreateDirectory(paths.DataDirectory);
            File.WriteAllText(paths.SettingsPath, "{\"Appearance\":\"Dark\"}");
            File.WriteAllText(Old(paths, "presets.json"), "{\"Version\":1,\"Presets\":[]}");
            using var lease = Open(paths);
            Equal("{\"Appearance\":\"Dark\"}", File.ReadAllText(paths.SettingsPath));
            Equal(false, File.Exists(Old(paths, "presets.json")));
            Equal("{\"Version\":1,\"Presets\":[]}", File.ReadAllText(paths.PresetsPath));
        })),
        ("Storage: active legacy lock blocks migration without changing data", () => WithPaths(paths =>
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (var name in new[] { "queue.json.lock", "history.json.lock", "presets.json.lock" })
            {
                var old = Old(paths, name);
                File.WriteAllText(Old(paths, "settings.json"), "{}");
                using (var held = new FileStream(old, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    Throws<IOException>(() => Open(paths).Dispose());
                    Equal(true, File.Exists(old));
                    Equal("{}", File.ReadAllText(Old(paths, "settings.json")));
                    Equal(false, File.Exists(paths.SettingsPath));
                }
                File.Delete(old);
            }
            using var lease = Open(paths);
            Equal("{}", File.ReadAllText(paths.SettingsPath));
        })),
        ("Storage: active legacy file blocks movement before any other file moves", () => WithPaths(paths =>
        {
            if (!OperatingSystem.IsWindows()) return;
            File.WriteAllText(Old(paths, "settings.json"), "{}");
            var old = Old(paths, "history.json");
            File.WriteAllText(old, "{\"Version\":1,\"Entries\":[]}");
            using (var held = new FileStream(old, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Throws<IOException>(() => Open(paths).Dispose());
                Equal(true, File.Exists(Old(paths, "settings.json")));
                Equal(false, File.Exists(paths.SettingsPath));
            }
            using var lease = Open(paths);
            Equal(true, File.Exists(paths.HistoryPath));
        })),
        ("Storage: new sessions share guard but block migration while active", () => WithPaths(paths =>
        {
            if (!OperatingSystem.IsWindows()) return;
            using (Open(paths))
            {
                using (Open(paths)) { }
                File.WriteAllText(Old(paths, "settings.json"), "{}");
                Throws<IOException>(() => Open(paths).Dispose());
                Equal(true, File.Exists(Old(paths, "settings.json")));
            }
            using var lease = Open(paths);
            Equal(true, File.Exists(paths.SettingsPath));
        })),
        ("Storage: nonempty legacy coordination file is preserved", () => WithPaths(paths =>
        {
            File.WriteAllText(Old(paths, "queue.json.lock"), "unrecognized contents");
            var warnings = new List<string>();
            using var lease = StorageMigration.Open(paths, warnings.Add);
            Equal("unrecognized contents", File.ReadAllText(Old(paths, "queue.json.lock")));
            Equal(true, warnings.Any(w => w.Contains("Nonempty legacy lock")));
        })),
        ("Storage: cache conflict does not block durable state", () => WithPaths(paths =>
        {
            Directory.CreateDirectory(paths.CacheDirectory);
            File.WriteAllText(paths.UpdateCachePath, "new");
            File.WriteAllText(Old(paths, "update-check.json"), "old");
            File.WriteAllText(Old(paths, "settings.json"), "{}");
            var warnings = new List<string>();
            using var lease = StorageMigration.Open(paths, warnings.Add);
            Equal("new", File.ReadAllText(paths.UpdateCachePath));
            Equal("old", File.ReadAllText(Old(paths, "update-check.json")));
            Equal("{}", File.ReadAllText(paths.SettingsPath));
            Equal(true, warnings.Any(w => w.Contains("Both old and new")));
        })),
        ("Storage: inaccessible cache path is diagnosed without blocking durable state", () => WithPaths(paths =>
        {
            File.WriteAllText(paths.CacheDirectory, "not a directory");
            File.WriteAllText(Old(paths, "update-check.json"), "old");
            File.WriteAllText(Old(paths, "settings.json"), "{}");
            var warnings = new List<string>();
            using var lease = StorageMigration.Open(paths, warnings.Add);
            Equal("old", File.ReadAllText(Old(paths, "update-check.json")));
            Equal("not a directory", File.ReadAllText(paths.CacheDirectory));
            Equal("{}", File.ReadAllText(paths.SettingsPath));
            Equal(true, warnings.Count > 0);
            Throws<IOException>(() => StorageMigration.EnsureCache(paths));
        })),
        ("Storage: directory masquerading as a legacy file blocks migration", () => WithPaths(paths =>
        {
            Directory.CreateDirectory(Old(paths, "history.json"));
            File.WriteAllText(Old(paths, "settings.json"), "{}");
            Throws<IOException>(() => Open(paths).Dispose());
            Equal(true, Directory.Exists(Old(paths, "history.json")));
            Equal(true, File.Exists(Old(paths, "settings.json")));
        })),
        ("Storage: refuse a linked data directory without touching its contents", () => WithPaths(paths =>
        {
            if (!OperatingSystem.IsWindows()) return;
            var outside = Directory.CreateDirectory(Path.Combine(paths.Root, "outside")).FullName;
            File.WriteAllText(Path.Combine(outside, "settings.json"), "outside");
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe",
                $"/d /c mklink /J \"{paths.DataDirectory}\" \"{outside}\"")
                { UseShellExecute = false, CreateNoWindow = true }) ?? throw new Exception("Junction fixture failed."))
            {
                process.WaitForExit();
                Equal(0, process.ExitCode);
            }
            try
            {
                File.WriteAllText(Old(paths, "settings.json"), "{}");
                Throws<IOException>(() => Open(paths).Dispose());
                Equal("outside", File.ReadAllText(Path.Combine(outside, "settings.json")));
                Equal("{}", File.ReadAllText(Old(paths, "settings.json")));
            }
            finally { Directory.Delete(paths.DataDirectory, recursive: false); }
        }))
    ];

    private static DownloadRequest Request(StoragePaths paths) =>
        new("https://example.invalid/fixture", "Fixture", Path.Combine(paths.Root, "media"),
            false, true, false, true, "320 kbps", "Best");
    private static string Old(StoragePaths paths, string name) => Path.Combine(paths.Root, name);
    private static IDisposable Open(StoragePaths paths) => StorageMigration.Open(paths, _ => { });
    private static void WithPaths(Action<StoragePaths> run) =>
        WithRoot(root => run(new StoragePaths(root, Path.Combine(root, "installed"), true)));
    private static void WithRoot(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "MediaM8-storage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { run(root); }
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
}
