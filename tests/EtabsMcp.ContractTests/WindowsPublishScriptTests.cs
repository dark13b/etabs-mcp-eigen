namespace EtabsMcp.ContractTests;

public sealed class WindowsPublishScriptTests
{
    [Fact]
    public void Publish_script_uses_a_fixed_reparse_checked_self_contained_release_output()
    {
        var repositoryRoot = FindRepositoryRoot();
        var scriptPath = Path.Combine(repositoryRoot, "tools", "publish-win-x64.ps1");
        var gitIgnorePath = Path.Combine(repositoryRoot, ".gitignore");
        var releaseGuidePath = Path.Combine(repositoryRoot, "docs", "wiki", "release-and-packaging.md");

        Assert.True(File.Exists(scriptPath), $"Missing publish script: {scriptPath}");

        var script = File.ReadAllText(scriptPath);

        Assert.Contains("EtabsMcp.Server.csproj", script, StringComparison.Ordinal);
        Assert.Matches("(?s)--configuration\\s+Release", script);
        Assert.Matches("(?s)--runtime\\s+win-x64", script);
        Assert.Matches("(?s)--self-contained\\s+true", script);
        Assert.Matches("(?s)--output\\s+\\$publishDirectory", script);
        Assert.Contains("tools\\artifacts", script, StringComparison.Ordinal);
        Assert.Contains("Join-Path $artifactsRoot 'publish'", script, StringComparison.Ordinal);
        Assert.Contains("Join-Path $publishRoot 'win-x64'", script, StringComparison.Ordinal);
        Assert.Contains("[System.IO.File]::GetAttributes", script, StringComparison.Ordinal);
        Assert.Contains("Assert-NoReparsePointsInDirectory", script, StringComparison.Ordinal);
        Assert.Matches("(?s)Assert-NoReparsePointsInDirectory\\s+\\$publishDirectory.*Remove-Item\\s+-LiteralPath\\s+\\$publishDirectory\\s+-Recurse\\s+-Force", script);
        Assert.Contains("tools/artifacts/", File.ReadAllText(gitIgnorePath), StringComparison.Ordinal);
        Assert.Contains("--output tools\\artifacts\\publish\\win-x64", File.ReadAllText(releaseGuidePath), StringComparison.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "EtabsMcp.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not locate the repository root.");
    }
}
