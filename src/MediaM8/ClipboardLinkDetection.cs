namespace MediaM8;

internal static class ClipboardLinkDetection
{
    // Read only when a link can actually be offered; the text is never retained.
    public static bool ShouldOffer(string? currentLink, bool canAccept, Func<string?> readClipboard)
    {
        if (!canAccept || !string.IsNullOrWhiteSpace(currentLink))
            return false;

        try
        {
            return IsPlausibleWebLink(readClipboard());
        }
        catch (Exception)
        {
            // Clipboard access may temporarily fail. A passive hint must not
            // show errors or interfere with the explicit Paste workflow.
            return false;
        }
    }

    internal static bool IsPlausibleWebLink(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var value = text.Trim();
        if (value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ||
            value.Contains('\\') ||
            (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
             !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            return false;

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.IsWellFormedOriginalString() &&
            !string.IsNullOrEmpty(uri.Host) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
