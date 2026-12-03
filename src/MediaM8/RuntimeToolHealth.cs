using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MediaM8;

internal enum RuntimeToolState
{
    Ready,
    Missing,
    UpdateAvailable,
    AttentionRequired,
    Legacy,
    RecoveryRequired,
    VersionUnknown
}

internal sealed record RuntimeToolHealthItem(
    string Name,
    RuntimeToolState State,
    string? InstalledVersion,
    string? LatestVersion,
    string Detail,
    ToolReceiptEvidence? Receipt = null);

internal sealed record RuntimeToolHealthReport(
    IReadOnlyList<RuntimeToolHealthItem> Items)
{
    public RuntimeToolState OverallState =>
        new[] { RuntimeToolState.RecoveryRequired, RuntimeToolState.AttentionRequired,
            RuntimeToolState.Missing, RuntimeToolState.UpdateAvailable, RuntimeToolState.Legacy,
            RuntimeToolState.VersionUnknown, RuntimeToolState.Ready }
            .First(state => state == RuntimeToolState.Ready || Items.Any(item => item.State == state));
}

internal static class RuntimeToolHealthChecker
{
    private const string YtDlpLatestReleaseApiUrl =
        "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
    private const string DenoLatestReleaseApiUrl =
        "https://api.github.com/repos/denoland/deno/releases/latest";

    private static readonly HttpClient HttpClient = CreateHttpClient();

    public static Task<RuntimeToolHealthReport> CheckAsync(
        string toolsDirectory, CancellationToken cancellationToken) =>
        CheckAsync(toolsDirectory, cancellationToken, RunToolAsync, GetLatestReleaseTagAsync);

    internal static async Task<RuntimeToolHealthReport> CheckAsync(
        string toolsDirectory,
        CancellationToken cancellationToken,
        Func<string, string, CancellationToken, Task<(bool Success, string Output)>> run,
        Func<string, CancellationToken, Task<string>> latest)
    {
        using var toolUse = RuntimeToolUse.Open(toolsDirectory, exclusive: false);
        var groups = Enum.GetValues<RuntimeToolKind>();
        if (groups.Any(kind => RuntimeToolRecovery.IsPending(toolsDirectory, kind)))
            return new RuntimeToolHealthReport(groups.Select(kind => new RuntimeToolHealthItem(
                RuntimeToolSource.For(kind).DisplayName,
                RuntimeToolState.RecoveryRequired, null, null,
                RuntimeToolRecovery.IsPending(toolsDirectory, kind)
                    ? "Recovery is pending or inaccessible for this group. Retry the manual tool update."
                    : "Not checked while another group needs recovery.")).ToArray());

        var evidence = await Task.Run(() => groups.ToDictionary(kind => kind,
            kind => RuntimeToolReceipt.Inspect(toolsDirectory, kind, cancellationToken)), cancellationToken);
        var paths = RuntimeToolManager.GetToolPaths(toolsDirectory);

        async Task<RuntimeToolHealthItem> Inspect(RuntimeToolKind kind, string name, string? path,
            string arguments, string? api, Func<string, Version?>? parse)
        {
            var receipt = evidence[kind];
            if (receipt.BlocksCheck)
                return new(name, RuntimeToolState.AttentionRequired, null, null,
                    "Executable startup and version not checked. Review the local receipt and use manual Update download tools if repair is needed.", receipt);
            var item = api is null
                ? await CheckRunnableToolAsync(name, path, arguments, run, cancellationToken)
                : await CheckVersionedToolAsync(name, path, arguments, api, parse!, run, latest, cancellationToken);
            return item with
            {
                Receipt = receipt,
                State = receipt.State == ToolReceiptState.Legacy &&
                    item.State is RuntimeToolState.Ready or RuntimeToolState.VersionUnknown
                    ? RuntimeToolState.Legacy : item.State
            };
        }

        var ytDlpTask = Inspect(RuntimeToolKind.YtDlp, "yt-dlp", paths.YtDlp, "--version",
            YtDlpLatestReleaseApiUrl, ParseYtDlpVersion);
        var ffmpegTask = Inspect(RuntimeToolKind.FFmpeg, "FFmpeg", paths.FFmpeg, "-version", null, null);
        var ffprobeTask = Inspect(RuntimeToolKind.FFmpeg, "ffprobe", paths.FFprobe, "-version", null, null);
        var denoTask = Inspect(RuntimeToolKind.Deno, "Deno", paths.Deno, "--version",
            DenoLatestReleaseApiUrl, ParseDenoVersion);

        return new RuntimeToolHealthReport(await Task.WhenAll(ytDlpTask, ffmpegTask, ffprobeTask, denoTask));
    }

