using EtabsMcp.Application.Security;

namespace EtabsMcp.UnitTests;

public sealed class PathAllowlistTests
{
    [Fact]
    public void Regular_file_inside_an_allowlisted_temporary_root_is_accepted()
    {
        using var root = new TemporaryDirectory();
        var file = Path.Combine(root.Path, "models", "building.edb");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "fixture");

        Assert.True(new PathAllowlist([root.Path]).IsAllowed(file));
    }

    [Fact]
    public void Reserved_device_name_inside_an_allowlisted_root_is_rejected()
    {
        using var root = new TemporaryDirectory();

        Assert.False(new PathAllowlist([root.Path]).IsAllowed(Path.Combine(root.Path, "NUL.edb")));
    }

    [Fact]
    public void Path_through_a_reparse_point_inside_an_allowlisted_root_is_rejected()
    {
        using var outside = new TemporaryDirectory();
        using var root = new TemporaryDirectory();
        var link = Path.Combine(root.Path, "escape");
        var targetFile = Path.Combine(outside.Path, "outside.edb");
        File.WriteAllText(targetFile, "fixture");

        CreateDirectoryJunction(link, outside.Path);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        try
        {
            Assert.False(new PathAllowlist([root.Path]).IsAllowed(Path.Combine(link, "outside.edb")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void Path_through_a_broken_junction_inside_an_allowlisted_root_is_rejected()
    {
        using var outside = new TemporaryDirectory();
        using var root = new TemporaryDirectory();
        var link = Path.Combine(root.Path, "broken-escape");

        CreateDirectoryJunction(link, outside.Path);
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Directory.Delete(outside.Path);
        try
        {
            Assert.False(new PathAllowlist([root.Path]).IsAllowed(Path.Combine(link, "outside.edb")));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void Namespace_device_path_is_rejected_at_the_allowlist_boundary()
    {
        var allowlist = new PathAllowlist([@"C:\Models"]);

        Assert.False(allowlist.IsAllowed(@"\\?\C:\Models\building.edb"));
    }

    [Fact]
    public void File_inside_an_allowlisted_root_is_accepted()
    {
        var allowlist = new PathAllowlist([@"C:\Models"]);

        Assert.True(allowlist.IsAllowed(@"C:\Models\Project\building.edb"));
    }

    [Fact]
    public void Prefix_collision_does_not_escape_the_allowlisted_root()
    {
        var allowlist = new PathAllowlist([@"C:\Models"]);

        Assert.False(allowlist.IsAllowed(@"C:\Models-Outside\building.edb"));
    }

    [Fact]
    public void Traversal_outside_the_allowlisted_root_is_rejected()
    {
        var allowlist = new PathAllowlist([@"C:\Models"]);

        Assert.False(allowlist.IsAllowed(@"C:\Models\Project\..\..\secret.edb"));
    }

    [Fact]
    public void Relative_paths_are_rejected_because_their_base_is_ambiguous()
    {
        var allowlist = new PathAllowlist([@"C:\Models"]);

        Assert.False(allowlist.IsAllowed(@"Project\building.edb"));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EtabsMcp-PathAllowlistTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }

    private static void CreateDirectoryJunction(string link, string target)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        if (process is null)
        {
            throw Xunit.Sdk.SkipException.ForSkip("Creating a directory reparse point is not available on this test host.");
        }

        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw Xunit.Sdk.SkipException.ForSkip("Creating a directory reparse point is not permitted on this test host.");
        }
    }
}
