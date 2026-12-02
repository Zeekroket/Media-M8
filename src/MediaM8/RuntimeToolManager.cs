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
        var ytDlp = RuntimeToolRecovery.IsPending(toolsDirectory, RuntimeToolKind.YtDlp)
            ? null : FindLocalTool(toolsDirectory, "yt-dlp.exe");
        var ffmpeg = RuntimeToolRecovery.IsPending(toolsDirectory, RuntimeToolKind.FFmpeg)
            ? null : FindLocalTool(toolsDirectory, "ffmpeg.exe");
        var ffprobe = RuntimeToolRecovery.IsPending(toolsDirectory, RuntimeToolKind.FFmpeg)
            ? null : FindLocalTool(toolsDirectory, "ffprobe.exe");
        var deno = RuntimeToolRecovery.IsPending(toolsDirectory, RuntimeToolKind.Deno)
            ? null : FindLocalTool(toolsDirectory, "deno.exe");
        if (ffmpeg is null || ffprobe is null) ffmpeg = ffprobe = null;
        return new RuntimeToolPaths(ytDlp, ffmpeg, ffprobe, deno);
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
        using var toolUse = RuntimeToolUse.Open(toolsDirectory, exclusive: true);
        cancellationToken.ThrowIfCancellationRequested();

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
            foreach (var kind in Enum.GetValues<RuntimeToolKind>())
                await Task.Run(() => RuntimeToolRecovery.Recover(toolsDirectory, kind,
                    message => Report(logger, progress, message)));

            async Task AcquireGroupAsync(RuntimeToolKind kind)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = RuntimeToolSource.For(kind);
                if (!forceRefresh && source.Members.All(name => FindLocalTool(toolsDirectory, name) is not null))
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
                await Task.Run(() => RuntimeToolAcquisition.Activate(acquired, toolsDirectory, cancellationToken,
                    message => Report(logger, progress, message)));
                Report(logger, progress, $"{source.DisplayName} installed and verified.");
            }

            await AcquireGroupAsync(RuntimeToolKind.YtDlp);
            await AcquireGroupAsync(RuntimeToolKind.FFmpeg);
            await AcquireGroupAsync(RuntimeToolKind.Deno);

            if (GetMissingTools(GetToolPaths(toolsDirectory)).Count != 0)
                throw new InvalidOperationException("Required tools are unavailable; retry setup/update.");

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
        try { return RuntimeToolRecovery.RegularFileExists(path) ? Path.GetFullPath(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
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
