namespace MediaM8;

internal sealed record BulkLinkInput(IReadOnlyList<string> Links, IReadOnlyList<int> InvalidLines)
{
    public bool CanAdd => Links.Count > 0 && InvalidLines.Count == 0;
}

internal sealed record BulkEnqueueResult(IReadOnlyList<DownloadQueueItem> Accepted, int Declined);

internal static class BulkLinkQueue
{
    public static BulkLinkInput Parse(string text)
    {
        var links = new List<string>();
        var invalid = new List<int>();
        using var reader = new StringReader(text);
        var lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            var value = line.Trim();
            if (value.Length == 0)
                continue;

            if (IsSingleLink(value))
                links.Add(value);
            else
                invalid.Add(lineNumber);
        }

        return new BulkLinkInput(links.AsReadOnly(), invalid.AsReadOnly());
    }

    private static bool IsSingleLink(string value)
    {
        if (!ClipboardLinkDetection.IsPlausibleWebLink(value))
            return false;

        // A missing newline between pasted URLs can still produce a
        // syntactically valid URI. Reject a second literal web scheme in
        // the authority/path, but preserve legitimate nested URL query
        // parameters and fragments. Never guess where to split a link.
        var start = value.IndexOf("://", StringComparison.Ordinal) + 3;
        var end = value.IndexOfAny(['?', '#'], start);
        var path = end < 0 ? value[start..] : value[start..end];
        return !path.Contains("https://", StringComparison.OrdinalIgnoreCase) &&
               !path.Contains("http://", StringComparison.OrdinalIgnoreCase);
    }

    public static BulkEnqueueResult Add(DownloadQueueModel queue, BulkLinkInput input,
        DownloadRequest settings, Func<DownloadQueueItem, int, bool> confirmDuplicate)
    {
        // Validate the entire input before any mutation or duplicate prompt.
        if (!input.CanAdd || input.Links.Any(link => !IsSingleLink(link)))
            throw new ArgumentException("Correct the invalid links before adding the batch.", nameof(input));

        var accepted = new List<DownloadQueueItem>();
        var declined = 0;
        for (var index = 0; index < input.Links.Count; index++)
        {
            var link = input.Links[index];
            // The main form's preview title belongs only to its single link.
            // Each batch item uses its own URL until normal processing.
            var request = settings with { Url = link, DisplayName = link };
            var item = queue.TryEnqueue(request, duplicate => confirmDuplicate(duplicate, index + 1));
            if (item is null)
                declined++;
            else
                accepted.Add(item);
        }

        return new BulkEnqueueResult(accepted.AsReadOnly(), declined);
    }
}
