using System.Text.Json;

namespace MediaM8;

internal sealed record DownloadPreset(string Name, bool DownloadAsMp3, string Quality);
internal sealed record PresetSnapshot(int Version, DownloadPreset[] Presets);

internal sealed class DownloadPresetStore
{
    internal static readonly string[] AudioQualities = ["Best (VBR 0)", "320 kbps", "256 kbps", "192 kbps", "128 kbps"];
    internal static readonly string[] VideoQualities = ["Best", "1080p", "720p", "480p"];

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly string _path;

    public DownloadPresetStore(string path) => _path = Path.GetFullPath(path);

    public static bool IsSupportedQuality(bool mp3, string? quality) =>
        (mp3 ? AudioQualities : VideoQualities).Contains(quality, StringComparer.Ordinal);

    private static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 80 &&
        name == name.Trim() && !name.Any(char.IsControl);

    private static bool IsValid(DownloadPreset? preset) =>
        preset is not null && IsValidName(preset.Name) &&
        IsSupportedQuality(preset.DownloadAsMp3, preset.Quality);

    public string? Read(out DownloadPreset[] presets)
    {
        presets = [];
        try
        {
            using var lease = Acquire();
            presets = Load();
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    public string? Add(string name, bool downloadAsMp3, string quality)
    {
        var preset = new DownloadPreset(name.Trim(), downloadAsMp3, quality);
        if (!IsValid(preset))
            return "Enter a name of 1–80 characters and a supported download quality.";

        try
        {
            using var lease = Acquire();
            var presets = Load();
            if (presets.Any(item => string.Equals(item.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
                return "A custom preset with that name already exists.";

            Save([.. presets, preset]);
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    public string? Remove(DownloadPreset preset)
    {
        try
        {
            using var lease = Acquire();
            var presets = Load();
            if (!presets.Contains(preset))
                return "This preset no longer exists or has changed. Reopen the Presets menu.";

            Save(presets.Where(item => item != preset).ToArray());
            return null;
        }
        catch (Exception ex) { return DescribeError(ex); }
    }

    private FileStream Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private DownloadPreset[] Load()
    {
        try
        {
            using var stream = File.OpenRead(_path);
            return ReadSnapshot(stream).Presets;
        }
        catch (FileNotFoundException) { return []; }

    }

    internal static PresetSnapshot ReadSnapshot(Stream stream)
    {
        var snapshot = JsonSerializer.Deserialize<PresetSnapshot>(stream, Options);
        if (snapshot is null || snapshot.Version != 1 || snapshot.Presets is null ||
            snapshot.Presets.Any(item => !IsValid(item)) ||
            snapshot.Presets.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != snapshot.Presets.Length)
            throw new InvalidDataException("Invalid or unsupported custom preset data.");

        return snapshot;
    }

    private void Save(DownloadPreset[] presets)
    {
        var temp = Path.Combine(Path.GetDirectoryName(_path)!,
            "presets-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new PresetSnapshot(1, presets), Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }

    private string DescribeError(Exception ex) =>
        "Custom presets could not be accessed. Existing preset data has been left untouched. " +
        "If the file is unreadable, close Media M8 and move it to a backup location before reopening.\n\n" +
        _path + "\n\n" + ex.Message;
}
