using System.Globalization;
using System.Text;

namespace MediaM8;

internal static class DownloadHistoryCsv
{
    private static readonly UTF8Encoding Encoding = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    public static void Write(TextWriter writer, IEnumerable<DownloadHistoryEntry> entries)
    {
        WriteRow(writer, "RecordedAtUtc", "Outcome", "Title", "SourceUrl", "Format", "Quality", "Destination", "Verification");
        foreach (var entry in entries)
        {
            var request = entry.Request;
            WriteRow(writer, entry.RecordedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                entry.State == DownloadQueueState.CompletedWithSkips ? "With skips" : entry.State.ToString(),
                request.DisplayName, request.Url, request.DownloadAsMp3 ? "MP3" : "Video",
                request.DownloadAsMp3 ? request.AudioQuality : request.VideoQuality, request.Folder,
                "Recorded outcome only; output files have not been verified.");
        }
    }

    private static void WriteRow(TextWriter writer, params string[] fields)
    {
        writer.Write(string.Join(",", fields.Select(Escape)));
        writer.Write("\r\n");
    }

    private static string Escape(string value)
    {
        // CSV quoting alone is not protection against spreadsheet formulas.
        // Also guard formula markers preceded by whitespace/control/format characters.
        var index = 0;
        var unsafePrefix = false;
        while (index < value.Length && (char.IsWhiteSpace(value[index]) || char.IsControl(value[index]) ||
            char.GetUnicodeCategory(value[index]) == UnicodeCategory.Format))
        {
            unsafePrefix |= char.IsControl(value[index]);
            index++;
        }
        if (unsafePrefix || (index < value.Length && "=+-@＝＋－＠".Contains(value[index])))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static void Save(string path, IReadOnlyList<DownloadHistoryEntry> entries, bool overwrite)
    {
        path = Path.GetFullPath(path);
        if (!string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a destination with a .csv extension.", nameof(path));

        // Stage in the destination directory: failed writes leave an existing
        // destination intact. Never overwrite unless explicitly confirmed.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, ".MediaM8-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using (var writer = new StreamWriter(stream, Encoding, bufferSize: 4096, leaveOpen: true))
                    Write(writer, entries);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
        }
        finally
        {
            if (created)
                try { File.Delete(temp); } catch { }
        }
    }
}
