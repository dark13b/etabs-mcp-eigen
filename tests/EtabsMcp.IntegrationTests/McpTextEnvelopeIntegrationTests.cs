using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// End-to-end guard for the Claude Code tool-schema compatibility fix, over the real stdio
/// transport and the official MCP client. The tools no longer advertise an <c>outputSchema</c>
/// (Claude Code v2.1.186 rejected the boolean <c>properties.data</c> subschema that
/// the previous generic response type produced), so the direct business JSON must keep arriving
/// as one text content block.
///
/// These tests need no ETABS instance: with no connection the read tools answer successfully and
/// the mutating tools answer with a native MCP tool error. Both paths still have to be well-formed JSON.
/// </summary>
public sealed class McpTextEnvelopeIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    private static StdioClientTransport CreateTransport(string dataRoot) => new(new StdioClientTransportOptions
    {
        Name = "ETABS MCP text-envelope contract",
        Command = "dotnet",
        Arguments = [typeof(ConnectionTools).Assembly.Location],
        WorkingDirectory = Path.GetDirectoryName(typeof(ConnectionTools).Assembly.Location),
        EnvironmentVariables = new Dictionary<string, string?>
        {
            ["EtabsMcp__DataRoot"] = dataRoot,
            ["EtabsMcp__Mode"] = "EditWithConfirmation"
        }
    });

    private static string TextEnvelopeOf(CallToolResult result)
    {
        Assert.Single(result.Content);
        var textBlocks = result.Content.OfType<TextContentBlock>().ToArray();
        Assert.True(
            textBlocks.Length == 1,
            $"Expected exactly one text content block carrying the business JSON, got {textBlocks.Length}.");
        return textBlocks[0].Text;
    }

    [Fact]
    public async Task Tools_list_advertises_no_output_schema_over_the_wire()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-schema-{Guid.NewGuid():N}");
        try
        {
            await using var client = await McpClient.CreateAsync(CreateTransport(dataRoot));
            var tools = await client.ListToolsAsync();

            Assert.NotEmpty(tools);
            var offenders = tools
                .Where(tool => tool.ProtocolTool.OutputSchema is not null)
                .Select(tool => tool.Name)
                .ToArray();

            Assert.True(
                offenders.Length == 0,
                $"Claude Code rejects advertised output schemas. Offending tools: {string.Join(", ", offenders)}.");
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    public async Task Read_tool_returns_business_json_as_one_text_content_block()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-read-{Guid.NewGuid():N}");
        try
        {
            await using var client = await McpClient.CreateAsync(CreateTransport(dataRoot));
            var result = await client.CallToolAsync("get_session_info", new Dictionary<string, object?>());

            Assert.Null(result.StructuredContent);
            using var json = JsonDocument.Parse(TextEnvelopeOf(result));
            var root = json.RootElement;

            Assert.False(result.IsError);
            Assert.Equal(JsonValueKind.Object, root.ValueKind);
            Assert.True(root.TryGetProperty("state", out _));
            Assert.False(root.TryGetProperty("success", out _));
            Assert.False(root.TryGetProperty("data", out _));
            Assert.False(root.TryGetProperty("meta", out _));
            Assert.False(root.TryGetProperty("schema_version", out _));
            var metadata = Assert.IsType<JsonObject>(result.Meta?["com.github.dark13b/etabs-mcp"]);
            Assert.Equal("kN-m-C", metadata["units_system"]!.GetValue<string>());
            Assert.IsType<JsonArray>(metadata["warnings"]);

            // The business payload must still round-trip through the server's own serializer options.
            var reread = JsonSerializer.Deserialize<JsonElement>(TextEnvelopeOf(result), JsonOptions);
            Assert.Equal(JsonValueKind.Object, reread.ValueKind);
            Assert.True(reread.TryGetProperty("model_revision", out _));
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    public async Task Mutating_tool_returns_native_error_and_machine_readable_text()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-mutate-{Guid.NewGuid():N}");
        try
        {
            await using var client = await McpClient.CreateAsync(CreateTransport(dataRoot));

            // No ETABS connection, so the edit is refused. The refusal must still be a native
            // tool error with machine-readable text, not prose or a transport-level failure.
            var result = await client.CallToolAsync("add_material", new Dictionary<string, object?>
            {
                ["name"] = "ENVELOPE_PROBE",
                ["type"] = "Concrete",
                ["elasticModulusKnPerM2"] = 25_000_000d,
                ["poissonRatio"] = 0.2d,
                ["thermalCoefficientPerC"] = 1e-5d
            });

            Assert.Null(result.StructuredContent);
            using var json = JsonDocument.Parse(TextEnvelopeOf(result));
            var root = json.RootElement;

            Assert.True(result.IsError);
            Assert.False(root.TryGetProperty("success", out _));
            Assert.False(root.TryGetProperty("schema_version", out _));
            Assert.False(root.TryGetProperty("data", out _));

            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("code").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("message").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("suggested_action").GetString()));
            Assert.Equal(JsonValueKind.True, root.GetProperty("recoverable").ValueKind);

            var reread = JsonSerializer.Deserialize<JsonElement>(TextEnvelopeOf(result), JsonOptions);
            Assert.False(string.IsNullOrWhiteSpace(reread.GetProperty("code").GetString()));
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    public async Task TEL1_Stdio_call_tool_correlates_host_task_id_without_inventing_missing_ids()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-tel1-{Guid.NewGuid():N}");
        try
        {
            await using (var client = await McpClient.CreateAsync(CreateTransport(dataRoot)))
            {
                await client.CallToolAsync(
                    new CallToolRequestParams
                    {
                        Name = "get_session_info",
                        Arguments = new Dictionary<string, JsonElement>(),
                        Meta = new JsonObject { ["task_id"] = "task-stdio-001" }
                    });

                await client.CallToolAsync(
                    new CallToolRequestParams
                    {
                        Name = "get_session_info",
                        Arguments = new Dictionary<string, JsonElement>()
                    });
            }

            var auditPath = Path.Combine(dataRoot, "audit.jsonl");
            Assert.True(File.Exists(auditPath), "Expected audit.jsonl to be written.");
            var lines = await File.ReadAllLinesAsync(auditPath);
            Assert.True(lines.Length >= 2, $"Expected at least 2 audit lines, got {lines.Length}.");

            using var first = JsonDocument.Parse(lines[0]);
            Assert.Equal("task-stdio-001", first.RootElement.GetProperty("task_id").GetString());

            using var second = JsonDocument.Parse(lines[1]);
            Assert.False(
                second.RootElement.TryGetProperty("task_id", out var missingTaskId) && missingTaskId.ValueKind != JsonValueKind.Null,
                "Server must not invent or infer a task_id when the host did not supply one.");
        }
        finally
        {
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }
}
