using EtabsMcp.Application.Security;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// G3 golden model: a two-story stacked cantilever column (fixed base, two
/// lateral point loads at different heights under one load pattern), built
/// entirely through the MCP creation-tool chain rather than the raw ETABS
/// API. This is deliberately separate from <see cref="McpStdioIntegrationTests"/>
/// so a large, frequently-touched file is not put at risk; the two small
/// private helpers below are intentionally duplicated from that file rather
/// than shared, since both are test-only and neither is part of the
/// production contract. See docs/wiki/golden-models.md for the derivation.
/// </summary>
[Collection("ETABS Live")]
public sealed class McpG3StackedCantileverIntegrationTests
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task Official_client_builds_analyzes_and_verifies_G3_through_MCP()
    {
        const double storyHeight = 3.0; // m, each of two stories
        const double side = 0.2; // m
        const double elasticModulus = 30_000_000.0; // kN/m2
        const double loadMid = 8.0; // kN, applied at mid-height (top of story 1), global X
        const double loadTop = 5.0; // kN, applied at roof (top of story 2), global X
        var inertia = Math.Pow(side, 4) / 12.0;
        var ei = elasticModulus * inertia;
        var expectedBaseShear = loadMid + loadTop;
        var expectedBaseMoment = loadMid * storyHeight + loadTop * (2 * storyHeight);
        // Cantilever superposition: deflection at x from a point load P at a<=x is P*a^2*(3x-a)/(6EI).
        var roofFromMid = loadMid * Math.Pow(storyHeight, 2) * (3 * (2 * storyHeight) - storyHeight) / (6 * ei);
        var roofFromTop = loadTop * Math.Pow(2 * storyHeight, 3) / (3 * ei);
        var expectedRoofDisplacement = roofFromMid + roofFromTop;

        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-g3-{Guid.NewGuid():N}");
        var modelPath = Path.Combine(dataRoot, "models", "G3.edb");
        var processCount = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "ETABS MCP G3 acceptance", Command = "dotnet", Arguments = [serverAssembly], WorkingDirectory = Path.GetDirectoryName(serverAssembly),
            EnvironmentVariables = new Dictionary<string, string?> { ["EtabsMcp__DataRoot"] = dataRoot, ["EtabsMcp__Mode"] = "EditWithConfirmation" }
        });
        await using var client = await McpClient.CreateAsync(transport);

        async Task<JsonDocument> Call(string tool, Dictionary<string, object?>? args = null)
        {
            var result = await client.CallToolAsync(tool, args ?? new Dictionary<string, object?>());
            var json = ParseStructured(result);
            if (result.IsError == true)
                throw new InvalidOperationException(json.RootElement.GetRawText());
            return json;
        }

        using (await Call("start_etabs")) { }
        using (await Call("create_model", new() { ["units"] = "kN-m-C" })) { }
        using (await Call("add_grid_system", new() { ["name"] = "G3_GRID" })) { }
        using (await Call("add_stories", new() { ["names"] = new[] { "G3_STORY1", "G3_STORY2" }, ["heightsMeters"] = new[] { storyHeight, storyHeight } })) { }
        using (await Call("add_material", new() { ["name"] = "G3_CONCRETE", ["type"] = "Concrete", ["elasticModulusKnPerM2"] = elasticModulus, ["poissonRatio"] = 0.2, ["thermalCoefficientPerC"] = 1e-5 })) { }
        using (await Call("add_frame_section", new() { ["name"] = "G3_200X200", ["material"] = "G3_CONCRETE", ["depthMeters"] = side, ["widthMeters"] = side })) { }

        string basePoint, midPoint, topPoint;
        using (var json = await Call("add_point", new() { ["name"] = "G3_BASE", ["xMeters"] = 0, ["yMeters"] = 0, ["zMeters"] = 0 })) basePoint = json.RootElement.GetProperty("name").GetString()!;
        using (var json = await Call("add_point", new() { ["name"] = "G3_MID", ["xMeters"] = 0, ["yMeters"] = 0, ["zMeters"] = storyHeight })) midPoint = json.RootElement.GetProperty("name").GetString()!;
        using (var json = await Call("add_point", new() { ["name"] = "G3_TOP", ["xMeters"] = 0, ["yMeters"] = 0, ["zMeters"] = 2 * storyHeight })) topPoint = json.RootElement.GetProperty("name").GetString()!;
        using (await Call("add_frame", new() { ["name"] = "G3_COL1", ["startPoint"] = basePoint, ["endPoint"] = midPoint, ["section"] = "G3_200X200" })) { }
        using (await Call("add_frame", new() { ["name"] = "G3_COL2", ["startPoint"] = midPoint, ["endPoint"] = topPoint, ["section"] = "G3_200X200" })) { }
        using (await Call("assign_restraint", new() { ["pointName"] = basePoint, ["degreesOfFreedom"] = new[] { true, true, true, true, true, true } })) { }
        using (await Call("add_load_pattern", new() { ["name"] = "LAT", ["type"] = "Other", ["selfWeightMultiplier"] = 0 })) { }
        using (await Call("add_load_case", new() { ["name"] = "LAT_CASE", ["loadPattern"] = "LAT", ["scaleFactor"] = 1d })) { }
        using (await Call("add_load_combo", new() { ["name"] = "LAT_COMBO", ["type"] = 0, ["cases"] = new[] { "LAT_CASE" }, ["scaleFactors"] = new[] { 1d } })) { }
        using (await Call("set_mass_source", new() { ["elementMass"] = true, ["additionalMass"] = true, ["loadPatterns"] = true, ["patterns"] = new[] { "LAT" }, ["multipliers"] = new[] { 1d } })) { }
        using (await Call("assign_load", new() { ["objectType"] = "point", ["objectName"] = midPoint, ["pattern"] = "LAT", ["forceMomentVector"] = new[] { loadMid, 0, 0, 0, 0, 0 }, ["replace"] = true })) { }
        using (await Call("assign_load", new() { ["objectType"] = "point", ["objectName"] = topPoint, ["pattern"] = "LAT", ["forceMomentVector"] = new[] { loadTop, 0, 0, 0, 0, 0 }, ["replace"] = true })) { }
        using (await Call("save_model_as", new() { ["path"] = modelPath })) { }

        string jobId;
        using (var runJson = await Call("run_analysis")) jobId = runJson.RootElement.GetProperty("job_id").GetString()!;
        string state = "running";
        string? analysisError = null;
        for (var attempt = 0; attempt < 240 && state == "running"; attempt++)
        {
            using var status = await Call("get_analysis_status", new() { ["jobId"] = jobId });
            var data = status.RootElement;
            state = data.GetProperty("state").GetString()!;
            if (data.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String)
                analysisError = errorElement.GetString();
            if (state == "running") await Task.Delay(250);
        }
        Assert.True(state == "succeeded", $"Analysis job '{jobId}' ended in state '{state}'. ETABS error detail: {analysisError ?? "<none reported>"}");

        using (var reactions = await Call("get_base_reactions", new() { ["cases"] = new[] { "LAT" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            var item = reactions.RootElement.GetProperty("items")[0];
            Assert.InRange(Math.Abs(Math.Abs(item.GetProperty("fx").GetProperty("value").GetDouble()) - expectedBaseShear) / expectedBaseShear, 0, 0.001);
            Assert.InRange(Math.Abs(Math.Abs(item.GetProperty("my").GetProperty("value").GetDouble()) - expectedBaseMoment) / expectedBaseMoment, 0, 0.001);
        }
        using (var displacement = await Call("get_joint_displacements", new() { ["pointName"] = topPoint, ["cases"] = new[] { "LAT" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            var item = displacement.RootElement.GetProperty("items")[0];
            var actual = Math.Abs(item.GetProperty("u1").GetProperty("value").GetDouble());
            Assert.InRange(Math.Abs(actual - expectedRoofDisplacement) / expectedRoofDisplacement, 0, 0.01);
        }

        string confirmationToken;
        using (var prep = await Call("prepare_close_etabs", new() { ["save"] = false })) confirmationToken = prep.RootElement.GetProperty("confirmation_token").GetString()!;
        var approvalDir = Path.Combine(dataRoot, "approvals");
        var pendingPath = Assert.Single(Directory.GetFiles(approvalDir, "*.pending.json"));
        var challenge = JsonSerializer.Deserialize<HumanApprovalChallenge>(
            await File.ReadAllTextAsync(pendingPath),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!;
        LocalFileHumanApprovalGate.WriteLocalHumanApproval(approvalDir, confirmationToken, challenge, "g3-test-operator");
        using (await Call("close_etabs", new() { ["save"] = false, ["confirmationToken"] = confirmationToken })) { }
        await WaitForProcessCountAsync(processCount);
        Assert.Contains((await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"))), line => line.Contains("save_model_as"));
        if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
    }

    /// <summary>
    /// Reads the direct business JSON payload out of the result's text content. The tools deliberately
    /// do not advertise an <c>outputSchema</c> (Claude Code rejects a boolean <c>properties.data</c>
    /// subschema during <c>tools/list</c>), so the payload arrives as serialized JSON text rather
    /// than as structured content.
    /// </summary>
    private static JsonDocument ParseStructured(CallToolResult result)
    {
        Assert.Single(result.Content);
        return JsonDocument.Parse(Assert.IsType<TextContentBlock>(result.Content[0]).Text);
    }

    private static async Task WaitForProcessCountAsync(int expected)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (System.Diagnostics.Process.GetProcessesByName("ETABS").Length == expected)
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Equal(expected, System.Diagnostics.Process.GetProcessesByName("ETABS").Length);
    }
}
