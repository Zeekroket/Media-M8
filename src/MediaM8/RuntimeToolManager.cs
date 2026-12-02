using System.Net.Http.Headers;

namespace MediaM8;

internal sealed record RuntimeToolPaths(
    string? YtDlp,
    string? FFmpeg,
    string? FFprobe,
    string? Deno);

internal static class RuntimeToolManager
{
    private static readonly HttpClient HttpClient = CreateHttpClient();

    public static RuntimeToolPaths GetToolPaths(string toolsDirectory)
    {
        return new RuntimeToolPaths(
            FindLocalTool(toolsDirectory, "yt-dlp.exe"),
            FindLocalTool(toolsDirectory, "ffmpeg.exe"),
            FindLocalTool(toolsDirectory, "ffprobe.exe"),
            FindLocalTool(toolsDirectory, "deno.exe"));
    }

    public static IReadOnlyList<string> GetMissingTools(RuntimeToolPaths paths)
    {
        var missing = new List<string>();

        if (paths.YtDlp is null) missing.Add("yt-dlp");
        if (paths.FFmpeg is null) missing.Add("FFmpeg");
        if (paths.FFprobe is null) missing.Add("ffprobe");
        if (paths.Deno is null) missing.Add("Deno");

        return missing;
    }

    public static Task InstallMissingToolsAsync(
        string toolsDirectory,
        SessionLogger logger,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        return InstallToolsAsync(
            toolsDirectory,
            logger,
            progress,
            forceRefresh: false,
            cancellationToken: cancellationToken);
    }

    public static Task RefreshAllToolsAsync(
        string toolsDirectory,
        SessionLogger logger,
        IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        return InstallToolsAsync(
            toolsDirectory,
            logger,
            progress,
            forceRefresh: true,
            cancellationToken: cancellationToken);
    }

    private static async Task InstallToolsAsync(
        string toolsDirectory,
        SessionLogger logger,
        IProgress<string> progress,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(toolsDirectory);

        var tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "MediaM8-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(tempDirectory);
        Report(
            logger,
            progress,
            forceRefresh
                ? $"Tool refresh started. Target directory: {toolsDirectory}"
                : $"Installer started. Target directory: {toolsDirectory}");

        try
        {
            async Task AcquireGroupAsync(RuntimeToolKind kind)
            {
                var source = RuntimeToolSource.For(kind);
                if (!forceRefresh && source.Members.All(name => File.Exists(Path.Combine(toolsDirectory, name))))
                    return;

                Report(logger, progress, forceRefresh
                    ? $"Refreshing {source.DisplayName}."
                    : $"Starting {source.DisplayName} installation.");
                var acquired = await RuntimeToolAcquisition.AcquireAsync(HttpClient, kind, tempDirectory,
                    (name, downloaded, total, completed) =>
                    {
                        if (downloaded == 0)
                            Report(logger, progress, $"Downloading {name}...");
                        else
                            ReportDownloadProgress(name, downloaded, total, logger, progress, completed);
                    }, cancellationToken);
                RuntimeToolAcquisition.Activate(acquired, toolsDirectory, cancellationToken);
                Report(logger, progress, $"{source.DisplayName} installed and verified.");
            }

            await AcquireGroupAsync(RuntimeToolKind.YtDlp);
            await AcquireGroupAsync(RuntimeToolKind.FFmpeg);
            await AcquireGroupAsync(RuntimeToolKind.Deno);

            Report(
                logger,
                progress,
                forceRefresh
                    ? "Download tools refreshed and ready."
                    : "Required tools are ready.");
        }
        catch (Exception ex)
        {
            logger.Write($"Installer failed: {ex.Message}", "INSTALLER");
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDirectory))
                {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            }
            catch (Exception cleanupException)
            {
                logger.Write(
                    $"Temporary installer directory could not be removed: {cleanupException.Message}",
                    "INSTALLER");
            }
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("Media-M8", AppInfo.Version));

        return client;
    }

    private static string? FindLocalTool(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }

    private static void ReportDownloadProgress(
        string displayName,
        long downloadedBytes,
        long? totalBytes,
        SessionLogger logger,
        IProgress<string> progress,
        bool completed = false)
    {
        var downloadedMb = downloadedBytes / 1024d / 1024d;
        string message;

        if (completed)
        {
            message = $"{displayName} download completed: {downloadedMb:0.0} MB";
        }
        else if (totalBytes is > 0)
        {
            var totalMb = totalBytes.Value / 1024d / 1024d;
            var percent = downloadedBytes * 100d / totalBytes.Value;
            message =
                $"{displayName} progress: {downloadedMb:0.0} MB / {totalMb:0.0} MB ({percent:0.0}%)";
        }
        else
        {
            message = $"{displayName} progress: {downloadedMb:0.0} MB";
        }

        Report(logger, progress, message);
    }

    private static void Report(
        SessionLogger logger,
        IProgress<string> progress,
        string message)
    {
        logger.Write(message, "INSTALLER");
        progress.Report(message);
    }
}
