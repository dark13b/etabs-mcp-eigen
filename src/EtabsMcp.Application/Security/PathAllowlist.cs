namespace EtabsMcp.Application.Security;

public sealed class PathAllowlist
{
    private readonly string[] roots;

    public PathAllowlist(IEnumerable<string> roots)
    {
        this.roots = roots.Select(NormalizeRoot).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (this.roots.Length == 0)
        {
            throw new ArgumentException("At least one allowlisted root is required.", nameof(roots));
        }
    }

    public bool IsAllowed(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || IsDevicePath(path))
        {
            return false;
        }

        var canonicalPath = Path.GetFullPath(path);
        return !IsDevicePath(canonicalPath)
            && roots.Any(root => canonicalPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            && !TraversesReparsePoint(canonicalPath);
    }

    private static string NormalizeRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root) || IsDevicePath(root))
        {
            throw new ArgumentException("Allowlisted roots must be absolute paths.", nameof(root));
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
    }

    private static bool IsDevicePath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            return true;
        }

        return path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries)
            .Any(IsReservedDeviceName);
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var name = segment.Split('.', 2)[0].TrimEnd(' ');
        return name.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || name.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || name.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)
            || (name.Length == 4
                && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && name[3] is >= '1' and <= '9');
    }

    private static bool TraversesReparsePoint(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            return true;
        }

        var current = root;
        if (PathComponentState(current) == ComponentState.ReparseOrUnavailable)
        {
            return true;
        }

        foreach (var component in path[root.Length..].Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            var state = PathComponentState(current);
            if (state == ComponentState.Missing)
            {
                return false;
            }

            if (state == ComponentState.ReparseOrUnavailable)
            {
                return true;
            }
        }

        return false;
    }

    private static ComponentState PathComponentState(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ? ComponentState.ReparseOrUnavailable : ComponentState.Regular;
        }
        catch (FileNotFoundException)
        {
            return ComponentState.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return ComponentState.Missing;
        }
        catch (IOException)
        {
            return ComponentState.ReparseOrUnavailable;
        }
        catch (UnauthorizedAccessException)
        {
            return ComponentState.ReparseOrUnavailable;
        }
    }

    private enum ComponentState { Missing, Regular, ReparseOrUnavailable }
}
