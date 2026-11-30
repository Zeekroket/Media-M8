namespace MediaM8;

internal static class DownloadNetworkRecovery
{
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    public static void AddNativeOptions(List<string> arguments)
    {
        // Keep yt-dlp's usual retry budgets, but make them explicitly bounded.
        // Leave continuation and partial-file handling to yt-dlp.
        arguments.AddRange([
            "--retries", "10",
            "--fragment-retries", "10",
            "--extractor-retries", "3",
            "--abort-on-unavailable-fragments"
        ]);
    }

    public static async Task<DownloadProcessResult> RunAsync(
        Func<Task<DownloadProcessResult>> attempt,
        Func<TimeSpan, CancellationToken, Task> wait,
        Action<DownloadProcessResult> onRetry,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = await attempt();
        cancellationToken.ThrowIfCancellationRequested();

        if (result.ExitCode == 0 || !result.RetryableNetworkFailure)
            return result;

        // Only one additional process invocation for this media item.
        onRetry(result);
        await wait(RetryDelay, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var final = await attempt();
        cancellationToken.ThrowIfCancellationRequested();

        // The retry notification logs the initial failure. Return only the
        // final result so the friendly error classifier uses the actual final cause.
        return final;
    }
}

// Observe the complete attempt, not just the rolling technical-details buffer.
// Unknown or mixed fatal errors fail closed. Never restart after post-processing.
internal sealed class NetworkRecoveryEvidence
{
    private bool _transientError;
    private bool _otherError;
    private bool _postProcessing;
    private bool _pendingErrorPrefix;

    public bool CanRetry => _transientError && !_otherError && !_postProcessing && !_pendingErrorPrefix;

    public void Observe(string raw, bool standardError = true)
    {
        var line = raw.Trim();
        if (line.StartsWith(DownloadProgressParser.Marker + "postprocess|", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[Merger]", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[VideoRemuxer]", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[VideoConvertor]", StringComparison.OrdinalIgnoreCase))
        {
            _postProcessing = true;
            return;
        }

        // yt-dlp can emit "ERROR: \r[download] Got error: ..." which
        // .NET's line reader splits into two separate stderr callbacks.
        // Do not allow stdout progress/title lines to complete that prefix.
        if (!standardError || line.Length == 0)
            return;

        if (_pendingErrorPrefix)
        {
            _pendingErrorPrefix = false;
            if (line.StartsWith("[download] Got error:", StringComparison.OrdinalIgnoreCase))
            {
                RecordError(line);
                return;
            }
            _otherError = true;
        }

        if (line.Equals("ERROR:", StringComparison.OrdinalIgnoreCase))
        {
            _pendingErrorPrefix = true;
            return;
        }

        if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("PermissionError:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("OSError:", StringComparison.OrdinalIgnoreCase) ||
            (line.StartsWith("[download] Got error:", StringComparison.OrdinalIgnoreCase) &&
             line.Contains("Giving up after ", StringComparison.OrdinalIgnoreCase)))
            RecordError(line);
    }

    private void RecordError(string line)
    {
        if (IsTransientNetworkError(line))
            _transientError = true;
        else
            _otherError = true;
    }

    private static bool IsTransientNetworkError(string line)
    {
        // Require an explicit download/network failure context, not a title,
        // incidental warning, generic timeout, or arbitrary HTTP status.
        if (ContainsAny(line, "postprocessing", "ffmpeg", "ffprobe",
            "permission denied", "access is denied", "access denied",
            "unable to open for writing", "unable to write", "no space left",
            "disk full", "read-only file system", "network path was not found",
            "sign in", "login required", "cookies", "private video",
            "unsupported url", "not available", "certificate verify failed",
            "http error 401", "http error 403", "http error 404",
            "http error 410", "http error 429"))
            return false;

        var networkContext = ContainsAny(line,
            "unable to download video data", "unable to download webpage",
            "unable to download api page", "unable to download json",
            "unable to download fragment", "got error:", "network error",
            "http error", "connection error");

        return networkContext && ContainsAny(line,
            "connection reset", "connection aborted", "connection timed out",
            "read timed out", "operation timed out", "the read operation timed out",
            "network is unreachable", "network is down",
            "temporary failure in name resolution",
            "remote end closed connection without response",
            "http error 500", "http error 502", "http error 503", "http error 504");
    }

    private static bool ContainsAny(string line, params string[] values) =>
        values.Any(value => line.Contains(value, StringComparison.OrdinalIgnoreCase));
}
