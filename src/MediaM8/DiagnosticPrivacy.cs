using System.Text.RegularExpressions;

namespace MediaM8;

// Output boundary only: never change original requests or the evidence used
// by the download/failure classifiers. This is not a general secret detector.
internal static class DiagnosticPrivacy
{
    internal const string SharingNotice =
        "Private diagnostics: web addresses are omitted where recognized. Paths, titles, IDs and other private information may remain. Review and redact before sharing.";

    // Prefer omitting the complete contiguous token to trying to distinguish
    // sensitive URL components. This also covers malformed HTTP(S) addresses
    // that a subprocess may print. Quoting/punctuation inside the token is
    // intentionally omitted too; surrounding whitespace and other text remain.
    private static readonly Regex WebAddress = new(
        @"https?://\S+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string OmitWebAddresses(string text) =>
        WebAddress.Replace(text, "[web address omitted]");

    internal static string ErrorDetails(string details, string sessionLogPath) =>
        SharingNotice + Environment.NewLine + Environment.NewLine +
        OmitWebAddresses(details.Trim()) + Environment.NewLine + Environment.NewLine +
        "Session log: " + sessionLogPath;
}
