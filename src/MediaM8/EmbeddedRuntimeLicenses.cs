using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace MediaM8;

internal static class EmbeddedRuntimeLicenses
{
    private const string Prefix = "MediaM8.RuntimeLicenses.";
    internal const string VerifyArgument = "--verify-embedded-licenses";

    internal static readonly string[] Files =
    [
        "README.txt",
        "NETCore-LICENSE.txt",
        "NETCore-THIRD-PARTY-NOTICES.txt"
    ];

    private static Assembly ResourceAssembly => typeof(EmbeddedRuntimeLicenses).Assembly;

    internal static Stream Open(string file)
    {
        if (!Files.Contains(file, StringComparer.Ordinal))
            throw new InvalidDataException("Unknown embedded licence name.");

        return ResourceAssembly.GetManifestResourceStream(Prefix + file)
            ?? throw new InvalidDataException("Embedded licence file missing: " + file);
    }

    // Only the reviewed resource namespace is inspected. No user paths, files,
    // settings, UI, tools, downloads or acceptance state are touched.
    internal static int Verify(string[] args)
    {
        if (args.Length != 1 || args[0] != VerifyArgument)
            return 2;

        try
        {
            // The Windows framework-dependent host loads CoreCLR from the
            // separately installed runtime. The static self-contained host
            // does not load a separate coreclr.dll module.
            using var process = Process.GetCurrentProcess();
            var appDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            bool externalCoreClr = process.Modules.Cast<ProcessModule>().Any(module =>
                string.Equals(module.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(module.FileName) &&
                !string.Equals(Path.GetDirectoryName(module.FileName), appDirectory, StringComparison.OrdinalIgnoreCase));
            if (!externalCoreClr)
                throw new InvalidDataException("Expected a separately installed .NET runtime.");

            var names = ResourceAssembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(name => name, StringComparer.Ordinal);
            var expected = Files.Select(file => Prefix + file)
                .OrderBy(name => name, StringComparer.Ordinal);
            if (!names.SequenceEqual(expected, StringComparer.Ordinal))
                throw new InvalidDataException("Unexpected embedded licence inventory.");

            var results = Files.Select(file =>
            {
                using var stream = Open(file);
                if (stream.Length == 0)
                    throw new InvalidDataException("Empty embedded licence: " + file);
                return new
                {
                    Name = file,
                    SHA256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant()
                };
            }).ToArray();

            Console.Out.WriteLine(JsonSerializer.Serialize(new { Files = results }));
            Console.Out.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is InvalidOperationException
            || ex is UnauthorizedAccessException || ex is CryptographicException || ex is System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("Embedded licence verification failed: " + ex.Message);
            return 1;
        }
    }
}
