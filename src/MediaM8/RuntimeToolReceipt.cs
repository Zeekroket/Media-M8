using System.Security.Cryptography;
using System.Text.Json;

namespace MediaM8;

internal enum ToolReceiptState { Match, Legacy, Invalid, Changed }
internal sealed record ToolReceiptEvidence(ToolReceiptState State, string Detail,
    string? Release = null, DateTimeOffset? ObservedAtUtc = null)
{
    internal bool BlocksCheck => State is ToolReceiptState.Invalid or ToolReceiptState.Changed;
}

// Read-only comparison against the local acquisition receipt, not a publisher
// signature check. Call under the same shared lease used for tool execution.
internal static class RuntimeToolReceipt
{
    internal static ToolReceiptEvidence Inspect(string toolsDirectory, RuntimeToolKind kind,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = RuntimeToolSource.For(kind);
        var directory = Path.Combine(toolsDirectory, "provenance");
        try
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(directory); }
            catch (FileNotFoundException) { return Legacy(); }
            catch (DirectoryNotFoundException) { return Legacy(); }
            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
                return Invalid();

            var path = Path.Combine(directory, kind.ToString().ToLowerInvariant() + ".json");
            if (!RuntimeToolRecovery.RegularFileExists(path)) return Legacy();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length is <= 0 or > 1024 * 1024) return Invalid();
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            RejectDuplicates(root);
            if (root.GetProperty("SchemaVersion").GetInt32() != 1 ||
                root.GetProperty("Repository").GetString() != source.Repository ||
                root.GetProperty("ReleaseId").GetInt64() <= 0 ||
                root.GetProperty("Verification").GetString() != "GitHub release metadata and named upstream checksum matched; installed member hashes matched" ||
                root.GetProperty("IndependentPublisherVerification").GetString() != "Not performed")
                return Invalid();

            var tag = root.GetProperty("Tag").GetString();
            var observed = root.GetProperty("ObservedAtUtc").GetDateTimeOffset();
            if (string.IsNullOrWhiteSpace(tag) || tag.Length > 200 ||
                tag.Any(char.IsControl) || observed == default ||
                !ValidAsset(root.GetProperty("Payload"), source.PayloadName) ||
                !ValidAsset(root.GetProperty("Checksum"), source.ChecksumName) ||
                root.GetProperty("Payload").GetProperty("Id").GetInt64() ==
                root.GetProperty("Checksum").GetProperty("Id").GetInt64())
                return Invalid();

            var members = root.GetProperty("Members").EnumerateArray().ToArray();
            if (members.Length != source.Members.Length) return Invalid();
            var expected = new List<(string Name, long Size, string Digest)>();
            foreach (var name in source.Members)
            {
                var matches = members.Where(m => m.GetProperty("Name").GetString() == name).ToArray();
                if (matches.Length != 1) return Invalid();
                var member = matches[0];
                var digest = member.GetProperty("Sha256").GetString();
                var size = member.GetProperty("Size").GetInt64();
                if (!IsSha256(digest) || size <= 0 ||
                    string.IsNullOrWhiteSpace(member.GetProperty("ArchiveMember").GetString()))
                    return Invalid();
                expected.Add((name, size, digest!));
            }

            // The direct yt-dlp asset is itself the installed member.
            if (kind == RuntimeToolKind.YtDlp &&
                (expected[0].Size != root.GetProperty("Payload").GetProperty("Size").GetInt64() ||
                 !string.Equals(expected[0].Digest, root.GetProperty("Payload").GetProperty("MeasuredSha256").GetString(),
                    StringComparison.OrdinalIgnoreCase)))
                return Invalid();

            var release = source.Repository + " / " + tag;
            foreach (var member in expected)
            {
                token.ThrowIfCancellationRequested();
                var memberPath = Path.Combine(toolsDirectory, member.Name);
                if (!RuntimeToolRecovery.RegularFileExists(memberPath))
                    return Changed(release, observed, member.Name + " is missing.");
                using var binary = new FileStream(memberPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (binary.Length != member.Size ||
                    !Convert.ToHexString(SHA256.HashData(binary)).Equals(member.Digest, StringComparison.OrdinalIgnoreCase))
                    return Changed(release, observed, member.Name + " differs from the recorded size or SHA-256.");
            }

            return new(ToolReceiptState.Match,
                "Current member size and SHA-256 match the local receipt. Independent publisher verification was not performed.",
                release, observed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or FormatException or KeyNotFoundException or
            ArgumentException or System.Security.SecurityException)
        {
            return Invalid();
        }
    }

    private static ToolReceiptEvidence Legacy() => new(ToolReceiptState.Legacy,
        "No local acquisition receipt. Existing bytes are unverified; a successful start is not a digest or authenticity check.");

    private static ToolReceiptEvidence Invalid() => new(ToolReceiptState.Invalid,
        "Local receipt or member could not be read or validated. No digest match established.");

    private static ToolReceiptEvidence Changed(string release, DateTimeOffset observed, string detail) =>
        new(ToolReceiptState.Changed, detail + " Independent publisher verification was not performed.", release, observed);

    private static bool IsSha256(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static bool ValidAsset(JsonElement asset, string name)
    {
        var expected = asset.GetProperty("ExpectedSha256").GetString();
        var measured = asset.GetProperty("MeasuredSha256").GetString();
        return asset.GetProperty("Id").GetInt64() > 0 &&
            asset.GetProperty("Name").GetString() == name &&
            asset.GetProperty("Size").GetInt64() > 0 &&
            IsSha256(expected) && IsSha256(measured) &&
            string.Equals(expected, measured, StringComparison.OrdinalIgnoreCase);
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new JsonException("Duplicate receipt field.");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicates(item);
    }
}
