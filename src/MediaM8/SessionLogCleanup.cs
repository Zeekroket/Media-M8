using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MediaM8;

internal readonly record struct LogFileStamp(uint Volume, ulong Id, long Length, long LastWrite);
internal sealed record LogCleanupCandidate(string Name, LogFileStamp Stamp);
internal sealed record LogCleanupPlan(string Directory, string CurrentLog, DateTime CutoffUtc,
    LogFileStamp Root, IReadOnlyList<LogCleanupCandidate> Candidates, int NotSelected,
    IReadOnlyList<string> InspectionFailures);
internal sealed record LogCleanupResult(int Removed, int Skipped, int Failed, IReadOnlyList<string> Details);

internal static class SessionLogCleanup
{
    public const int RetentionDays = 30;
    private const uint ReadAttributes = 0x80;
    private const uint DeleteAccess = 0x10000;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint ShareReadWrite = 3;
    private const uint ShareAll = 7;

    public static bool IsSessionLogName(string name) =>
        name.Length == 27 && name.StartsWith("MediaM8-", StringComparison.Ordinal) &&
        name.EndsWith(".log", StringComparison.Ordinal) &&
        DateTime.TryParseExact(name[8..^4], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _);

    public static LogCleanupPlan Preview(string directory, string currentLog, DateTime utcNow)
    {
        directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        currentLog = Path.GetFullPath(currentLog);
        var cutoff = utcNow.ToUniversalTime().AddDays(-RetentionDays);
        using var root = DirectoryLease.Open(directory);
        var candidates = new List<LogCleanupCandidate>();
        var failures = new List<string>();
        var notSelected = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(path);
            if (!IsSessionLogName(name) || SamePath(path, currentLog))
            {
                notSelected++;
                continue;
            }

            try
            {
                using var handle = Open(path, ReadAttributes, ShareAll);
                var info = Info(handle);
                if (!IsOrdinaryFile(info) || Stamp(info).LastWrite >= cutoff.ToFileTimeUtc())
                {
                    notSelected++;
                    continue;
                }
                candidates.Add(new(name, Stamp(info)));
            }
            catch (Exception ex) { failures.Add($"{name}: {ex.Message}"); }
        }

        return new(directory, currentLog, cutoff, root.Stamp,
            candidates.OrderBy(c => c.Name, StringComparer.Ordinal).ToArray(),
            notSelected, failures.AsReadOnly());
    }

    public static LogCleanupResult Execute(LogCleanupPlan plan)
    {
        using var root = DirectoryLease.Open(plan.Directory);
        if (root.Stamp.Volume != plan.Root.Volume || root.Stamp.Id != plan.Root.Id)
            throw new IOException("The logs directory changed after preview. Nothing was deleted.");

        var removed = 0;
        var skipped = 0;
        var failed = 0;
        var details = new List<string>();
        foreach (var candidate in plan.Candidates)
        {
            if (!IsSessionLogName(candidate.Name))
            {
                skipped++;
                details.Add($"Skipped: {candidate.Name} — unrecognized name.");
                continue;
            }

            var path = Path.Combine(plan.Directory, candidate.Name);
            if (SamePath(path, plan.CurrentLog))
            {
                skipped++;
                details.Add($"Skipped: {candidate.Name} — current session.");
                continue;
            }

            try
            {
                // A single exclusive handle provides both validation and deletion.
                // No close-and-reopen gap or path-based delete after validation.
                using (var handle = Open(path, ReadAttributes | DeleteAccess, 0))
                {
                    var info = Info(handle);
                    var stamp = Stamp(info);
                    if (!IsOrdinaryFile(info) || stamp != candidate.Stamp ||
                        stamp.LastWrite >= plan.CutoffUtc.ToFileTimeUtc())
                    {
                        skipped++;
                        details.Add($"Skipped: {candidate.Name} — changed or no longer eligible.");
                        continue;
                    }

                    byte disposition = 1; // FILE_DISPOSITION_INFO.DeleteFile (BOOLEAN)
                    if (!SetFileInformationByHandle(handle, 4, ref disposition, 1))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                removed++;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3 or 32 or 33 or 303)
            {
                skipped++;
                details.Add($"Skipped: {candidate.Name} — missing or in use ({ex.Message}).");
            }
            catch (Exception ex)
            {
                failed++;
                details.Add($"Failed: {candidate.Name} — {ex.Message}");
            }
        }
        return new(removed, skipped, failed, details.AsReadOnly());
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsOrdinaryFile(NativeFileInfo info) =>
        (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
        info.Links == 1;

    private static SafeFileHandle Open(string path, uint access, uint share)
    {
        var handle = CreateFileW(path, access, share, IntPtr.Zero, OpenExisting,
            OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        return handle;
    }

    private static NativeFileInfo Info(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }

    private static LogFileStamp Stamp(NativeFileInfo info) =>
        new(info.Volume, ((ulong)info.IdHigh << 32) | info.IdLow,
            ((long)info.SizeHigh << 32) | info.SizeLow,
            ((long)info.WriteHigh << 32) | info.WriteLow);

    // Refuse directory reparse points, including ancestors, and hold handles
    // without delete sharing so those directories cannot be renamed/replaced
    // during enumeration or deletion. Never recurse into log subdirectories.
    private sealed class DirectoryLease : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = new();
        public LogFileStamp Stamp { get; private set; }

        public static DirectoryLease Open(string directory)
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Session log cleanup requires Windows.");
            var lease = new DirectoryLease();
            try
            {
                var chain = new Stack<string>();
                for (DirectoryInfo? parent = new(directory); parent is not null; parent = parent.Parent)
                    chain.Push(parent.FullName);
                foreach (var path in chain)
                {
                    var handle = SessionLogCleanup.Open(path, ReadAttributes, ShareReadWrite);
                    lease._handles.Add(handle);
                    var info = Info(handle);
                    if ((info.Attributes & (uint)FileAttributes.Directory) == 0 ||
                        (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Log cleanup does not follow directory links: " + path);
                    lease.Stamp = SessionLogCleanup.Stamp(info);
                }
                return lease;
            }
            catch { lease.Dispose(); throw; }
        }

        public void Dispose()
        {
            for (var i = _handles.Count - 1; i >= 0; i--)
                _handles[i].Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileInfo
    {
        public uint Attributes;
        public uint CreationLow, CreationHigh;
        public uint AccessLow, AccessHigh;
        public uint WriteLow, WriteHigh;
        public uint Volume;
        public uint SizeHigh, SizeLow;
        public uint Links;
        public uint IdHigh, IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out NativeFileInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass,
        ref byte info, uint size);
}
