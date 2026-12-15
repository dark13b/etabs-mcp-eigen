using System.Text.Json;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// MCP stdio protocol regression tests for Wave 22 human approval enforcement and
/// least-privilege server defaults (no live ETABS instance required).
/// </summary>
public sealed class McpHumanApprovalProtocolTests
{
    private static StdioClientTransport CreateTransport(string dataRoot, string? mode = null)
    {
        var env = new Dictionary<string, string?>
        {
            ["EtabsMcp__DataRoot"] = dataRoot
        };
        if (!string.IsNullOrWhiteSpace(mode))
        {
            env["EtabsMcp__Mode"] = mode;
        }

        return new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "ETABS MCP Wave 22 protocol regression",
            Command = "dotnet",
            Arguments = [typeof(ConnectionTools).Assembly.Location],
            WorkingDirectory = Path.GetDirectoryName(typeof(ConnectionTools).Assembly.Location),
            EnvironmentVariables = env
        });
    }

    [Fact]
    public async Task Stdio_server_defaults_to_least_privilege_InspectOnly_and_exposes_no_self_approval_tool()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-w22-default-{Guid.NewGuid():N}");
        try
        {
            await using var client = await McpClient.CreateAsync(CreateTransport(dataRoot));

            var tools = await client.ListToolsAsync();
            Assert.NotEmpty(tools);
            Assert.DoesNotContain(tools, t =>
                t.Name.Contains("approve", StringComparison.OrdinalIgnoreCase)
                || t.Name.Contains("grant", StringComparison.OrdinalIgnoreCase));

            // Default mode must forbid destructive mutations even if the client invokes apply_change_set directly.
            var applyResult = await client.CallToolAsync("apply_change_set", new Dictionary<string, object?>
            {
                ["changeSetId"] = "cs-1",
                ["confirmationToken"] = "forged-token"
            });

            Assert.True(applyResult.IsError);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(applyResult.Content)).Text;
            using var json = JsonDocument.Parse(text);
            Assert.Equal("MODE_FORBIDS_OPERATION", json.RootElement.GetProperty("code").GetString());
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    public async Task Stdio_server_in_EditWithConfirmation_mode_fails_closed_on_forged_tokens_and_never_creates_approval_files()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-w22-edit-{Guid.NewGuid():N}");
        try
        {
            await using var client = await McpClient.CreateAsync(CreateTransport(dataRoot, "EditWithConfirmation"));

            var closeResult = await client.CallToolAsync("close_etabs", new Dictionary<string, object?>
            {
                ["save"] = false,
                ["confirmationToken"] = "autonomous-forged-token"
            });

            Assert.True(closeResult.IsError);
            var text = Assert.IsType<TextContentBlock>(Assert.Single(closeResult.Content)).Text;
            using var json = JsonDocument.Parse(text);
            var code = json.RootElement.GetProperty("code").GetString();
            Assert.True(code is "MODE_FORBIDS_OPERATION" or "CONFIRMATION_REQUIRED", $"Unexpected error code: {code}");

            var approvalDir = Path.Combine(dataRoot, "approvals");
            if (Directory.Exists(approvalDir))
            {
                Assert.Empty(Directory.GetFiles(approvalDir, "*.approval.json"));
            }
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }
}
