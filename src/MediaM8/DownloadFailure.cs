using System.Text.RegularExpressions;

namespace MediaM8;

internal sealed record DownloadProcessResult(
    int ExitCode,
    string TechnicalDetails,
    bool ArchiveOnly,
    int ArchiveSkipCount,
    bool RetryableNetworkFailure = false,
    DownloadFailureKind? Diagnosis = null);

internal sealed class DownloadFailureException : Exception
{
    public DownloadFailureException(
        string message,
        string technicalDetails,
        Exception? innerException = null,
        DownloadFailureKind? diagnosis = null)
        : base(message, innerException)
    {
        TechnicalDetails = technicalDetails;
        Diagnosis = diagnosis;
    }

    public string TechnicalDetails { get; }
    public DownloadFailureKind? Diagnosis { get; }
}

internal enum DownloadFailureKind
{
    Unknown, Private, SignIn, Unavailable, Unsupported, Connection,
    DiskFull, DestinationDenied, DestinationUnavailable, WebsiteDenied,
    RateLimited, ServerError, Certificate, FormatUnavailable, MissingTool,
    PostProcessing, VkExtractor
}

// Keep classified evidence, not an additional copy of raw URLs or logs.
// Use one instance per process attempt. Call Observe under the output lock.
internal sealed class DownloadFailureEvidence
{
    private readonly HashSet<DownloadFailureKind> _kinds = [];
    private bool _vkContext;
    private bool _vkError;
    private bool _pendingPrefix;
    private bool _ambiguousPrefix;

    public DownloadFailureKind Diagnosis
    {
        get
        {
            if (_pendingPrefix || _ambiguousPrefix)
                return DownloadFailureKind.Unknown;

            var count = _kinds.Count;
            var knownVk = _vkContext && _vkError;
            if (count + (knownVk ? 1 : 0) != 1)
                return DownloadFailureKind.Unknown;
            return knownVk ? DownloadFailureKind.VkExtractor : _kinds.Single();
        }
    }

