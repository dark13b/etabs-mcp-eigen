using System.Reflection;
using System.Runtime.Loader;

namespace EtabsMcp.Etabs;

/// <summary>
/// Loads CSI's proprietary ETABSv1.dll from the user's own licensed ETABS
/// installation at runtime, instead of redistributing a copy of it in this
/// package. See EtabsMcp.Etabs.csproj's &lt;Private&gt;false&lt;/Private&gt;
/// on the ETABSv1 reference.
/// </summary>
public static class EtabsAssemblyResolver
{
    private const string Etabsv1AssemblyName = "ETABSv1";
    private static bool registered;

    /// <summary>Call once, before any code touches ETABSv1 types (e.g. first line of Program.cs).</summary>
    public static void Register()
    {
        if (registered)
        {
            return;
        }

        registered = true;
        AssemblyLoadContext.Default.Resolving += ResolveEtabsv1;
    }

    private static Assembly? ResolveEtabsv1(AssemblyLoadContext context, AssemblyName name)
    {
        if (!string.Equals(name.Name, Etabsv1AssemblyName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = FindEtabsv1Path() ?? throw new InvalidOperationException(
            "ETABSv1.dll was not found. This server requires a licensed local ETABS 22.x " +
            "installation; it does not ship one. Set the ETABS_INSTALL_DIR environment " +
            "variable to the ETABS installation directory, or install ETABS 22.x to its " +
            @"default location (C:\Program Files\Computers and Structures\ETABS 22).");

        return context.LoadFromAssemblyPath(path);
    }

    private static string? FindEtabsv1Path()
    {
        var installDir = Environment.GetEnvironmentVariable("ETABS_INSTALL_DIR");
        if (!string.IsNullOrWhiteSpace(installDir))
        {
            var configured = Path.Combine(installDir, $"{Etabsv1AssemblyName}.dll");
            if (File.Exists(configured))
            {
                return configured;
            }
        }

        // ponytail: no registry probe here — CSI's exact install-path registry key is
        // unconfirmed, and guessing one wrong fails silently. Scanning the default
        // Program Files location covers every documented-supported install; add a
        // registry probe if a confirmed key is found later.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var csiRoot = Path.Combine(programFiles, "Computers and Structures");
        if (!Directory.Exists(csiRoot))
        {
            return null;
        }

        return Directory.EnumerateDirectories(csiRoot, "ETABS*")
            .OrderDescending(StringComparer.OrdinalIgnoreCase)
            .Select(dir => Path.Combine(dir, $"{Etabsv1AssemblyName}.dll"))
            .FirstOrDefault(File.Exists);
    }
}
