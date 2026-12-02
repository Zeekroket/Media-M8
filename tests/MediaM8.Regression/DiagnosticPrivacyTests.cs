using MediaM8;

internal static class DiagnosticPrivacyTests
{
    // Reserved host and invented values only; no request is sent.
    private const string Source = "https://fixture-user:fixture-password@example.invalid/private-fixture?token=fixture-token#fixture-fragment";
    private const string Destination = @"C:\fixture-person\Private folder";
    private const string Title = "Fixture private title";

    internal static (string Name, Action Run)[] Cases =>
    [
        ("Privacy: omit complete HTTP(S) tokens without exposing credentials or URL components", () =>
        {
            Equal("[web address omitted]", DiagnosticPrivacy.OmitWebAddresses(Source));
            Equal("prefix [web address omitted] suffix",
                DiagnosticPrivacy.OmitWebAddresses("prefix HTTP://example.invalid/a%20b?x=fixture suffix"));
            Equal("[web address omitted]", DiagnosticPrivacy.OmitWebAddresses("https://malformed/fixture'query"));
        }),
        ("Privacy: multiple and multiline diagnostics retain non-URL context", () =>
        {
            var raw = "[youtube] Extracting URL: " + Source + "\r\nERROR: HTTP Error 403: Forbidden\n" +
                "Next address https://example.invalid/fixture; destination " + Destination;
            var expected = "[youtube] Extracting URL: [web address omitted]\r\nERROR: HTTP Error 403: Forbidden\n" +
                "Next address [web address omitted] destination " + Destination;
            var result = DiagnosticPrivacy.OmitWebAddresses(raw);
            Equal(expected, result);
            Equal(result, DiagnosticPrivacy.OmitWebAddresses(result));
            Equal("", DiagnosticPrivacy.OmitWebAddresses(""));
            Equal("ERROR: disk full", DiagnosticPrivacy.OmitWebAddresses("ERROR: disk full"));
        }),
        ("Privacy: error details omit web addresses and warn about remaining local information", () =>
        {
            var result = DiagnosticPrivacy.ErrorDetails(" ERROR: HTTP Error 403 " + Source + " ", Destination + @"\session.log");
            Equal(true, result.StartsWith(DiagnosticPrivacy.SharingNotice, StringComparison.Ordinal));
            Equal(true, result.Contains("HTTP Error 403 [web address omitted]", StringComparison.Ordinal));
            Equal(false, result.Contains("fixture-token", StringComparison.Ordinal));
            Equal(true, result.Contains(Destination, StringComparison.Ordinal));
        }),
        ("Privacy: actual session log omits URL tokens and leaves existing files unchanged", () =>
            WithDirectory(directory =>
            {
                var old = Path.Combine(directory, "MediaM8-20000101-000000.log");
                File.WriteAllText(old, Source);
                string log;
                using (var logger = new SessionLogger(directory))
                {
                    log = logger.LogFilePath;
                    logger.Write("ERROR: HTTP Error 403 " + Source, "ERROR");
                    logger.Write("Output folder: " + Destination, "UI");
                    logger.Write("[extractor] " + Title + "\n" + Source, "PLAN");
                }
                var actual = File.ReadAllText(log);
                Equal(true, actual.Contains(DiagnosticPrivacy.SharingNotice, StringComparison.Ordinal));
                Equal(true, actual.Contains("ERROR: HTTP Error 403 [web address omitted]", StringComparison.Ordinal));
                Equal(true, actual.Contains(Destination, StringComparison.Ordinal));
                Equal(true, actual.Contains(Title, StringComparison.Ordinal));
                Equal(false, actual.Contains("fixture-token", StringComparison.Ordinal));
                Equal(false, actual.Contains("fixture-password", StringComparison.Ordinal));
                Equal(false, actual.Contains("private-fixture", StringComparison.Ordinal));
                Equal(Source, File.ReadAllText(old));
            })),
        ("Privacy: original queue request survives local persistence unchanged", () =>
            WithDirectory(directory =>
            {
                var path = Path.Combine(directory, "queue.json");
                var request = Request();
                using (var store = new QueueStore(path))
                {
                    var model = new DownloadQueueModel();
                    Equal<string?>(null, store.LoadInto(model));
                    model.Enqueue(request);
                    Equal<string?>(null, store.Save(model));
                }
                using var reopened = new QueueStore(path);
                var restored = new DownloadQueueModel();
                Equal<string?>(null, reopened.LoadInto(restored));
                Equal(request, restored.Items.Single().Request);
            })),
        ("Privacy: intentional history and explicit CSV retain original fields and history bytes", () =>
            WithDirectory(directory =>
            {
                var historyPath = Path.Combine(directory, "history.json");
                var store = new DownloadHistoryStore(historyPath);
                var entry = new DownloadHistoryEntry(DateTimeOffset.UnixEpoch, Request(),
                    DownloadQueueState.Completed, null);
                Equal<string?>(null, store.Record(entry));
                var before = File.ReadAllText(historyPath);
                Equal<string?>(null, store.Read(out var entries));
                Equal(entry, entries.Single());
                var exportPath = Path.Combine(directory, "explicit.csv");
                Equal(false, File.Exists(exportPath));
                DownloadHistoryCsv.Save(exportPath, entries, overwrite: false);
                var csv = File.ReadAllText(exportPath);
                Equal(true, csv.Contains(Source, StringComparison.Ordinal));
                Equal(true, csv.Contains(Destination, StringComparison.Ordinal));
                Equal(true, csv.Contains(Title, StringComparison.Ordinal));
                Equal(false, csv.Contains("[web address omitted]", StringComparison.Ordinal));
                Equal(before, File.ReadAllText(historyPath));
            }))
    ];

    private static DownloadRequest Request() =>
        new(Source, Title, Destination, false, false, false, true, "192 kbps", "Best");

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }

    private static void WithDirectory(Action<string> action)
    {
        var path = Path.Combine(Path.GetTempPath(), "MediaM8-privacy-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try { action(path); }
        finally { Directory.Delete(path, recursive: true); }
    }
}