    public static DownloadFailureKind Analyze(string details)
    {
        var evidence = new DownloadFailureEvidence();
        foreach (var line in details.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            evidence.Observe(line, standardError: true);
        return evidence.Diagnosis;
    }

    public void Observe(string raw, bool standardError)
    {
        var line = raw.Trim();
        if (line.StartsWith("[vk]", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("[vk:video]", StringComparison.OrdinalIgnoreCase) ||
            (standardError && line.StartsWith("File ", StringComparison.Ordinal) &&
             line.Replace('\\', '/').Contains("/extractor/vk.py", StringComparison.OrdinalIgnoreCase)))
            _vkContext = true;

        if (!standardError || line.Length == 0)
            return;

        if (_pendingPrefix)
        {
            _pendingPrefix = false;
            if (line.StartsWith("[download] Got error:", StringComparison.OrdinalIgnoreCase))
            {
                Record(line);
                return;
            }
            _ambiguousPrefix = true;
        }

        if (line.Equals("ERROR:", StringComparison.OrdinalIgnoreCase))
        {
            _pendingPrefix = true;
            return;
        }

        if (line.Equals("ERROR: 'NoneType' object has no attribute 'split'", StringComparison.Ordinal) ||
            line.Equals("AttributeError: 'NoneType' object has no attribute 'split'", StringComparison.Ordinal))
            _vkError = true;

        if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("PermissionError:", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith("OSError:", StringComparison.OrdinalIgnoreCase) ||
            (line.StartsWith("[download] Got error:", StringComparison.OrdinalIgnoreCase) &&
             line.Contains("Giving up after ", StringComparison.OrdinalIgnoreCase)))
            Record(line);
    }

    private void Record(string line)
    {
        // URLs may contain diagnostic-looking words in their paths or query strings.
        var message = Regex.Replace(line, @"https?://[^\s<>""']+", "[url]",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var kind = Classify(message);
        if (kind != DownloadFailureKind.Unknown)
            _kinds.Add(kind);
    }

    private static DownloadFailureKind Classify(string line)
    {
        // Explicit filesystem evidence takes precedence over generic network words.
        var fileContext = ContainsAny(line, "unable to open for writing", "unable to create directory",
            "postprocessing:", "error opening output", "permissionerror:", "unable to write");
        if (ContainsAny(line, "no space left on device", "disk full", "not enough space on the disk",
            "insufficient disk space", "[errno 28]", "[winerror 112]", "[winerror 39]"))
            return DownloadFailureKind.DiskFull;

        if (ContainsAny(line, "[errno 13]", "[winerror 5]", "[winerror 19]", "read-only file system") ||
            (fileContext && ContainsAny(line, "permission denied", "access is denied", "access denied")))
            return DownloadFailureKind.DestinationDenied;

        if (fileContext && ContainsAny(line, "no such file or directory", "[winerror 3]",
            "[winerror 15]", "[winerror 21]", "the device is not ready", "network path was not found"))
            return DownloadFailureKind.DestinationUnavailable;

        if (ContainsAny(line, "private video", "video is private", "private playlist"))
            return DownloadFailureKind.Private;

        if (ContainsAny(line, "sign in", "login required", "log in", "age-restricted",
            "age restricted", "confirm your age", "cookies are required"))
            return DownloadFailureKind.SignIn;

        if (ContainsAny(line, "video unavailable", "media unavailable", "has been removed",
            "has been deleted", "not available in your country", "not available in your region"))
            return DownloadFailureKind.Unavailable;

        if (ContainsAny(line, "unsupported url", "no suitable extractor", "url is not supported"))
            return DownloadFailureKind.Unsupported;

        if (ContainsAny(line, "requested format is not available", "requested format not available"))
            return DownloadFailureKind.FormatUnavailable;

        if (ContainsAny(line, "ffmpeg not found", "ffprobe not found", "ffprobe and ffmpeg not found",
            "ffmpeg and ffprobe not found", "ffmpeg is not installed", "ffprobe is not installed",
            "ffmpeg not installed", "ffprobe not installed"))
            return DownloadFailureKind.MissingTool;

        if (ContainsAny(line, "certificate verify failed", "certificate_verify_failed",
            "certificate verification failed", "self-signed certificate", "self signed certificate"))
            return DownloadFailureKind.Certificate;

        // Only classify explicit HTTP response codes, not a bare number or a path.
        var http = Regex.Match(line, @"\bHTTP\s+(?:Error\s+)?(?<code>[1-5]\d{2})\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (http.Success)
        {
            switch (http.Groups["code"].Value)
            {
                case "401": return DownloadFailureKind.SignIn;
                case "403": return DownloadFailureKind.WebsiteDenied;
                case "404":
                case "410": return DownloadFailureKind.Unavailable;
                case "429": return DownloadFailureKind.RateLimited;
                case "500":
                case "502":
                case "503":
                case "504": return DownloadFailureKind.ServerError;
            }
        }

        // A post-processing failure is not automatically a connection problem.
        if (ContainsAny(line, "postprocessing:", "post-processing failed", "conversion failed",
            "ffmpeg exited with code", "ffmpeg exited with non-zero"))
            return DownloadFailureKind.PostProcessing;

        if (ContainsAny(line, "connection reset", "connection refused", "connection aborted",
            "connection timed out", "read timed out", "read operation timed out",
            "temporary failure in name resolution", "name or service not known",
            "no such host", "network is unreachable", "network is down",
            "remote end closed connection without response", "getaddrinfo failed") ||
            (ContainsAny(line, "unable to download webpage", "unable to download video data",
                "unable to download api page", "unable to download json", "unable to download fragment",
                "network error", "connection error", "[download] Got error:") &&
             ContainsAny(line, "timed out", "timeout")))
            return DownloadFailureKind.Connection;

        return DownloadFailureKind.Unknown;
    }

    private static bool ContainsAny(string text, params string[] values) =>
        values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
}

internal sealed record FriendlyDownloadFailure(
    string Title,
    string Message,
    string NextAction,
    string Status)
{
    public static FriendlyDownloadFailure From(Exception exception)
    {
        if (exception is OutputProcessingException output)
            return output.Problem switch
            {
                OutputProblem.Conflict => new("Output file already exists",
                    "Media M8 did not overwrite the existing file. The newly processed media is retained separately.",
                    "Inspect Details for the recovery workspace. Choose another destination or resolve the name conflict before retrying.",
                    "Output file already exists."),
                OutputProblem.ArchiveCommitFailed => new("Media delivered; archive not saved",
                    "The final media was delivered, but the archive update failed. The delivered file and recovery evidence were retained.",
                    "Inspect the delivered file and Details. Do not retry blindly.",
                    "Media delivered; archive not saved."),
                OutputProblem.ArchiveUnavailable => new("Download archive unavailable",
                    "Media M8 could not safely read or update the archive.",
                    "Close other downloading copies and inspect Details before retrying.",
                    "Download archive unavailable."),
                _ => new("Final media could not be verified",
                    "Media M8 could not establish a valid final output. No unverified media was delivered.",
                    "Inspect Details and any retained recovery workspace before retrying.",
                    "Final media could not be verified.")
            };

        if (exception is DestinationFolderException destination)
            return ForDestination(destination.Problem);

        if (exception is not DownloadFailureException failure)
            return ForKind(DownloadFailureKind.Unknown);

        return ForKind(failure.Diagnosis ?? DownloadFailureEvidence.Analyze(failure.TechnicalDetails));
    }

    private static FriendlyDownloadFailure ForKind(DownloadFailureKind kind) => kind switch
    {
        DownloadFailureKind.Private => new(
            "This media is private",
            "Media M8 cannot download this because it is not publicly accessible.",
            "Use a link that you can open without signing in, then try again.",
            "This media is private."),
        DownloadFailureKind.SignIn => new(
            "Sign-in is required",
            "The website requires authentication or access confirmation. Media M8 does not sign in for you.",
            "Check your access in the browser. Use media available without authentication.",
            "Sign-in is required."),
        DownloadFailureKind.Unavailable => new(
            "This media is not available",
            "The website reports that the requested media or resource is unavailable.",
            "Check that the link still works in your browser, then try again.",
            "This media is not available."),
        DownloadFailureKind.Unsupported => new(
            "This link is not supported",
            "Media M8 does not know how to download from this link.",
            "Check that you copied the direct page link for the video, audio or playlist.",
            "This link is not supported."),
        DownloadFailureKind.Connection => new(
            "Connection problem",
            "Media M8 could not establish or keep a connection to the website.",
            "Check your internet connection. When it works, retry the download.",
            "Connection problem."),
        DownloadFailureKind.WebsiteDenied => new(
            "Website refused access",
            "The website or media server refused the request (HTTP 403). This is not a local folder permission error.",
            "Check whether the link is accessible and downloading is permitted. Try again only if access is available.",
            "Website refused access."),
        DownloadFailureKind.RateLimited => new(
            "Too many requests",
            "The website returned HTTP 429 and is limiting requests.",
            "Wait before retrying. Do not repeatedly submit the same download.",
            "Too many requests."),
        DownloadFailureKind.ServerError => new(
            "Website service problem",
            "The website or media server returned a server error.",
            "Wait and check whether the website is working before using Retry.",
            "Website service problem."),
        DownloadFailureKind.Certificate => new(
            "Secure connection problem",
            "The download tool could not verify the website's certificate.",
            "Check your system date, time and connection. Do not disable certificate verification.",
            "Secure connection problem."),
        DownloadFailureKind.FormatUnavailable => new(
            "Selected format unavailable",
            "The download tool reports that the requested media format is not available.",
            "Check the link and try a different available format or quality.",
            "Selected format unavailable."),
        DownloadFailureKind.MissingTool => new(
            "Required media tool unavailable",
            "The download tool reports that a required media processing tool is missing.",
            "Use Tools → Check download tools. Update download tools if required.",
            "Required media tool unavailable."),
        DownloadFailureKind.PostProcessing => new(
            "Media processing failed",
            "The download tool reported an error while converting or combining media.",
            "Check Details and Tools → Check download tools before retrying. Some partial files may remain.",
            "Media processing failed."),
        DownloadFailureKind.VkExtractor => new(
            "Download tool problem",
            "The download tool could not process this VK link. The website or download tool may have changed.",
            "Try Tools → Update download tools, then try again later.",
            "Download tool problem."),
        DownloadFailureKind.DiskFull => ForDestination(DestinationProblem.DiskFull),
        DownloadFailureKind.DestinationDenied => ForDestination(DestinationProblem.AccessDenied),
        DownloadFailureKind.DestinationUnavailable => ForDestination(DestinationProblem.Unavailable),
        _ => new(
            "Download could not be completed",
            "Media M8 could not determine the exact reason this download failed.",
            "Check Details for the technical error. Check the link and connection before retrying.",
            "Download could not be completed.")
    };

    private static FriendlyDownloadFailure ForDestination(DestinationProblem problem) =>
        problem switch
        {
            DestinationProblem.DiskFull => new(
                "Not enough free space",
                "There is not enough free space to finish this download.",
                "Free some space or choose another Save to folder, then try again.",
                "Not enough free space."),
            DestinationProblem.AccessDenied => new(
                "Cannot write to download folder",
                "Media M8 or its download tool does not have permission to write the required files.",
                "Check folder permissions or choose another Save to folder, then try again.",
                "Cannot write to download folder."),
            _ => new(
                "Download folder unavailable",
                "Media M8 cannot access the selected download folder.",
                "Reconnect the drive, check the folder or choose another Save to folder.",
                "Download folder unavailable.")
        };
}
