namespace MediaM8;

internal static class DownloadRecoveryPolicy
{
    // yt-dlp already retries HTTP downloads and fragments. Keep its documented
    // normal retry budget finite, but give temporary network failures time to
    // recover. Do not start another yt-dlp process after a terminal failure.
    internal static void AddArguments(List<string> arguments)
    {
        arguments.AddRange(new[]
        {
            "--retries", "10",
            "--fragment-retries", "10",
            "--retry-sleep", "http:linear=1:5:1",
            "--retry-sleep", "fragment:linear=1:5:1"
        });
    }
}
