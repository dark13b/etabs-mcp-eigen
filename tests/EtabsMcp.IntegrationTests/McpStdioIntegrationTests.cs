using EtabsMcp.Server.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EtabsMcp.IntegrationTests;

[Collection("ETABS Live")]
public sealed class McpStdioIntegrationTests
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task Official_client_analyzes_shell_result_surfaces_through_MCP()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-shell-{Guid.NewGuid():N}");
        var modelPath = Path.Combine(dataRoot, "models", "shell-results.edb");
        var baseline = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "ETABS MCP shell result-surface smoke", Command = "dotnet", Arguments = [serverAssembly], WorkingDirectory = Path.GetDirectoryName(serverAssembly),
            EnvironmentVariables = new Dictionary<string, string?> { ["EtabsMcp__DataRoot"] = dataRoot, ["EtabsMcp__Mode"] = "EditWithConfirmation" }
        });
        Exception? primaryFailure = null;
        try
        {
        await using (var client = await McpClient.CreateAsync(transport))
        {
        async Task<JsonDocument> Call(string tool, Dictionary<string, object?>? args = null)
        {
            var result = await client.CallToolAsync(tool, args ?? new Dictionary<string, object?>());
            var json = ParseStructured(result);
            if (result.IsError == true)
                throw new InvalidOperationException(json.RootElement.GetRawText());
            return json;
        }

        var lifecycleAttempted = false;
        var closed = false;
        try
        {
        lifecycleAttempted = true;
        using (await Call("start_etabs")) { }
        using (await Call("create_model", new() { ["units"] = "kN-m-C" })) { }
        using (await Call("add_material", new() { ["name"] = "SHELL_CONCRETE", ["type"] = "Concrete", ["elasticModulusKnPerM2"] = 30_000_000d, ["poissonRatio"] = 0.2d, ["thermalCoefficientPerC"] = 1e-5d })) { }
        using (await Call("add_load_pattern", new() { ["name"] = "SHELL_DEAD", ["type"] = "Dead", ["selfWeightMultiplier"] = 0d })) { }
        using (await Call("add_slab_section", new() { ["name"] = "SHELL_SLAB", ["material"] = "SHELL_CONCRETE", ["thicknessMeters"] = 0.15d, ["shellType"] = "ShellThin" })) { }
        using (await Call("add_wall_section", new() { ["name"] = "SHELL_WALL", ["material"] = "SHELL_CONCRETE", ["thicknessMeters"] = 0.2d, ["shellType"] = "ShellThin" })) { }
        foreach (var point in new[] { ("SA1", 0d, 0d), ("SA2", 2d, 0d), ("SA3", 2d, 2d), ("SA4", 0d, 2d) }) using (await Call("add_point", new() { ["name"] = point.Item1, ["xMeters"] = point.Item2, ["yMeters"] = point.Item3, ["zMeters"] = 0d })) { }
        foreach (var point in new[] { ("SW3", 2d, 3d), ("SW4", 0d, 3d) }) using (await Call("add_point", new() { ["name"] = point.Item1, ["xMeters"] = point.Item2, ["yMeters"] = 0d, ["zMeters"] = point.Item3 })) { }
        using (await Call("add_area", new() { ["name"] = "SHELL_AREA", ["pointNames"] = new[] { "SA1", "SA2", "SA3", "SA4" }, ["property"] = "SHELL_SLAB" })) { }
        using (await Call("add_area", new() { ["name"] = "SHELL_WALL_AREA", ["pointNames"] = new[] { "SA1", "SA2", "SW3", "SW4" }, ["property"] = "SHELL_WALL" })) { }
        using (await Call("add_diaphragm", new() { ["name"] = "D_SHELL", ["semiRigid"] = true })) { }
        using (await Call("add_pier_label", new() { ["name"] = "SHELL_P1" })) { }
        using (await Call("add_spandrel_label", new() { ["name"] = "SHELL_S1", ["isMultiStory"] = true })) { }
        using (await Call("assign_diaphragm", new() { ["areaName"] = "SHELL_AREA", ["diaphragmName"] = "D_SHELL" })) { }
        using (await Call("assign_pier_label", new() { ["areaName"] = "SHELL_WALL_AREA", ["pierName"] = "SHELL_P1" })) { }
        using (await Call("assign_spandrel_label", new() { ["areaName"] = "SHELL_WALL_AREA", ["spandrelName"] = "SHELL_S1" })) { }
        using (await Call("assign_load", new() { ["objectType"] = "area", ["objectName"] = "SHELL_AREA", ["pattern"] = "SHELL_DEAD", ["forceMomentVector"] = new[] { 2.5d }, ["replace"] = true })) { }
        using (await Call("add_load_case", new() { ["name"] = "SHELL_DEAD", ["loadPattern"] = "SHELL_DEAD", ["scaleFactor"] = 1d })) { }
        foreach (var pointName in new[] { "SA1", "SA2" })
        {
            using (await Call("assign_restraint", new() { ["pointName"] = pointName, ["degreesOfFreedom"] = new[] { true, true, true, true, true, true } })) { }
        }
        using (var slabs = await Call("list_slab_sections")) Assert.Contains(slabs.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()), name => name == "SHELL_SLAB");
        using (var walls = await Call("list_wall_sections")) Assert.Contains(walls.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()), name => name == "SHELL_WALL");
        using (var areas = await Call("list_areas")) Assert.Contains(areas.RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()), name => name == "SHELL_AREA");
        using (var diaphragms = await Call("list_diaphragms"))
        {
            var item = diaphragms.RootElement.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "D_SHELL");
            Assert.True(item.GetProperty("is_semi_rigid").GetBoolean());
        }
        using (var spandrels = await Call("list_spandrel_labels"))
        {
            var item = spandrels.RootElement.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "SHELL_S1");
            Assert.Equal("MultiStory", item.GetProperty("type").GetString());
        }
        using (var loads = await Call("list_load_assignments"))
        {
            var item = loads.RootElement.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("object_name").GetString() == "SHELL_AREA" && item.GetProperty("pattern").GetString() == "SHELL_DEAD");
            Assert.Equal("UniformForce", item.GetProperty("load_type").GetString());
            Assert.Equal(2.5d, item.GetProperty("components").GetProperty("value").GetProperty("value").GetDouble());
            Assert.Equal("kN/m2", item.GetProperty("components").GetProperty("value").GetProperty("unit").GetString());
        }
        using (var details = await Call("get_object_details", new() { ["objectType"] = "area", ["name"] = "SHELL_AREA" }))
        {
            var data = details.RootElement;
            Assert.Equal("D_SHELL", data.GetProperty("diaphragm").GetString());
        }
        using (var details = await Call("get_object_details", new() { ["objectType"] = "area", ["name"] = "SHELL_WALL_AREA" }))
        {
            var data = details.RootElement;
            Assert.Equal("SHELL_P1", data.GetProperty("pier_label").GetString()); Assert.Equal("SHELL_S1", data.GetProperty("spandrel_label").GetString());
        }
        using (await Call("save_model_as", new() { ["path"] = modelPath })) { }
        string jobId;
        using (var run = await Call("run_analysis")) jobId = run.RootElement.GetProperty("job_id").GetString()!;
        string state = "running";
        for (var attempt = 0; attempt < 240 && state == "running"; attempt++)
        {
            using var status = await Call("get_analysis_status", new() { ["jobId"] = jobId });
            state = status.RootElement.GetProperty("state").GetString()!;
            if (state == "running") await Task.Delay(250);
        }
        Assert.Equal("succeeded", state);

        static void AssertCanonicalRows(JsonDocument result, string[] expectedUnits)
        {
            var items = result.RootElement.GetProperty("items").EnumerateArray().ToArray();
            Assert.NotEmpty(items);
            var actualUnits = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item.TryGetProperty("step_number", out var stepNumber)) Assert.True(double.IsFinite(stepNumber.GetDouble()));
                foreach (var value in item.EnumerateObject().Select(property => property.Value)
                             .Where(value => value.ValueKind == JsonValueKind.Object && value.TryGetProperty("value", out _) && value.TryGetProperty("unit", out _)))
                {
                    Assert.True(double.IsFinite(value.GetProperty("value").GetDouble()));
                    actualUnits.Add(value.GetProperty("unit").GetString()!);
                }
            }
            Assert.Equal(expectedUnits.OrderBy(unit => unit), actualUnits.OrderBy(unit => unit));
        }

        using (var areaForces = await Call("get_area_forces", new() { ["areaName"] = "SHELL_AREA", ["cases"] = new[] { "SHELL_DEAD" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            Assert.All(areaForces.RootElement.GetProperty("items").EnumerateArray(), item => Assert.Equal("SHELL_DEAD", item.GetProperty("case").GetString()));
            AssertCanonicalRows(areaForces, ["deg", "kN/m", "kN-m/m"]);
        }
        using (var shellStresses = await Call("get_shell_stresses", new() { ["areaName"] = "SHELL_AREA", ["cases"] = new[] { "SHELL_DEAD" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            Assert.All(shellStresses.RootElement.GetProperty("items").EnumerateArray(), item => Assert.Equal("SHELL_DEAD", item.GetProperty("case").GetString()));
            AssertCanonicalRows(shellStresses, ["deg", "kN/m2"]);
        }
        using (var pierForces = await Call("get_pier_forces", new() { ["labelName"] = "SHELL_P1", ["cases"] = new[] { "SHELL_DEAD" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            Assert.All(pierForces.RootElement.GetProperty("items").EnumerateArray(), item => Assert.Equal("SHELL_P1", item.GetProperty("label").GetString()));
            AssertCanonicalRows(pierForces, ["kN", "kN-m"]);
        }
        using (var spandrelForces = await Call("get_spandrel_forces", new() { ["labelName"] = "SHELL_S1", ["cases"] = new[] { "SHELL_DEAD" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            Assert.All(spandrelForces.RootElement.GetProperty("items").EnumerateArray(), item => Assert.Equal("SHELL_S1", item.GetProperty("label").GetString()));
            AssertCanonicalRows(spandrelForces, ["kN", "kN-m"]);
        }
        await CloseEtabsWithPreparedConfirmationAsync(Call);
        closed = true;
        await WaitForProcessCountAsync(baseline);
        }
        catch (Exception exception)
        {
            primaryFailure = exception;
            throw;
        }
        finally
        {
            if (lifecycleAttempted && !closed)
            {
                try
                {
                    await CloseEtabsWithPreparedConfirmationAsync(Call);
                    closed = true;
                }
                catch when (primaryFailure is not null)
                {
                    // Preserve the failing assertion or MCP response that triggered cleanup.
                }
            }

            try
            {
                await WaitForProcessCountAsync(baseline);
            }
            catch when (primaryFailure is not null)
            {
                // Do not mask the primary test failure with a shutdown timeout.
            }
        }
        }
        }
        catch (Exception exception)
        {
            primaryFailure ??= exception;
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
            }
            catch when (primaryFailure is not null)
            {
                // Preserve the original failure when best-effort test-artifact cleanup also fails.
            }
        }
    }

    [Fact]
    public async Task Official_client_initializes_stdio_server_and_discovers_lifecycle_tools()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-stdio-{Guid.NewGuid():N}");
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ETABS MCP integration test",
                Command = "dotnet",
                Arguments = [serverAssembly],
                WorkingDirectory = Path.GetDirectoryName(serverAssembly),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["EtabsMcp__DataRoot"] = dataRoot,
                    ["EtabsMcp__Mode"] = "InspectOnly"
                }
            });

            await using (var client = await McpClient.CreateAsync(transport))
            {
                var tools = await client.ListToolsAsync();

                Assert.Equal(
                    [
                        "add_area",
                        "add_diaphragm",
                        "add_frame",
                        "add_frame_section",
                        "add_grid_system",
                        "add_load_case",
                        "add_load_combo",
                        "add_load_pattern",
                        "add_material",
                        "add_pier_label",
                        "add_point",
                        "add_slab_section",
                        "add_spandrel_label",
                        "add_stories",
                        "add_wall_section",
                        "apply_change_set",
                        "assign_diaphragm",
                        "assign_load",
                        "assign_pier_label",
                        "assign_restraint",
                        "assign_spandrel_label",
                        "attach_to_etabs",
                        "cancel_analysis",
                        "close_etabs",
                        "create_model",
                        "create_model_batch",
                        "disconnect",
                        "get_analysis_status",
                        "get_area_forces",
                        "get_base_reactions",
                        "get_concrete_beam_design_summary",
                        "get_concrete_column_design_summary",
                        "get_design_preferences",
                        "get_design_status",
                        "get_etabs_status",
                        "get_file_info",
                        "get_frame_forces",
                        "get_joint_displacements",
                        "get_joint_reactions",
                        "get_mass_source",
                        "get_modal_participation",
                        "get_model_summary",
                        "get_object_details",
                        "get_pier_forces",
                        "get_result_page",
                        "get_session_info",
                        "get_shell_stresses",
                        "get_spandrel_forces",
                        "get_steel_design_summary",
                        "get_story_drifts",
                        "get_units",
                        "list_areas",
                        "list_auto_lateral_definitions",
                        "list_diaphragms",
                        "list_frame_sections",
                        "list_frames",
                        "list_grid_systems",
                        "list_groups",
                        "list_link_properties",
                        "list_links",
                        "list_load_assignments",
                        "list_load_cases",
                        "list_load_combos",
                        "list_load_patterns",
                        "list_materials",
                        "list_pier_labels",
                        "list_points",
                        "list_restraints",
                        "list_slab_sections",
                        "list_spandrel_labels",
                        "list_stories",
                        "list_wall_sections",
                        "open_model",
                        "prepare_close_etabs",
                        "preview_change_set",
                        "restore_backup",
                        "run_analysis",
                        "run_design",
                        "save_model_as",
                        "set_mass_source",
                        "start_etabs",
                        "validate_model"
                    ],
                    tools.Select(tool => tool.Name).OrderBy(name => name));

                var result = await client.CallToolAsync(
                    "get_session_info",
                    new Dictionary<string, object?>(),
                    progress: null,
                    options: null,
                    CancellationToken.None);

                Assert.False(result.IsError);
                using var structured = ParseStructured(result);

                Assert.Equal("r0", structured.RootElement.GetProperty("model_revision").GetString());
                Assert.False(structured.RootElement.TryGetProperty("success", out _));
                Assert.False(structured.RootElement.TryGetProperty("schema_version", out _));
                Assert.False(structured.RootElement.TryGetProperty("meta", out _));
                var metadata = Assert.IsType<JsonObject>(result.Meta?["com.github.dark13b/etabs-mcp"]);
                Assert.Equal("kN-m-C", metadata["units_system"]!.GetValue<string>());
                Assert.IsType<JsonArray>(metadata["warnings"]);

                var processCount = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
                var refusedStart = await client.CallToolAsync(
                    "start_etabs",
                    new Dictionary<string, object?>(),
                    progress: null,
                    options: null,
                    CancellationToken.None);
                Assert.True(refusedStart.IsError);
                using var refused = ParseStructured(refusedStart);

                Assert.Equal(
                    "MODE_FORBIDS_OPERATION",
                    refused.RootElement.GetProperty("code").GetString());
                Assert.Equal(processCount, System.Diagnostics.Process.GetProcessesByName("ETABS").Length);
            }

            var auditLines = await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"));
            Assert.Equal(2, auditLines.Length);
            using var successAudit = JsonDocument.Parse(auditLines[0]);
            Assert.Equal("get_session_info", successAudit.RootElement.GetProperty("operation").GetString());

            Assert.Equal("r0", successAudit.RootElement.GetProperty("model_revision").GetString());
            using var refusalAudit = JsonDocument.Parse(auditLines[1]);
            Assert.Equal("start_etabs", refusalAudit.RootElement.GetProperty("operation").GetString());

            Assert.Equal("MODE_FORBIDS_OPERATION", refusalAudit.RootElement.GetProperty("error_code").GetString());
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, true);
            }
        }
    }

    [Fact]
    public async Task Official_client_accepts_legacy_protocol_revision_over_stdio()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-legacy-{Guid.NewGuid():N}");
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ETABS MCP legacy-protocol integration test",
                Command = "dotnet",
                Arguments = [serverAssembly],
                WorkingDirectory = Path.GetDirectoryName(serverAssembly),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["EtabsMcp__DataRoot"] = dataRoot,
                    ["EtabsMcp__Mode"] = "InspectOnly"
                }
            });

            await using var client = await McpClient.CreateAsync(
                transport,
                new McpClientOptions { ProtocolVersion = "2025-11-25" });

            var tools = await client.ListToolsAsync();
            Assert.Contains("get_session_info", tools.Select(tool => tool.Name));

            var result = await client.CallToolAsync("get_session_info", new Dictionary<string, object?>());
            Assert.False(result.IsError);
            using var payload = ParseStructured(result);
            Assert.True(payload.RootElement.TryGetProperty("state", out _));
            var metadata = Assert.IsType<JsonObject>(result.Meta?["com.github.dark13b/etabs-mcp"]);
            Assert.Equal("kN-m-C", metadata["units_system"]!.GetValue<string>());
            Assert.IsType<JsonArray>(metadata["warnings"]);
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, true);
            }
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task Official_client_completes_server_owned_start_status_close_lifecycle()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-lifecycle-{Guid.NewGuid():N}");
        var processCountBefore = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var started = false;
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ETABS MCP lifecycle acceptance",
                Command = "dotnet",
                Arguments = [serverAssembly],
                WorkingDirectory = Path.GetDirectoryName(serverAssembly),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["EtabsMcp__DataRoot"] = dataRoot,
                    ["EtabsMcp__Mode"] = "Analysis"
                }
            });

            await using var client = await McpClient.CreateAsync(transport);
            try
            {
                var start = await client.CallToolAsync("start_etabs", new Dictionary<string, object?>());
                using (var startJson = ParseStructured(start))
                {

                    Assert.StartsWith("22.", startJson.RootElement.GetProperty("version").GetString());
                }

                started = true;
                Assert.True(System.Diagnostics.Process.GetProcessesByName("ETABS").Length >= processCountBefore + 1);

                var status = await client.CallToolAsync("get_etabs_status", new Dictionary<string, object?>());
                using (var statusJson = ParseStructured(status))
                {

                    Assert.True(statusJson.RootElement.GetProperty("connected").GetBoolean());
                }

                var close = await client.CallToolAsync(
                    "close_etabs",
                    new Dictionary<string, object?> { ["save"] = false });
                using (var closeJson = ParseStructured(close))
                {

                }

                started = false;
                await WaitForProcessCountAsync(processCountBefore);
            }
            finally
            {
                if (started)
                {
                    await client.CallToolAsync(
                        "close_etabs",
                        new Dictionary<string, object?> { ["save"] = false });
                    await WaitForProcessCountAsync(processCountBefore);
                }
            }

            var auditLines = await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"));
            Assert.Equal(3, auditLines.Length);
            Assert.Equal(
                ["start_etabs", "get_etabs_status", "close_etabs"],
                auditLines.Select(line =>
                {
                    using var record = JsonDocument.Parse(line);
                    return record.RootElement.GetProperty("operation").GetString();
                }));
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, true);
            }
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task Official_client_builds_analyzes_and_verifies_G1_through_MCP()
    {
        const double length = 3, side = 0.2, elasticModulus = 30_000_000, tipLoad = 10;
        var expectedDisplacement = tipLoad * Math.Pow(length, 3) / (3 * elasticModulus * (Math.Pow(side, 4) / 12));
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-g1-{Guid.NewGuid():N}");
        var modelPath = Path.Combine(dataRoot, "models", "G1.edb");
        var processCount = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "ETABS MCP G1 acceptance", Command = "dotnet", Arguments = [serverAssembly], WorkingDirectory = Path.GetDirectoryName(serverAssembly),
            EnvironmentVariables = new Dictionary<string, string?> { ["EtabsMcp__DataRoot"] = dataRoot, ["EtabsMcp__Mode"] = "EditWithConfirmation" }
        });
        await using var client = await McpClient.CreateAsync(transport);

        async Task<JsonDocument> Call(string tool, Dictionary<string, object?>? args = null)
        {
            var result = await client.CallToolAsync(tool, args ?? new Dictionary<string, object?>());
            var json = ParseStructured(result);

            return json;
        }

        var started = false;
        try
        {
            using (await Call("start_etabs")) { }
            started = true;
        using (await Call("create_model", new() { ["units"] = "kN-m-C" })) { }
        using (await Call("add_grid_system", new() { ["name"] = "G1_GRID" })) { }
        using (await Call("add_stories", new() { ["names"] = new[] { "G1_STORY" }, ["heightsMeters"] = new[] { length } })) { }
        using (await Call("add_material", new() { ["name"] = "G1_CONCRETE", ["type"] = "Concrete", ["elasticModulusKnPerM2"] = elasticModulus, ["poissonRatio"] = 0.2, ["thermalCoefficientPerC"] = 1e-5 })) { }
        using (await Call("add_frame_section", new() { ["name"] = "G1_200X200", ["material"] = "G1_CONCRETE", ["depthMeters"] = side, ["widthMeters"] = side })) { }
        using (await Call("add_frame_section", new() { ["name"] = "G1_200X200_ALT", ["material"] = "G1_CONCRETE", ["depthMeters"] = side, ["widthMeters"] = side })) { }
        string basePoint, tipPoint, spareStart, spareEnd;
        using (var json = await Call("add_point", new() { ["name"] = "G1_BASE", ["xMeters"] = 0, ["yMeters"] = 0, ["zMeters"] = 0 })) basePoint = json.RootElement.GetProperty("name").GetString()!;
        using (var json = await Call("add_point", new() { ["name"] = "G1_TIP", ["xMeters"] = 0, ["yMeters"] = 0, ["zMeters"] = length })) tipPoint = json.RootElement.GetProperty("name").GetString()!;
        using (var json = await Call("add_point", new() { ["name"] = "G1_SPARE_I", ["xMeters"] = 1, ["yMeters"] = 0, ["zMeters"] = 0 })) spareStart = json.RootElement.GetProperty("name").GetString()!;
        using (var json = await Call("add_point", new() { ["name"] = "G1_SPARE_J", ["xMeters"] = 1, ["yMeters"] = 0, ["zMeters"] = 1 })) spareEnd = json.RootElement.GetProperty("name").GetString()!;
        using (await Call("add_frame", new() { ["name"] = "G1_COLUMN", ["startPoint"] = basePoint, ["endPoint"] = tipPoint, ["section"] = "G1_200X200" })) { }
        using (await Call("add_frame", new() { ["name"] = "G1_SPARE", ["startPoint"] = spareStart, ["endPoint"] = spareEnd, ["section"] = "G1_200X200" })) { }
        using (await Call("assign_restraint", new() { ["pointName"] = basePoint, ["degreesOfFreedom"] = new[] { true, true, true, true, true, true } })) { }
        using (await Call("add_load_pattern", new() { ["name"] = "TIP", ["type"] = "Other", ["selfWeightMultiplier"] = 0 })) { }
        using (await Call("add_load_case", new() { ["name"] = "TIP_CASE", ["loadPattern"] = "TIP", ["scaleFactor"] = 1d })) { }
        using (await Call("add_load_combo", new() { ["name"] = "TIP_COMBO", ["type"] = 0, ["cases"] = new[] { "TIP_CASE" }, ["scaleFactors"] = new[] { 1d } })) { }
        using (await Call("set_mass_source", new() { ["elementMass"] = true, ["additionalMass"] = true, ["loadPatterns"] = true, ["patterns"] = new[] { "TIP" }, ["multipliers"] = new[] { 1d } })) { }
        using (await Call("assign_load", new() { ["objectType"] = "point", ["objectName"] = tipPoint, ["pattern"] = "TIP", ["forceMomentVector"] = new[] { tipLoad, 0, 0, 0, 0, 0 }, ["replace"] = true })) { }
        using (await Call("save_model_as", new() { ["path"] = modelPath })) { }
        string changeRevision;
        using (var info = await Call("get_session_info")) changeRevision = info.RootElement.GetProperty("model_revision").GetString()!;
        string confirmation;
        using (var preview = await Call("preview_change_set", new()
        {
            ["changeSetId"] = "g1-section-change", ["expectedModelRevision"] = changeRevision,
            ["operations"] = new[]
            {
                new Dictionary<string, object?> { ["type"] = "modify_frame_section_assignment", ["operation_id"] = "g1-op-1", ["object_name"] = "G1_COLUMN", ["section"] = "G1_200X200_ALT" },
                new Dictionary<string, object?> { ["type"] = "modify_restraint", ["operation_id"] = "g1-op-2", ["object_name"] = basePoint, ["degrees_of_freedom"] = new[] { true, true, true, true, true, true } },
                new Dictionary<string, object?> { ["type"] = "modify_frame_releases", ["operation_id"] = "g1-op-3", ["object_name"] = "G1_COLUMN", ["releases_start"] = new[] { false, false, false, false, false, false }, ["releases_end"] = new[] { false, false, false, false, false, false }, ["partial_fixity_start"] = new[] { 0d, 0d, 0d, 0d, 0d, 0d }, ["partial_fixity_end"] = new[] { 0d, 0d, 0d, 0d, 0d, 0d } },
                new Dictionary<string, object?> { ["type"] = "modify_frame_end_offsets", ["operation_id"] = "g1-op-4", ["object_name"] = "G1_COLUMN", ["automatic_end_offsets"] = false, ["end_offset_start_meters"] = 0d, ["end_offset_end_meters"] = 0d, ["rigid_zone_factor"] = 0d },
                new Dictionary<string, object?> { ["type"] = "modify_load_case", ["operation_id"] = "g1-op-5", ["object_name"] = "TIP_CASE", ["load_types"] = new[] { "Load" }, ["load_names"] = new[] { "TIP" }, ["load_scale_factors"] = new[] { 1d } },
                new Dictionary<string, object?> { ["type"] = "modify_load_combo", ["operation_id"] = "g1-op-6", ["object_name"] = "TIP_COMBO", ["combination_term_types"] = new[] { "LoadCase" }, ["combination_term_names"] = new[] { "TIP_CASE" }, ["combination_scale_factors"] = new[] { 1d } },
                new Dictionary<string, object?> { ["type"] = "delete_object", ["operation_id"] = "g1-op-7", ["object_name"] = "G1_SPARE", ["object_type"] = "frame" },
                new Dictionary<string, object?> { ["type"] = "rename_object", ["operation_id"] = "g1-op-8", ["object_name"] = "G1_COLUMN", ["object_type"] = "frame", ["new_name"] = "G1_COLUMN_FINAL" }
            }
        }))
        {
            Assert.Contains("destructive", preview.RootElement.GetProperty("warnings")[0].GetString()!, StringComparison.OrdinalIgnoreCase);
            confirmation = preview.RootElement.GetProperty("confirmation_token").GetString()!;
        }
        using (var applied = await Call("apply_change_set", new() { ["changeSetId"] = "g1-section-change", ["confirmationToken"] = confirmation }))
        {
            Assert.True(File.Exists(applied.RootElement.GetProperty("backup_path").GetString()));
            Assert.True(File.Exists(applied.RootElement.GetProperty("saved_path").GetString()));
        }
        string jobId;
        using (var runJson = await Call("run_analysis")) jobId = runJson.RootElement.GetProperty("job_id").GetString()!;
        string state = "running";
        for (var attempt = 0; attempt < 480 && state == "running"; attempt++)
        {
            using var status = await Call("get_analysis_status", new() { ["jobId"] = jobId });
            state = status.RootElement.GetProperty("state").GetString()!;
            if (state == "running") await Task.Delay(250);
        }
        Assert.Equal("succeeded", state);

        using (var reactions = await Call("get_base_reactions", new() { ["cases"] = new[] { "TIP" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            var item = reactions.RootElement.GetProperty("items")[0];
            Assert.InRange(Math.Abs(Math.Abs(item.GetProperty("fx").GetProperty("value").GetDouble()) - tipLoad) / tipLoad, 0, 0.001);
            Assert.InRange(Math.Abs(Math.Abs(item.GetProperty("my").GetProperty("value").GetDouble()) - tipLoad * length) / (tipLoad * length), 0, 0.001);
        }
        using (var displacement = await Call("get_joint_displacements", new() { ["pointName"] = tipPoint, ["cases"] = new[] { "TIP" }, ["detail"] = "full", ["limit"] = 100 }))
        {
            var item = displacement.RootElement.GetProperty("items")[0];
            var actual = Math.Abs(item.GetProperty("u1").GetProperty("value").GetDouble());
            Assert.InRange(Math.Abs(actual - expectedDisplacement) / expectedDisplacement, 0, 0.01);
        }
        await CloseEtabsWithPreparedConfirmationAsync(Call);
        started = false;
        await WaitForProcessCountAsync(processCount);
        Assert.Contains((await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"))), line => line.Contains("save_model_as"));
        }
        finally
        {
            if (started)
            {
                try
                {
                    await CloseEtabsWithPreparedConfirmationAsync(Call);
                    await WaitForProcessCountAsync(processCount);
                }
                catch
                {
                }
            }
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Official_client_runs_and_polls_analysis_without_fake_cancellation()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-analysis-{Guid.NewGuid():N}");
        var fixtureModel = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/artifacts/phase0/blank-model.EDB"));
        var processCountBefore = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var attached = false;
        var openedAnalysisFixture = false;
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ETABS MCP analysis acceptance",
                Command = "dotnet",
                Arguments = [serverAssembly],
                WorkingDirectory = Path.GetDirectoryName(serverAssembly),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["EtabsMcp__DataRoot"] = dataRoot,
                    ["EtabsMcp__Mode"] = "Analysis",
                    ["EtabsMcp__AllowlistedRoots__0"] = Path.GetDirectoryName(fixtureModel)
                }
            });

            await using var client = await McpClient.CreateAsync(transport);
            var attach = await client.CallToolAsync("attach_to_etabs", new Dictionary<string, object?>());
            string attachedModelPath = "<none reported by attach_to_etabs>";
            using (var attachJson = ParseStructured(attach))
            {

                var data = attachJson.RootElement;
                if (data.TryGetProperty("model_path", out var path) && !string.IsNullOrWhiteSpace(path.GetString()))
                {
                    attachedModelPath = path.GetString()!;
                }
            }

            // Self-isolation: the attach target is a shared, externally launched ETABS instance whose
            // currently open model this test does not control. Regardless of what was attached, load the
            // known blank baseline so downstream result assertions (notably get_base_reactions =>
            // NO_RESULTS) are deterministic and immune to contamination from another test's populated or
            // already-analyzed model. This unconditionally opens the fixture (previously it was opened
            // only when nothing was attached), so openedAnalysisFixture is always true and the audit
            // prefix below always includes "open_model".
            var openBaseline = await client.CallToolAsync("open_model", new Dictionary<string, object?> { ["path"] = fixtureModel });
            using (var openJson = ParseStructured(openBaseline))
            {

            }
            openedAnalysisFixture = true;
            attached = true;

            var validation = await client.CallToolAsync("validate_model", new Dictionary<string, object?>());
            string selectedCase;
            string modalCase;
            using (var validationJson = ParseStructured(validation))
            {

                var selectedCases = validationJson.RootElement.GetProperty("selected_cases").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray();
                Assert.NotEmpty(selectedCases);
                selectedCase = selectedCases.FirstOrDefault(name => name.Equals("DEAD", StringComparison.OrdinalIgnoreCase)) ?? selectedCases[0];
                modalCase = selectedCases.FirstOrDefault(name => name.Contains("MODAL", StringComparison.OrdinalIgnoreCase)) ?? selectedCases[0];
            }

            var run = await client.CallToolAsync("run_analysis", new Dictionary<string, object?>());
            string jobId;
            using (var runJson = ParseStructured(run))
            {

                jobId = runJson.RootElement.GetProperty("job_id").GetString()!;
                Assert.Equal("running", runJson.RootElement.GetProperty("state").GetString());
            }

            var cancel = await client.CallToolAsync("cancel_analysis", new Dictionary<string, object?> { ["jobId"] = jobId });
            using (var cancelJson = ParseStructured(cancel))
            {

                Assert.False(cancelJson.RootElement.GetProperty("cancellation_supported").GetBoolean());
                Assert.False(cancelJson.RootElement.GetProperty("cancelled").GetBoolean());
            }

            string? terminalState = null;
            string finalStatusPayload = "<no get_analysis_status response was captured>";
            for (var attempt = 0; attempt < 240 && terminalState is null; attempt++)
            {
                var status = await client.CallToolAsync("get_analysis_status", new Dictionary<string, object?> { ["jobId"] = jobId });
                using var statusJson = ParseStructured(status);

                finalStatusPayload = statusJson.RootElement.GetRawText();
                var state = statusJson.RootElement.GetProperty("state").GetString();
                if (state is "succeeded" or "failed") terminalState = state;
                else await Task.Delay(250);
            }

            // Semantically identical to Assert.Equal("succeeded", terminalState): the test still
            // fails unless the terminal status is exactly "succeeded". Only the failure message is
            // enriched, so a non-succeeded outcome yields one evidence-rich report (complete final
            // get_analysis_status payload plus the named fields) instead of a bare string diff.
            Assert.True(
                terminalState == "succeeded",
                BuildAnalysisStatusFailureDiagnostic(terminalState, finalStatusPayload));

            var baseReactions = await client.CallToolAsync(
                "get_base_reactions",
                new Dictionary<string, object?> { ["cases"] = new[] { selectedCase }, ["limit"] = 100 });
            using (var reactionsJson = ParseStructured(baseReactions))
            {
                // This assertion assumes the attached instance holds the blank baseline model, so a
                // freshly analyzed (load-free) model yields NO_RESULTS for base reactions. If the test
                // instead attached to a populated/analyzed model left by another test, reactions come
                // back successfully and this fails. The message below records exactly which model was
                // attached so a failure proves contamination rather than leaving us guessing. Purely
                // diagnostic: the pass/fail decision (success must be false, code must be NO_RESULTS)
                // is unchanged.
                var reactionsSuccess = !reactionsJson.RootElement.TryGetProperty("code", out _);
                var contaminationEvidence =
                    $"Expected get_base_reactions('{selectedCase}') to return NO_RESULTS on the blank baseline model, " +
                    $"but success={reactionsSuccess}. This indicates the test attached to a non-blank model.{Environment.NewLine}" +
                    $"  attached model_path: {attachedModelPath}{Environment.NewLine}" +
                    $"  opened blank fixture this run (openedAnalysisFixture): {openedAnalysisFixture}{Environment.NewLine}" +
                    $"  complete get_base_reactions payload: {reactionsJson.RootElement.GetRawText()}";
                Assert.False(reactionsSuccess, contaminationEvidence);
                Assert.Equal("NO_RESULTS", reactionsJson.RootElement.GetProperty("code").GetString());
            }

            var points = await client.CallToolAsync("list_points", new Dictionary<string, object?> { ["limit"] = 1 });
            string pointName;
            using (var pointsJson = ParseStructured(points))
            {
                var pointItems = pointsJson.RootElement.GetProperty("items").EnumerateArray().ToArray();
                pointName = pointItems.Length == 0 ? "__missing__" : pointItems[0].GetProperty("name").GetString()!;
            }
            var displacements = await client.CallToolAsync(
                "get_joint_displacements",
                new Dictionary<string, object?> { ["pointName"] = pointName, ["cases"] = new[] { selectedCase }, ["limit"] = 100 });
            using (var displacementsJson = ParseStructured(displacements))
            {
                if (!displacementsJson.RootElement.TryGetProperty("code", out _))
                {
                    var displacement = Assert.Single(displacementsJson.RootElement.GetProperty("items").EnumerateArray().Take(1));
                    Assert.Equal(selectedCase, displacement.GetProperty("case").GetString());
                    Assert.Equal("m", displacement.GetProperty("u1").GetProperty("unit").GetString());
                    Assert.Equal("rad", displacement.GetProperty("r1").GetProperty("unit").GetString());
                }
                else
                {
                    Assert.Equal("NO_RESULTS", displacementsJson.RootElement.GetProperty("code").GetString());
                }
            }

            foreach (var request in new[]
            {
                (Tool: "get_joint_reactions", Args: new Dictionary<string, object?> { ["pointName"] = pointName, ["cases"] = new[] { selectedCase } }),
                (Tool: "get_frame_forces", Args: new Dictionary<string, object?> { ["frameName"] = "__missing__", ["cases"] = new[] { selectedCase } }),
                (Tool: "get_story_drifts", Args: new Dictionary<string, object?> { ["cases"] = new[] { selectedCase } }),
                (Tool: "get_modal_participation", Args: new Dictionary<string, object?> { ["cases"] = new[] { modalCase } })
            })
            {
                var result = await client.CallToolAsync(request.Tool, request.Args);
                using var resultJson = ParseStructured(result);
                if (resultJson.RootElement.TryGetProperty("code", out _))
                {
                    Assert.Equal("NO_RESULTS", resultJson.RootElement.GetProperty("code").GetString());
                }
            }

            var sessionInfo = await client.CallToolAsync("get_session_info", new Dictionary<string, object?>());
            using (var sessionJson = ParseStructured(sessionInfo))
            {
                Assert.True(sessionJson.RootElement.GetProperty("results_fresh").GetBoolean());
            }

            await client.CallToolAsync("disconnect", new Dictionary<string, object?>());
            attached = false;
            Assert.Equal(processCountBefore, System.Diagnostics.Process.GetProcessesByName("ETABS").Length);

            var operations = (await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"))).Select(line =>
            {
                using var record = JsonDocument.Parse(line);
                return record.RootElement.GetProperty("operation").GetString()!;
            }).ToArray();
            var prefix = openedAnalysisFixture
                ? new[] { "attach_to_etabs", "open_model", "validate_model", "run_analysis", "cancel_analysis" }
                : new[] { "attach_to_etabs", "validate_model", "run_analysis", "cancel_analysis" };
            Assert.Equal(prefix, operations.Take(prefix.Length));
            Assert.All(operations.Skip(prefix.Length).SkipLast(9), operation => Assert.Equal("get_analysis_status", operation));
            Assert.Equal(["get_base_reactions", "list_points", "get_joint_displacements", "get_joint_reactions", "get_frame_forces",
                "get_story_drifts", "get_modal_participation", "get_session_info", "disconnect"], operations.TakeLast(9));
        }
        finally
        {
            if (attached)
            {
                // A submitted ETABS solver call cannot be interrupted; disconnect is attempted only after the test's terminal poll.
            }
            if (Directory.Exists(dataRoot)) Directory.Delete(dataRoot, true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "RequiresRunningEtabs")]
    public async Task Official_client_attaches_reads_paginated_model_and_disconnects_without_closing_ETABS()
    {
        var serverAssembly = typeof(ConnectionTools).Assembly.Location;
        var dataRoot = Path.Combine(Path.GetTempPath(), $"etabs-mcp-read-{Guid.NewGuid():N}");
        var fixtureModel = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/artifacts/phase0/blank-model.EDB"));
        var processCountBefore = System.Diagnostics.Process.GetProcessesByName("ETABS").Length;
        var attached = false;
        var openedFixture = false;
        var readSecondStoryPage = false;
        Assert.True(File.Exists(fixtureModel), $"Missing disposable ETABS fixture: {fixtureModel}");
        try
        {
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "ETABS MCP read acceptance",
                Command = "dotnet",
                Arguments = [serverAssembly],
                WorkingDirectory = Path.GetDirectoryName(serverAssembly),
                EnvironmentVariables = new Dictionary<string, string?>
                {
                    ["EtabsMcp__DataRoot"] = dataRoot,
                    ["EtabsMcp__Mode"] = "InspectOnly",
                    ["EtabsMcp__AllowlistedRoots__0"] = Path.GetDirectoryName(fixtureModel)
                }
            });

            await using var client = await McpClient.CreateAsync(transport);
            try
            {
                var attach = await client.CallToolAsync("attach_to_etabs", new Dictionary<string, object?>());
                using (var attachJson = ParseStructured(attach))
                {

                    Assert.StartsWith("22.", attachJson.RootElement.GetProperty("version").GetString());
                    var data = attachJson.RootElement;
                    if (!data.TryGetProperty("model_path", out var modelPath) || string.IsNullOrWhiteSpace(modelPath.GetString()))
                    {
                        var open = await client.CallToolAsync("open_model", new Dictionary<string, object?> { ["path"] = fixtureModel });
                        using var openJson = ParseStructured(open);

                        openedFixture = true;
                    }
                }

                attached = true;

                var summary = await client.CallToolAsync("get_model_summary", new Dictionary<string, object?>());
                using (var summaryJson = ParseStructured(summary))
                {

                    Assert.True(summaryJson.RootElement.GetProperty("counts").GetProperty("stories").GetInt32() > 0);
                    Assert.Matches(
                        "^sha256:[0-9a-f]{64}$",
                        summaryJson.RootElement.GetProperty("file").GetProperty("fingerprint").GetString()!);
                }

                var file = await client.CallToolAsync("get_file_info", new Dictionary<string, object?>());
                using (var fileJson = ParseStructured(file))
                {

                    Assert.False(string.IsNullOrWhiteSpace(fileJson.RootElement.GetProperty("path").GetString()));
                }

                var validation = await client.CallToolAsync("validate_model", new Dictionary<string, object?>());
                using (var validationJson = ParseStructured(validation))
                {

                    Assert.Equal(JsonValueKind.Array, validationJson.RootElement.GetProperty("available_cases").ValueKind);
                }

                var units = await client.CallToolAsync("get_units", new Dictionary<string, object?>());
                using (var unitsJson = ParseStructured(units))
                {

                    Assert.False(string.IsNullOrWhiteSpace(unitsJson.RootElement.GetProperty("length").GetString()));
                }

                var firstPage = await client.CallToolAsync(
                    "list_stories",
                    new Dictionary<string, object?> { ["limit"] = 1 });
                string? cursor;
                string firstStoryName;
                using (var firstJson = ParseStructured(firstPage))
                {
                    var data = firstJson.RootElement;

                    Assert.Single(data.GetProperty("items").EnumerateArray());
                    Assert.Equal("m", data.GetProperty("items")[0].GetProperty("elevation").GetProperty("unit").GetString());
                    firstStoryName = data.GetProperty("items")[0].GetProperty("name").GetString()!;
                    cursor = data.TryGetProperty("next_cursor", out var nextCursor) ? nextCursor.GetString() : null;
                }

                if (!string.IsNullOrWhiteSpace(cursor))
                {
                    var secondPage = await client.CallToolAsync(
                        "list_stories",
                        new Dictionary<string, object?> { ["cursor"] = cursor, ["limit"] = 1 });
                    using var secondJson = ParseStructured(secondPage);

                    Assert.Single(secondJson.RootElement.GetProperty("items").EnumerateArray());
                    readSecondStoryPage = true;
                }

                var filteredStories = await client.CallToolAsync(
                    "list_stories",
                    new Dictionary<string, object?> { ["namePattern"] = firstStoryName, ["limit"] = 10 });
                using (var filteredJson = ParseStructured(filteredStories))
                {
                    var data = filteredJson.RootElement;

                    Assert.Equal(firstStoryName, Assert.Single(data.GetProperty("items").EnumerateArray()).GetProperty("name").GetString());
                    Assert.Equal(1, data.GetProperty("total").GetInt32());
                }

                var points = await client.CallToolAsync(
                    "list_points",
                    new Dictionary<string, object?> { ["limit"] = 1 });
                using (var pointsJson = ParseStructured(points))
                {
                    var data = pointsJson.RootElement;

                    var items = data.GetProperty("items").EnumerateArray().ToArray();
                    Assert.InRange(items.Length, 0, 1);
                    Assert.Equal(items.Length, data.GetProperty("total").GetInt32() > 0 ? 1 : 0);
                    if (items.Length == 1)
                    {
                        Assert.Equal("m", items[0].GetProperty("x").GetProperty("unit").GetString());
                    }
                }

                var restraints = await client.CallToolAsync(
                    "list_restraints",
                    new Dictionary<string, object?> { ["limit"] = 1 });
                using (var restraintsJson = ParseStructured(restraints))
                {

                    Assert.True(restraintsJson.RootElement.GetProperty("total").GetInt32() >= 0);
                }

                foreach (var toolName in new[]
                {
                    "list_frames", "list_frame_sections", "list_load_patterns", "list_materials",
                    "list_load_cases", "list_load_combos", "list_groups", "list_diaphragms",
                    "list_pier_labels", "list_spandrel_labels", "list_grid_systems", "list_areas",
                    "list_links", "list_slab_sections", "list_wall_sections", "list_link_properties", "list_load_assignments"
                })
                {
                    var read = await client.CallToolAsync(toolName, new Dictionary<string, object?> { ["limit"] = 1 });
                    using var readJson = ParseStructured(read);

                    Assert.InRange(readJson.RootElement.GetProperty("items").GetArrayLength(), 0, 1);
                }

                foreach (var toolName in new[] { "get_mass_source", "get_design_preferences" })
                {
                    var read = await client.CallToolAsync(toolName, new Dictionary<string, object?>());
                    using var readJson = ParseStructured(read);

                    Assert.Equal(JsonValueKind.Object, readJson.RootElement.ValueKind);
                }

                var missingDetails = await client.CallToolAsync(
                    "get_object_details",
                    new Dictionary<string, object?> { ["objectType"] = "frame", ["name"] = "__missing__" });
                using (var missingJson = ParseStructured(missingDetails))
                {

                    Assert.Equal("OBJECT_NOT_FOUND", missingJson.RootElement.GetProperty("code").GetString());
                }

                var disconnect = await client.CallToolAsync("disconnect", new Dictionary<string, object?>());
                using (var disconnectJson = ParseStructured(disconnect))
                {

                }

                attached = false;
            }
            finally
            {
                if (attached)
                {
                    await client.CallToolAsync("disconnect", new Dictionary<string, object?>());
                }
            }

            Assert.Equal(processCountBefore, System.Diagnostics.Process.GetProcessesByName("ETABS").Length);
            var auditLines = await File.ReadAllLinesAsync(Path.Combine(dataRoot, "audit.jsonl"));
            var expectedOperations = new List<string>
                {
                    "attach_to_etabs",
                    "get_model_summary",
                    "get_file_info",
                    "validate_model",
                    "get_units",
                    "list_stories",
                    "list_stories",
                    "list_stories",
                    "list_points",
                    "list_restraints",
                    "list_frames",
                    "list_frame_sections",
                    "list_load_patterns",
                    "list_materials",
                    "list_load_cases",
                    "list_load_combos",
                    "list_groups",
                    "list_diaphragms",
                    "list_pier_labels",
                    "list_spandrel_labels",
                    "list_grid_systems",
                    "list_areas",
                    "list_links",
                    "list_slab_sections",
                    "list_wall_sections",
                    "list_link_properties",
                    "list_load_assignments",
                    "get_mass_source",
                    "get_design_preferences",
                    "get_object_details",
                    "disconnect"
                };
            if (openedFixture)
            {
                expectedOperations.Insert(1, "open_model");
            }
            if (!readSecondStoryPage)
            {
                expectedOperations.RemoveAt(expectedOperations.IndexOf("list_stories") + 1);
            }

            Assert.Equal(
                expectedOperations,
                auditLines.Select(line =>
                {
                    using var record = JsonDocument.Parse(line);
                    return record.RootElement.GetProperty("operation").GetString();
                }));
        }
        finally
        {
            if (Directory.Exists(dataRoot))
            {
                Directory.Delete(dataRoot, true);
            }
        }
    }

    private static async Task CloseEtabsWithPreparedConfirmationAsync(Func<string, Dictionary<string, object?>?, Task<JsonDocument>> call)
    {
        // The token must be issued after the final model operation: it is bound to the live model revision
        // and instance, expires quickly, and is consumed exactly once by close_etabs.
        string confirmationToken;
        using (var prepared = await call("prepare_close_etabs", null))
        {
            confirmationToken = prepared.RootElement.GetProperty("confirmation_token").GetString()!;
        }

        using (await call("close_etabs", new Dictionary<string, object?> { ["save"] = false, ["confirmationToken"] = confirmationToken })) { }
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

    /// <summary>
    /// Builds an evidence-rich failure message for the analysis-status assertion. Emits the
    /// complete final get_analysis_status payload plus a flattened summary of the diagnostic
    /// fields (when present) so a single failure tells us whether the analysis failed on a model
    /// precondition or on transient ETABS flakiness. Purely diagnostic: it never changes the
    /// pass/fail decision.
    /// </summary>
    private static string BuildAnalysisStatusFailureDiagnostic(string? terminalState, string finalStatusPayload)
    {
        var lines = new List<string>
        {
            $"Expected terminal analysis status 'succeeded' but observed '{terminalState ?? "<none: polling timed out before a terminal state>"}'."
        };

        try
        {
            using var document = JsonDocument.Parse(finalStatusPayload);
            var root = document.RootElement;
            var data = root;
            var error = root.TryGetProperty("code", out _) ? root : default;

            string? Field(string name)
            {
                if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                return null;
            }

            void Add(string label, string? value)
            {
                if (value is not null) lines.Add($"  {label}: {value}");
            }

            lines.Add("Analysis status fields:");
            Add("status", Field("state") ?? Field("status"));
            Add("job id", Field("job_id"));

            // Error envelope: prefer the standard top-level {code,message}; fall back to data.error.
            if (error.ValueKind == JsonValueKind.Object)
            {
                var code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                var message = error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
                Add("error code", code);
                Add("error message", message);
            }
            Add("error (job detail)", Field("error"));

            Add("etabs_messages", Field("etabs_messages"));
            Add("cases_run", Field("cases_run"));
            Add("results_available", Field("results_available"));
            Add("started_at", Field("started_at") ?? Field("started_utc"));
            Add("finished_at", Field("finished_at") ?? Field("completed_utc"));
        }
        catch (JsonException exception)
        {
            lines.Add($"(Could not parse the final status payload as JSON: {exception.Message})");
        }

        lines.Add("Complete final get_analysis_status payload:");
        lines.Add(finalStatusPayload);
        return string.Join(Environment.NewLine, lines);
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
