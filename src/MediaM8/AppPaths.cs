namespace MediaM8;

internal sealed class StoragePaths
{
    public StoragePaths(string applicationDirectory, string installedRoot, bool portable)
    {
        var root = portable ? applicationDirectory : installedRoot;
        if (!Path.IsPathFullyQualified(root))
            throw new IOException("The application storage root is unavailable or not absolute.");
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string DataDirectory => Path.Combine(Root, "data");
    public string CacheDirectory => Path.Combine(Root, "cache");
    public string ArchivesDirectory => Path.Combine(DataDirectory, "archives");
    public string ToolsDirectory => Path.Combine(Root, "tools");
    public string LogsDirectory => Path.Combine(Root, "logs");
    public string PresetsPath => Path.Combine(DataDirectory, "presets.json");
    public string HistoryPath => Path.Combine(DataDirectory, "history.json");
    public string QueuePath => Path.Combine(DataDirectory, "queue.json");
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string UpdateCachePath => Path.Combine(CacheDirectory, "update-check.json");
}

internal static class AppPaths
{
    public static string ApplicationDirectory { get; } = AppContext.BaseDirectory;
    public static bool IsPortable { get; } =
        File.Exists(Path.Combine(ApplicationDirectory, "portable.flag"));
    public static StoragePaths Storage { get; } = new(ApplicationDirectory,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.Name),
        IsPortable);

    public static string DataDirectory => Storage.DataDirectory;
    public static string CacheDirectory => Storage.CacheDirectory;
    public static string ToolsDirectory => Storage.ToolsDirectory;
    public static string LogsDirectory => Storage.LogsDirectory;
    public static string PresetsPath => Storage.PresetsPath;
    public static string HistoryPath => Storage.HistoryPath;
    public static string QueuePath => Storage.QueuePath;
    public static string SettingsPath => Storage.SettingsPath;
    public static string UpdateCachePath => Storage.UpdateCachePath;
}
