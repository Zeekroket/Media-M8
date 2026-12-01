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
            // A bundled CoreCLR would expose no physical core-library location.
            // Require the core library to be loaded from a separate installation.
            var coreLibrary = typeof(object).Assembly.Location;
            if (string.IsNullOrEmpty(coreLibrary) ||
                string.Equals(Path.GetDirectoryName(coreLibrary), AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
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
            || ex is UnauthorizedAccessException || ex is CryptographicException)
        {
            Console.Error.WriteLine("Embedded licence verification failed: " + ex.Message);
            return 1;
        }
    }
}
