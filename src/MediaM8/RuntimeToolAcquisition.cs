using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaM8;

internal enum RuntimeToolKind { YtDlp, FFmpeg, Deno }

internal sealed record RuntimeToolSource(
    string Repository, string ReleaseEndpoint, string PayloadName, string ChecksumName,
    string DisplayName, string[] Members)
{
    internal static RuntimeToolSource For(RuntimeToolKind kind) => kind switch
    {
        RuntimeToolKind.YtDlp => new("yt-dlp/yt-dlp", "latest", "yt-dlp.exe", "SHA2-256SUMS", "yt-dlp", ["yt-dlp.exe"]),
        RuntimeToolKind.FFmpeg => new("yt-dlp/FFmpeg-Builds", "tags/latest", "ffmpeg-master-latest-win64-gpl.zip", "checksums.sha256", "FFmpeg/ffprobe", ["ffmpeg.exe", "ffprobe.exe"]),
        RuntimeToolKind.Deno => new("denoland/deno", "latest", "deno-x86_64-pc-windows-msvc.zip", "deno-x86_64-pc-windows-msvc.zip.sha256sum", "Deno", ["deno.exe"]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

internal sealed record RuntimeToolAsset(long Id, string Name, long Size, string Sha256);
internal sealed record RuntimeToolRelease(string Repository, long Id, string Tag,
    RuntimeToolAsset Payload, RuntimeToolAsset Checksum);
internal sealed record RuntimeToolMember(string Name, string ArchiveMember, long Size, string Sha256);
internal sealed record AcquiredRuntimeTools(RuntimeToolKind Kind, RuntimeToolRelease Release,
    string MeasuredPayloadSha256, string MeasuredChecksumSha256, RuntimeToolMember[] Members,
    string StagingDirectory);

internal static class RuntimeToolAcquisition
{
    private const long MaxMetadataBytes = 4 * 1024 * 1024;
    private const long MaxChecksumBytes = 1024 * 1024;
    private const long MaxPayloadBytes = 1024L * 1024 * 1024;
    private const long MaxMemberBytes = 512L * 1024 * 1024;
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(10);

    private static InvalidOperationException Invalid(string reason) =>
        new($"Tool verification failed: {reason}. Try setting up or refreshing tools again.");

    private static JsonElement Required(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Invalid("unexpected release metadata");
        var properties = element.EnumerateObject().Where(p => p.NameEquals(name)).ToArray();
        if (properties.Length != 1)
            throw Invalid("missing or ambiguous release metadata");
        return properties[0].Value;
    }

    private static string Text(JsonElement element, string name) =>
        Required(element, name).GetString() ?? throw Invalid("missing release metadata value");

    private static long Positive(JsonElement element, string name)
    {
        var value = Required(element, name).GetInt64();
        return value > 0 ? value : throw Invalid("invalid release identity or size");
    }

    internal static RuntimeToolRelease ParseRelease(RuntimeToolKind kind, JsonElement root)
    {
        var source = RuntimeToolSource.For(kind);
        var id = Positive(root, "id");
        var tag = Text(root, "tag_name");
        if (Required(root, "draft").GetBoolean() || Required(root, "prerelease").GetBoolean() ||
            !Regex.IsMatch(tag, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z") ||
            (kind == RuntimeToolKind.FFmpeg && tag != "latest"))
            throw Invalid("unexpected release tag or status");

        var assets = Required(root, "assets").EnumerateArray().ToArray();
        RuntimeToolAsset Select(string name, long maxSize)
        {
            var matches = assets.Where(a => string.Equals(Text(a, "name"), name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || Text(matches[0], "name") != name)
                throw Invalid($"missing or ambiguous asset {name}");
            var asset = matches[0];
            var assetId = Positive(asset, "id");
            var size = Positive(asset, "size");
            var digest = Text(asset, "digest");
            var apiUrl = AssetUrl(source.Repository, assetId);
            var browserUrl = $"https://github.com/{source.Repository}/releases/download/{tag}/{name}";
            if (size > maxSize || Text(asset, "state") != "uploaded" ||
                Text(asset, "url") != apiUrl || Text(asset, "browser_download_url") != browserUrl ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsSha256(digest[7..]))
                throw Invalid($"unexpected asset metadata for {name}");
            return new(assetId, name, size, digest[7..].ToLowerInvariant());
        }

        var payload = Select(source.PayloadName, MaxPayloadBytes);
        var checksum = Select(source.ChecksumName, MaxChecksumBytes);
        if (payload.Id == checksum.Id)
            throw Invalid("duplicate asset identity");
        return new(source.Repository, id, tag, payload, checksum);
    }

    private static string AssetUrl(string repository, long id) =>
        $"https://api.github.com/repos/{repository}/releases/assets/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);

    internal static string ParseChecksum(RuntimeToolKind kind, string text)
    {
        var source = RuntimeToolSource.For(kind);
        var lines = text.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length != 0).ToArray();

        // The Deno Windows release workflow emits PowerShell Get-FileHash | Format-List.
        if (kind == RuntimeToolKind.Deno && lines.Any(l => l.StartsWith("Algorithm", StringComparison.Ordinal)))
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                var field = Regex.Match(line, @"\A(Algorithm|Hash|Path)[ \t]*:[ \t]*(.+)\z");
                if (!field.Success || !fields.TryAdd(field.Groups[1].Value, field.Groups[2].Value))
                    throw Invalid("ambiguous Deno checksum fields");
            }
            if (fields.Count != 3 || !fields.TryGetValue("Algorithm", out var algorithm) ||
                algorithm != "SHA256" || !fields.TryGetValue("Hash", out var hash) ||
                !IsSha256(hash) || !fields.TryGetValue("Path", out var path) ||
                path.Replace('\\', '/').Split('/').Last() != source.PayloadName)
                throw Invalid("unexpected Deno checksum identity");
            return hash.ToLowerInvariant();
        }

        string? selected = null;
        foreach (var line in lines)
        {
            var row = Regex.Match(line, @"\A([a-fA-F0-9]{64})[ \t]+\*?(.+)\z");
            if (!row.Success)
                throw Invalid("malformed named SHA-256 checksum");
            var name = row.Groups[2].Value;
            if (!name.Equals(source.PayloadName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (name != source.PayloadName || selected is not null)
                throw Invalid("ambiguous named SHA-256 checksum");
            selected = row.Groups[1].Value;
        }
        return selected?.ToLowerInvariant() ?? throw Invalid("expected named SHA-256 checksum is missing");
    }

    internal static bool IsAllowedAssetRedirect(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) &&
        (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com");

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri uri, bool asset,
        CancellationToken token)
    {
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(
                asset ? "application/octet-stream" : "application/vnd.github+json"));
            if (uri.Host == "api.github.com")
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
                return response;
            using (response)
            {
                var status = (int)response.StatusCode;
                if (!asset || redirects >= 5 || status is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { IsAbsoluteUri: true } location ||
                    !IsAllowedAssetRedirect(location))
                    throw Invalid($"unexpected GitHub response (HTTP {status})");
                uri = location;
            }
        }
    }

    private static async Task<long> CopyBoundedAsync(Stream input, Stream output, long limit,
        Action<long>? progress, CancellationToken token)
    {
        var buffer = new byte[128 * 1024];
        long count = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read == 0) break;
            count += read;
            if (count > limit) throw Invalid("download or member exceeded its allowed size");
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            progress?.Invoke(count);
        }
        return count;
    }

    internal static async Task<RuntimeToolRelease> ResolveAsync(HttpClient client, RuntimeToolKind kind,
        CancellationToken token)
    {
        var source = RuntimeToolSource.For(kind);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TransferTimeout);
        var ct = deadline.Token;
        using var response = await SendAsync(client,
            new Uri($"https://api.github.com/repos/{source.Repository}/releases/{source.ReleaseEndpoint}"),
            false, ct).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > MaxMetadataBytes)
            throw Invalid("release metadata is too large");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await CopyBoundedAsync(input, buffer, MaxMetadataBytes, null, ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(buffer.ToArray());
        return ParseRelease(kind, document.RootElement);
    }

    private static async Task<string> DownloadVerifiedAsync(HttpClient client, string repository,
        RuntimeToolAsset asset, string destination, Action<string, long, long, bool> progress,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TransferTimeout);
        var ct = deadline.Token;
        progress(asset.Name, 0, asset.Size, false);
        using var response = await SendAsync(client, new Uri(AssetUrl(repository, asset.Id)), true, ct)
            .ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw Invalid($"unexpected download size for {asset.Name}");
        await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, useAsync: true))
        {
            var last = DateTime.UtcNow;
            var count = await CopyBoundedAsync(input, output, asset.Size, current =>
            {
                if ((DateTime.UtcNow - last).TotalSeconds >= 2)
                {
                    progress(asset.Name, current, asset.Size, false);
                    last = DateTime.UtcNow;
                }
            }, ct).ConfigureAwait(false);
            if (count != asset.Size) throw Invalid($"incomplete download of {asset.Name}");
        }

        var measured = await HashFileAsync(destination, ct).ConfigureAwait(false);
        if (measured != asset.Sha256) throw Invalid($"SHA-256 mismatch for {asset.Name}");
        progress(asset.Name, asset.Size, asset.Size, true);
        return measured;
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false))
            .ToLowerInvariant();
    }

    internal static async Task<AcquiredRuntimeTools> AcquireAsync(HttpClient client, RuntimeToolKind kind,
        string stagingDirectory, Action<string, long, long, bool> progress, CancellationToken token)
    {
        var source = RuntimeToolSource.For(kind);
        var release = await ResolveAsync(client, kind, token).ConfigureAwait(false);
        var checksumPath = Path.Combine(stagingDirectory, release.Checksum.Name);
        var checksumHash = await DownloadVerifiedAsync(client, release.Repository, release.Checksum,
            checksumPath, progress, token).ConfigureAwait(false);
        var checksum = ParseChecksum(kind, await File.ReadAllTextAsync(checksumPath, token).ConfigureAwait(false));
        if (checksum != release.Payload.Sha256)
            throw Invalid("upstream checksum disagrees with resolved release digest");

        var payloadPath = Path.Combine(stagingDirectory, release.Payload.Name);
        var payloadHash = await DownloadVerifiedAsync(client, release.Repository, release.Payload,
            payloadPath, progress, token).ConfigureAwait(false);
        var members = new List<RuntimeToolMember>();
        if (kind == RuntimeToolKind.YtDlp)
        {
            members.Add(new(release.Payload.Name, release.Payload.Name, release.Payload.Size, payloadHash));
        }
        else
        {
            using var archive = ZipFile.OpenRead(payloadPath);
            foreach (var name in source.Members)
            {
                token.ThrowIfCancellationRequested();
                var matches = archive.Entries.Where(e => string.Equals(
                    e.FullName.Replace('\\', '/').Split('/').Last(), name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1)
                    throw Invalid($"missing or ambiguous archive member {name}");
                var entry = matches[0];
                var parts = entry.FullName.Split('/');
                if (parts.Last() != name || parts.Any(p => p.Length == 0 || p is "." or ".." ||
                    !Regex.IsMatch(p, @"\A[A-Za-z0-9._-]+\z")) ||
                    entry.Length <= 0 || entry.Length > MaxMemberBytes)
                    throw Invalid($"unexpected archive member {name}");

                var path = Path.Combine(stagingDirectory, name);
                await using (var input = entry.Open())
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var count = await CopyBoundedAsync(input, output, entry.Length, null, token).ConfigureAwait(false);
                    if (count != entry.Length) throw Invalid($"incomplete archive member {name}");
                }
                members.Add(new(name, entry.FullName, entry.Length,
                    await HashFileAsync(path, token).ConfigureAwait(false)));
            }
        }

        token.ThrowIfCancellationRequested();
        return new(kind, release, payloadHash, checksumHash, members.ToArray(), stagingDirectory);
    }

    // Existing sequential activation remains intentionally scoped to the verified group.
    // Whole-tool-set rollback and concurrent activation are owned by RM6-03.
    internal static void Activate(AcquiredRuntimeTools acquired, string toolsDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Recheck all staged members before touching any existing tool in this group.
        foreach (var member in acquired.Members)
        {
            using var staged = File.OpenRead(Path.Combine(acquired.StagingDirectory, member.Name));
            if (staged.Length != member.Size ||
                !Convert.ToHexString(SHA256.HashData(staged)).Equals(member.Sha256, StringComparison.OrdinalIgnoreCase))
                throw Invalid($"staged member no longer matches verified bytes: {member.Name}");
        }
        token.ThrowIfCancellationRequested();
        foreach (var member in acquired.Members)
        {
            var target = Path.Combine(toolsDirectory, member.Name);
            File.Copy(Path.Combine(acquired.StagingDirectory, member.Name), target, overwrite: true);
            using var stream = File.OpenRead(target);
            if (stream.Length != member.Size ||
                !Convert.ToHexString(SHA256.HashData(stream)).Equals(member.Sha256, StringComparison.OrdinalIgnoreCase))
                throw Invalid($"installed member does not match verified bytes: {member.Name}");
        }

        // Dated receipts are observations, not proof that active binaries have not changed later.
        var receiptDirectory = Path.Combine(toolsDirectory, "provenance");
        Directory.CreateDirectory(receiptDirectory);
        var receiptPath = Path.Combine(receiptDirectory, acquired.Kind.ToString().ToLowerInvariant() + ".json");
        var temporary = Path.Combine(receiptDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var receipt = new
            {
                SchemaVersion = 1,
                ObservedAtUtc = DateTimeOffset.UtcNow,
                acquired.Release.Repository,
                ReleaseId = acquired.Release.Id,
                acquired.Release.Tag,
                Payload = new { acquired.Release.Payload.Id, acquired.Release.Payload.Name, acquired.Release.Payload.Size,
                    ExpectedSha256 = acquired.Release.Payload.Sha256, MeasuredSha256 = acquired.MeasuredPayloadSha256 },
                Checksum = new { acquired.Release.Checksum.Id, acquired.Release.Checksum.Name, acquired.Release.Checksum.Size,
                    ExpectedSha256 = acquired.Release.Checksum.Sha256, MeasuredSha256 = acquired.MeasuredChecksumSha256 },
                acquired.Members,
                Verification = "GitHub release metadata and named upstream checksum matched; installed member hashes matched",
                IndependentPublisherVerification = "Not performed"
            };
            File.WriteAllText(temporary, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, receiptPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