    private static async Task<RuntimeToolHealthItem> CheckVersionedToolAsync(
        string name,
        string? path,
        string arguments,
        string latestReleaseApiUrl,
        Func<string, Version?> parseInstalledVersion,
        Func<string, string, CancellationToken, Task<(bool Success, string Output)>> run,
        Func<string, CancellationToken, Task<string>> latest,
        CancellationToken cancellationToken)
    {
        if (path is null)
        {
            return Missing(name);
        }

        var output = await run(
            path,
            arguments,
            cancellationToken);

        if (!output.Success)
        {
            return new RuntimeToolHealthItem(
                name,
                RuntimeToolState.Missing,
                null,
                null,
                $"{name} is present but could not be started.");
        }

        var installedVersion = parseInstalledVersion(output.Output);
        if (installedVersion is null)
        {
            return new RuntimeToolHealthItem(
                name,
                RuntimeToolState.VersionUnknown,
                output.Output.Split('\n').FirstOrDefault()?.Trim(),
                null,
                $"{name} starts successfully. Version comparison unavailable: installed version could not be parsed reliably.");
        }

        try
        {
            var latestTag = await latest(
                latestReleaseApiUrl,
                cancellationToken);
            var latestVersion = ParseReleaseVersion(latestTag);

            if (latestVersion is not null &&
                latestVersion > installedVersion)
            {
                return new RuntimeToolHealthItem(
                    name,
                    RuntimeToolState.UpdateAvailable,
                    installedVersion.ToString(),
                    latestVersion.ToString(),
                    $"{name} is working, but a newer official release is available.");
            }

            return new RuntimeToolHealthItem(
                name,
                latestVersion is null ? RuntimeToolState.VersionUnknown : RuntimeToolState.Ready,
                installedVersion.ToString(),
                latestVersion?.ToString(),
                latestVersion is null ? $"{name} starts successfully. Version comparison unavailable: release tag could not be parsed."
                    : $"{name} starts successfully. No newer release detected by this comparison.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return new RuntimeToolHealthItem(
                name,
                RuntimeToolState.VersionUnknown,
                installedVersion.ToString(),
                null,
                $"{name} starts successfully. Version comparison unavailable: latest release could not be checked.");
        }
    }

    private static async Task<RuntimeToolHealthItem> CheckRunnableToolAsync(
        string name,
        string? path,
        string arguments,
        Func<string, string, CancellationToken, Task<(bool Success, string Output)>> run,
        CancellationToken cancellationToken)
    {
        if (path is null)
        {
            return Missing(name);
        }

        var output = await run(
            path,
            arguments,
            cancellationToken);

        if (!output.Success)
        {
            return new RuntimeToolHealthItem(
                name,
                RuntimeToolState.Missing,
                null,
                null,
                $"{name} is present but could not be started.");
        }

        var firstLine = output.Output
            .Split(
                new[] { "\r\n", "\n" },
                StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?
            .Trim();

        return new RuntimeToolHealthItem(
            name,
            RuntimeToolState.Ready,
            firstLine,
            null,
            $"{name} starts successfully. Automatic version comparison unavailable for this build source.");
    }

    private static RuntimeToolHealthItem Missing(string name)
    {
        return new RuntimeToolHealthItem(
            name,
            RuntimeToolState.Missing,
            null,
            null,
            $"{name} is missing.");
    }

    private static async Task<(bool Success, string Output)> RunToolAsync(
        string path,
        string arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = path,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var process = new Process
        {
            StartInfo = startInfo
        };

        try
        {
            if (!process.Start())
            {
                return (false, string.Empty);
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(
                cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(
                cancellationToken);

            await process.WaitForExitAsync(cancellationToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            var output = string.IsNullOrWhiteSpace(stdout)
                ? stderr
                : stdout + Environment.NewLine + stderr;

            return (process.ExitCode == 0, output.Trim());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch
        {
            return (false, string.Empty);
        }
    }

    private static async Task<string> GetLatestReleaseTagAsync(
        string url,
        CancellationToken cancellationToken)
    {
        using var response = await HttpClient.GetAsync(
            url,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(
            cancellationToken);
        using var document = await System.Text.Json.JsonDocument.ParseAsync(
            stream,
            cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty(
                "tag_name",
                out var tagProperty) ||
            tagProperty.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            throw new InvalidOperationException(
                "Release data did not contain a tag name.");
        }

        return tagProperty.GetString()!;
    }

    private static Version? ParseYtDlpVersion(string output)
    {
        var firstLine = output
            .Split(
                new[] { "\r\n", "\n" },
                StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();

        return firstLine is null
            ? null
            : ParseReleaseVersion(firstLine.Trim());
    }

    private static Version? ParseDenoVersion(string output)
    {
        var match = Regex.Match(
            output,
            @"\bdeno\s+(?<version>\d+(?:\.\d+){1,3})\b",
            RegexOptions.IgnoreCase);

        return match.Success &&
               Version.TryParse(
                   match.Groups["version"].Value,
                   out var version)
            ? version
            : null;
    }

    private static Version? ParseReleaseVersion(string value)
    {
        var normalized = value.Trim();

        if (normalized.StartsWith(
                "v",
                StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[1..];
        }

        var prerelease = normalized.IndexOf('-');
        if (prerelease >= 0)
        {
            normalized = normalized[..prerelease];
        }

        return Version.TryParse(normalized, out var version)
            ? version
            : null;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            $"MediaM8/{AppInfo.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd(
            "application/vnd.github+json");

        return client;
    }
}
