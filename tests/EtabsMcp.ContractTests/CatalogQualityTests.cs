using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Security;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace EtabsMcp.ContractTests;

public sealed class CatalogQualityTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public void Catalog_Contains_Exactly_82_Tools()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        Assert.Equal(85, tools.Length);
        var legacyTools = Program.FilterToolsList(tools, OperatingMode.FullLocalControl, CatalogProfile.LegacyFull);
        Assert.Equal(82, legacyTools.Length);
    }

    [Fact]
    public void Catalog_Tool_Names_Are_Unique()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        var uniqueNames = new HashSet<string>(tools.Select(t => t.Name), StringComparer.Ordinal);
        Assert.Equal(tools.Length, uniqueNames.Count);
    }

    [Fact]
    public void Catalog_All_Descriptions_Are_NonEmpty_And_Distinct()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();

        foreach (var tool in tools)
        {
            Assert.False(string.IsNullOrWhiteSpace(tool.Description), $"Tool '{tool.Name}' has an empty or whitespace description.");
        }

        var uniqueDescriptions = new HashSet<string>(tools.Select(t => t.Description!), StringComparer.Ordinal);
        Assert.Equal(tools.Length, uniqueDescriptions.Count);
    }

    [Fact]
    public void Catalog_Descriptions_Are_Within_Engineering_Length_Bounds()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();

        foreach (var tool in tools)
        {
            var desc = tool.Description ?? string.Empty;
            Assert.True(desc.Length >= 20, $"Tool '{tool.Name}' description is too short ({desc.Length} chars): '{desc}'");
            Assert.NotEqual(tool.Name, desc);
        }
    }

    [Fact]
    public void Catalog_Schemas_Are_Valid_Object_Schemas()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();

        foreach (var tool in tools)
        {
            Assert.Equal(JsonValueKind.Object, tool.InputSchema.ValueKind);
            Assert.True(tool.InputSchema.TryGetProperty("type", out var typeProp), $"Tool '{tool.Name}' input schema missing 'type' property.");
            Assert.Equal("object", typeProp.GetString());
        }
    }

    [Fact]
    public void Catalog_Zero_OutputSchema_And_StructuredContent()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();

        foreach (var tool in tools)
        {
            Assert.Null(tool.OutputSchema);
            Assert.False(tool.InputSchema.ValueKind is JsonValueKind.True or JsonValueKind.False);
        }
    }

    [Fact]
    public void Catalog_Prompt_Cache_Stability_Across_10_Runs()
    {
        string? expectedSha256 = null;
        byte[]? expectedBytes = null;

        for (int i = 0; i < 10; i++)
        {
            var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
            var listResult = new ListToolsResult
            {
                Tools = tools,
                TimeToLive = TimeSpan.FromHours(1),
                CacheScope = CacheScope.Private
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(listResult, JsonOptions);
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes));

            if (i == 0)
            {
                expectedSha256 = sha256;
                expectedBytes = bytes;
            }
            else
            {
                Assert.Equal(expectedSha256, sha256);
                Assert.True(bytes.AsSpan().SequenceEqual(expectedBytes));
            }
        }

        output.WriteLine($"Prompt-cache SHA256: {expectedSha256}");
    }

    [Fact]
    public void Catalog_Total_Payload_Meets_Byte_Target()
    {
        var tools = Program.FilterToolsList(
            CatalogBaselineDiscoveryTests.BuildProtocolTools(),
            OperatingMode.FullLocalControl,
            CatalogProfile.LegacyFull);
        var listResult = new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromHours(1),
            CacheScope = CacheScope.Private
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(listResult, JsonOptions);

        output.WriteLine($"ListToolsResult serialized UTF-8 bytes: {bytes.Length}");
        // Phase IV added engineering fidelity fields to create_model_batch (without adding any new MCP tools).
        Assert.True(bytes.Length <= 43500, $"LegacyFull catalog payload {bytes.Length}B exceeds 43,500B target.");
    }

    [Fact]
    public void Catalog_Selection_Fixture_Is_Valid_And_Comprehensive()
    {
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "tool-selection-cases.json");
        if (!File.Exists(fixturePath))
        {
            fixturePath = Path.Combine(AppContext.BaseDirectory, "fixtures", "tool-selection-cases.json");
        }

        Assert.True(File.Exists(fixturePath), $"Fixture file not found at {fixturePath}");
        var fixtureJson = File.ReadAllText(fixturePath);
        using var doc = JsonDocument.Parse(fixtureJson);
        var array = doc.RootElement;
        Assert.Equal(JsonValueKind.Array, array.ValueKind);
        Assert.True(array.GetArrayLength() >= 60, $"Expected >= 60 selection test cases, got {array.GetArrayLength()}");

        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        var validToolNames = new HashSet<string>(tools.Select(t => t.Name), StringComparer.Ordinal);

        foreach (var element in array.EnumerateArray())
        {
            var intent = element.GetProperty("intent").GetString();
            Assert.False(string.IsNullOrWhiteSpace(intent));

            var primary = element.GetProperty("expected_primary_tool").GetString()!;
            Assert.Contains(primary, validToolNames);

            foreach (var alt in element.GetProperty("acceptable_alternate_tools").EnumerateArray())
            {
                Assert.Contains(alt.GetString()!, validToolNames);
            }

            foreach (var forb in element.GetProperty("forbidden_tools").EnumerateArray())
            {
                Assert.Contains(forb.GetString()!, validToolNames);
            }
        }
    }

    [Fact]
    public void Catalog_Subset_Projections_Calculation()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        int[] subsets = [5, 10, 20, 40, 82];

        output.WriteLine("| Subset Size | Total Bytes | Est Tokens (Bytes/4) | Est Tokens (Bytes/3.5) | Ratio to Full |");
        output.WriteLine("|---|---|---|---|---|");

        var fullBytes = JsonSerializer.SerializeToUtf8Bytes(new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromHours(1),
            CacheScope = CacheScope.Private
        }, JsonOptions).Length;

        foreach (var k in subsets)
        {
            var subTools = tools.Take(k).ToArray();
            var subResult = new ListToolsResult
            {
                Tools = subTools,
                TimeToLive = TimeSpan.FromHours(1),
                CacheScope = CacheScope.Private
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(subResult, JsonOptions).Length;
            var tokens4 = (int)Math.Ceiling(bytes / 4.0);
            var tokens35 = (int)Math.Ceiling(bytes / 3.5);
            var ratio = (double)bytes / fullBytes;

            output.WriteLine($"| {k} tools | {bytes:N0} B | ~{tokens4:N0} | ~{tokens35:N0} | {ratio:P1} |");
        }
    }
}
