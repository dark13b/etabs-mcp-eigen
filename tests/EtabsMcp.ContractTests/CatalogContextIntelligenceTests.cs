using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;
using Xunit.Abstractions;

namespace EtabsMcp.ContractTests;

public sealed class CatalogContextIntelligenceTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public void F1_ServerInstructions_is_concise_within_token_budget_and_covers_core_rules()
    {
        var instructions = Program.ServerInstructions;
        Assert.False(string.IsNullOrWhiteSpace(instructions));

        var bytes = Encoding.UTF8.GetByteCount(instructions);
        var tokensEst4 = (int)Math.Ceiling(bytes / 4.0);
        var tokensEst35 = (int)Math.Ceiling(bytes / 3.5);

        output.WriteLine($"ServerInstructions: {bytes} UTF-8 bytes, ~{tokensEst4} tokens (B/4), ~{tokensEst35} tokens (B/3.5)");

        Assert.InRange(tokensEst4, 150, 280);
        Assert.InRange(tokensEst35, 150, 280);

        Assert.Contains("create_model", instructions, StringComparison.Ordinal);
        Assert.Contains("preview_change_set", instructions, StringComparison.Ordinal);
        Assert.Contains("create_model_batch", instructions, StringComparison.Ordinal);
        Assert.Contains("detail=summary", instructions, StringComparison.Ordinal);
        Assert.Contains("get_result_page", instructions, StringComparison.Ordinal);
        Assert.Contains("waitSeconds", instructions, StringComparison.Ordinal);
        Assert.Contains("untrusted", instructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("confirmation", instructions, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void F2_Tool_descriptions_include_preconditions_and_disambiguate_near_neighbors()
    {
        var tools = CatalogBaselineDiscoveryTests.BuildProtocolTools()
            .ToDictionary(t => t.Name, t => t.Description ?? string.Empty, StringComparer.Ordinal);

        // ModelEditingTools (all except create_model must mention create_model precondition)
        var editingToolNames = typeof(ModelEditingTools).GetMethods()
            .Select(m => m.GetCustomAttributes(typeof(ModelContextProtocol.Server.McpServerToolAttribute), false)
                .OfType<ModelContextProtocol.Server.McpServerToolAttribute>().FirstOrDefault()?.Name)
            .OfType<string>()
            .ToArray();
        Assert.Equal(24, editingToolNames.Length);
        foreach (var name in editingToolNames.Where(n => n != "create_model"))
        {
            Assert.Contains("create_model", tools[name], StringComparison.Ordinal);
        }

        // Near-neighbor disambiguation
        Assert.Contains("get_session_info", tools["get_etabs_status"], StringComparison.Ordinal);
        Assert.Contains("get_etabs_status", tools["get_session_info"], StringComparison.Ordinal);
        Assert.Contains("get_joint_reactions", tools["get_base_reactions"], StringComparison.Ordinal);
        Assert.Contains("get_base_reactions", tools["get_joint_reactions"], StringComparison.Ordinal);
        Assert.Contains("get_shell_stresses", tools["get_area_forces"], StringComparison.Ordinal);
        Assert.Contains("get_area_forces", tools["get_shell_stresses"], StringComparison.Ordinal);
        Assert.Contains("steel", tools["get_steel_design_summary"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("concrete", tools["get_steel_design_summary"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("concrete beams", tools["get_concrete_beam_design_summary"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("concrete columns", tools["get_concrete_column_design_summary"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("existing model", tools["preview_change_set"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("queued", tools["cancel_analysis"], StringComparison.OrdinalIgnoreCase);

        // Preserve user edits in ConnectionTools
        Assert.Contains("allowlisted root", tools["open_model"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("prepare_close_etabs", tools["close_etabs"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void F3_Every_discovered_tool_has_an_explicit_minimum_mode_mapping()
    {
        var discovered = CatalogBaselineDiscoveryTests.BuildProtocolTools()
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var mapped = ToolCatalogPolicy.RegisteredMinimumModes.Keys
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(discovered, mapped);
    }

    [Fact]
    public void F3_Catalog_profiles_are_deterministic_and_meet_reduction_targets()
    {
        var allTools = CatalogBaselineDiscoveryTests.BuildProtocolTools();

        var legacyTools = Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.LegacyFull);
        var legacyBytes = SerializeListTools(legacyTools).Length;
        var legacySha = ComputeSha256(SerializeListTools(legacyTools));
        Assert.Equal(82, legacyTools.Length);

        output.WriteLine($"PROFILE_METRICS|LegacyFull|All|tools={legacyTools.Length}|bytes={legacyBytes}|tokens_b4={EstimateTokens(legacyBytes, 4.0)}|tokens_b35={EstimateTokens(legacyBytes, 3.5)}|reduction_pct=0.00|sha256={legacySha}");

        var modes = new[]
        {
            OperatingMode.InspectOnly,
            OperatingMode.Analysis,
            OperatingMode.EditWithConfirmation,
            OperatingMode.FullLocalControl
        };

        foreach (var profile in new[] { CatalogProfile.LegacyFull, CatalogProfile.ModeFiltered, CatalogProfile.Optimized })
        {
            foreach (var mode in modes)
            {
                string? firstSha = null;
                byte[]? firstBytes = null;
                Tool[]? filtered = null;

                for (var run = 0; run < 10; run++)
                {
                    filtered = Program.FilterToolsList(allTools, mode, profile);
                    // Verify strict ordinal sorting for prompt-cache prefix stability
                    var names = filtered.Select(t => t.Name).ToArray();
                    Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal).ToArray(), names);

                    var payload = SerializeListTools(filtered);
                    var sha = ComputeSha256(payload);
                    if (run == 0)
                    {
                        firstSha = sha;
                        firstBytes = payload;
                    }
                    else
                    {
                        Assert.Equal(firstSha, sha);
                        Assert.True(payload.AsSpan().SequenceEqual(firstBytes));
                    }
                }

                var bytes = firstBytes!.Length;
                var reduction = (1.0 - bytes / (double)legacyBytes) * 100.0;
                output.WriteLine($"PROFILE_METRICS|{profile}|{mode}|tools={filtered!.Length}|bytes={bytes}|tokens_b4={EstimateTokens(bytes, 4.0)}|tokens_b35={EstimateTokens(bytes, 3.5)}|reduction_pct={reduction:F2}|sha256={firstSha}");
            }
        }

        // Verify key savings assertions
        var modeFilteredInspect = Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.ModeFiltered);
        var modeFilteredInspectBytes = SerializeListTools(modeFilteredInspect).Length;
        var modeFilteredInspectReduction = (1.0 - modeFilteredInspectBytes / (double)legacyBytes) * 100.0;
        Assert.True(modeFilteredInspectReduction >= 50.0,
            $"ModeFiltered(InspectOnly) reduction {modeFilteredInspectReduction:F2}% was below 50%.");

        var optimizedInspect = Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.Optimized);
        var optimizedInspectBytes = SerializeListTools(optimizedInspect).Length;
        var optimizedInspectReduction = (1.0 - optimizedInspectBytes / (double)legacyBytes) * 100.0;
        Assert.True(optimizedInspectReduction >= 50.0,
            $"Optimized(InspectOnly) reduction {optimizedInspectReduction:F2}% was below 50%.");

        // Verify Optimized hides redundant/superseded tools while keeping core workflows
        var optimizedEditNames = Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.Optimized)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("cancel_analysis", optimizedEditNames);
        Assert.DoesNotContain("get_file_info", optimizedEditNames);
        Assert.DoesNotContain("get_units", optimizedEditNames);
        Assert.DoesNotContain("add_point", optimizedEditNames);
        Assert.DoesNotContain("add_frame", optimizedEditNames);
        Assert.Contains("create_model", optimizedEditNames);
        Assert.Contains("create_model_batch", optimizedEditNames);
        Assert.Contains("save_model_as", optimizedEditNames);
        Assert.Contains("preview_change_set", optimizedEditNames);
        Assert.Contains("apply_change_set", optimizedEditNames);
        Assert.Contains("restore_backup", optimizedEditNames);
        Assert.Contains("get_model_summary", optimizedEditNames);
    }

    [Fact]
    public async Task F3_Hidden_tools_still_fail_closed_at_runtime_via_PermissionPolicy()
    {
        var allTools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        var exposedInspect = Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.Optimized)
            .Select(t => t.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("create_model", exposedInspect);
        Assert.DoesNotContain("add_material", exposedInspect);
        Assert.DoesNotContain("run_analysis", exposedInspect);
        Assert.DoesNotContain("preview_change_set", exposedInspect);
        Assert.DoesNotContain("get_base_reactions", exposedInspect);

        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\tower.edb");

        var permissions = new PermissionPolicy(OperatingMode.InspectOnly);
        var config = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
            catalogProfile: CatalogProfile.Optimized);
        var executor = new ToolExecutor(new ServerSession(), session, new NoopAuditLog(), config);

        var editingTools = new ModelEditingTools(
            new ModelEditingService(new FakeModelEditor(), session, new PathAllowlist(config.AllowlistedRoots)),
            permissions,
            executor);
        var createResult = await editingTools.CreateModel();
        Assert.True(createResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)createResult.Content[0]).Text, StringComparison.Ordinal);

        var addMatResult = await editingTools.AddMaterial("C30", "Concrete", 30_000_000, 0.2, 1e-5);
        Assert.True(addMatResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)addMatResult.Content[0]).Text, StringComparison.Ordinal);

        var analysisTools = new AnalysisTools(
            new AnalysisJobService(new FakeAnalysisGateway(), session),
            new DesignJobService(new FakeDesignGateway(), session),
            permissions,
            executor);
        var runResult = await analysisTools.Run();
        Assert.True(runResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)runResult.Content[0]).Text, StringComparison.Ordinal);

        var resultsTools = new AnalysisResultTools(
            new AnalysisResultsService(new FakeResultsGateway(), session, config, new InMemoryResultStore(ResultStoreOptions.Default)),
            new ResultPresentationService(),
            permissions,
            executor);
        var baseReactionsResult = await resultsTools.GetBaseReactions();
        Assert.True(baseReactionsResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)baseReactionsResult.Content[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task F5_ModelReadTools_uses_CompactInspectionTableFactory_with_detail_fields_and_countOnly()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\compact.edb");

        var legacyConfig = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
            catalogProfile: CatalogProfile.LegacyFull);
        var legacyExecutor = new ToolExecutor(new ServerSession(), session, new NoopAuditLog(), legacyConfig);
        var legacyReadTools = new ModelReadTools(
            new ModelInspectionService(new PopulatedModelReader(), session),
            new PermissionPolicy(OperatingMode.InspectOnly),
            legacyExecutor,
            legacyConfig);

        // AUD-01 regression: LegacyFull profile preserves legacy { items, total } and flat object_details by default
        var legacyPoints = await legacyReadTools.ListPoints(limit: 100);
        var legacyFrames = await legacyReadTools.ListFrames(limit: 100);
        var legacyAreas = await legacyReadTools.ListAreas(limit: 100);
        var legacyStories = await legacyReadTools.ListStories(limit: 100);
        var legacyLoads = await legacyReadTools.ListLoadAssignments(limit: 100);
        var legacyDetails = await legacyReadTools.GetObjectDetails("frame", "F1");
        Assert.Contains("\"items\"", ((TextContentBlock)legacyPoints.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"total\":50", ((TextContentBlock)legacyPoints.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"items\"", ((TextContentBlock)legacyFrames.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"items\"", ((TextContentBlock)legacyAreas.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"items\"", ((TextContentBlock)legacyStories.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"items\"", ((TextContentBlock)legacyLoads.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"object_type\":\"frame\"", ((TextContentBlock)legacyDetails.Content[0]).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"table\"", ((TextContentBlock)legacyDetails.Content[0]).Text, StringComparison.Ordinal);

        // AUD-07 regression: detail=Summary aggregates across the entire matched collection (all 50 points),
        // not only the paginated slice (limit=5).
        var summaryLimited = await legacyReadTools.ListPoints(limit: 5, detail: ResultDetail.Summary);
        Assert.False(summaryLimited.IsError);
        var summaryLimitedText = ((TextContentBlock)summaryLimited.Content[0]).Text;
        Assert.Contains("\"total_count\":50", summaryLimitedText, StringComparison.Ordinal);
        Assert.Contains("\"summary\"", summaryLimitedText, StringComparison.Ordinal);
        // Point 50 has x = 50 * 1.5 = 75, y = 50 * 2.0 = 100 (whereas page 1 with limit=5 only reaches x = 7.5, y = 10).
        // Summary bounds must reflect the full 50-point matched collection, not just the 5-item page.
        Assert.Contains("75", summaryLimitedText, StringComparison.Ordinal);
        Assert.Contains("100", summaryLimitedText, StringComparison.Ordinal);

        // Optimized profile uses CompactInspectionResponse by default across all 6 heavy inspection tools
        var config = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
            catalogProfile: CatalogProfile.Optimized);
        var executor = new ToolExecutor(new ServerSession(), session, new NoopAuditLog(), config);
        var readTools = new ModelReadTools(
            new ModelInspectionService(new PopulatedModelReader(), session),
            new PermissionPolicy(OperatingMode.InspectOnly),
            executor,
            config);

        // Points: Compact vs Full vs Summary vs CountOnly + fields projection
        var pointsCompact = await readTools.ListPoints(limit: 100);
        var pointsFull = await readTools.ListPoints(limit: 100, detail: ResultDetail.Full);
        var pointsSummary = await readTools.ListPoints(limit: 100, detail: ResultDetail.Summary);
        var pointsCountOnly = await readTools.ListPoints(limit: 100, countOnly: true);
        var pointsProjected = await readTools.ListPoints(limit: 100, detail: ResultDetail.Compact, fields: ["name", "z"]);

        Assert.False(pointsCompact.IsError);
        Assert.False(pointsFull.IsError);
        Assert.False(pointsSummary.IsError);
        Assert.False(pointsCountOnly.IsError);
        Assert.False(pointsProjected.IsError);

        var compactText = ((TextContentBlock)pointsCompact.Content[0]).Text;
        var fullText = ((TextContentBlock)pointsFull.Content[0]).Text;
        var compactBytes = Encoding.UTF8.GetByteCount(compactText);
        var fullBytes = Encoding.UTF8.GetByteCount(fullText);
        var reduction = (1.0 - compactBytes / (double)fullBytes) * 100.0;
        output.WriteLine($"F5_POINTS|full_bytes={fullBytes}|compact_bytes={compactBytes}|reduction_pct={reduction:F2}");

        Assert.True(reduction >= 50.0, $"Expected >=50% size reduction for list_points compact vs full, got {reduction:F2}%.");
        Assert.Contains("\"table\"", compactText, StringComparison.Ordinal);
        Assert.Contains("\"items\"", fullText, StringComparison.Ordinal);
        Assert.Contains("\"summary\"", ((TextContentBlock)pointsSummary.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"total_count\":50", ((TextContentBlock)pointsCountOnly.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"columns\":[\"name\",\"z\"]", ((TextContentBlock)pointsProjected.Content[0]).Text, StringComparison.Ordinal);

        // Other 5 heavy inspection tools return compact table by default
        var frames = await readTools.ListFrames(limit: 100);
        var areas = await readTools.ListAreas(limit: 100);
        var stories = await readTools.ListStories(limit: 100);
        var loads = await readTools.ListLoadAssignments(limit: 100);
        var objDetails = await readTools.GetObjectDetails("frame", "F1");

        Assert.Contains("\"kind\":\"frames\"", ((TextContentBlock)frames.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"areas\"", ((TextContentBlock)areas.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"stories\"", ((TextContentBlock)stories.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"load_assignments\"", ((TextContentBlock)loads.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"object_details\"", ((TextContentBlock)objDetails.Content[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void F3_Configuration_resolves_CatalogProfile_default_explicit_and_env_override()
    {
        var prevEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar);
        var prevCfgEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, null);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar, null);

            var defaultConfig = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"));
            Assert.Equal(CatalogProfile.LegacyFull, defaultConfig.CatalogProfile);

            var explicitConfig = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
                catalogProfile: CatalogProfile.ModeFiltered);
            Assert.Equal(CatalogProfile.ModeFiltered, explicitConfig.CatalogProfile);

            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, "Optimized");
            var envConfig = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"));
            Assert.Equal(CatalogProfile.Optimized, envConfig.CatalogProfile);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, prevEnv);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar, prevCfgEnv);
        }
    }

    private static byte[] SerializeListTools(Tool[] tools) =>
        JsonSerializer.SerializeToUtf8Bytes(new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromHours(1),
            CacheScope = CacheScope.Private
        }, JsonOptions);

    private static string ComputeSha256(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload));

    private static int EstimateTokens(int bytes, double bytesPerToken) => (int)Math.Ceiling(bytes / bytesPerToken);

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class PopulatedModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
        {
            var points = Enumerable.Range(1, 50)
                .Select(i => new PointInfo($"P{i}", new Quantity(i * 1.5, EngineeringUnit.Meter), new Quantity(i * 2.0, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter)))
                .ToArray();
            var frames = Enumerable.Range(1, 20)
                .Select(i => new FrameInfo($"F{i}", $"P{i}", $"P{i + 1}", "B300X600", null))
                .ToArray();
            var areas = Enumerable.Range(1, 10)
                .Select(i => new AreaInfo($"A{i}", [$"P{i}", $"P{i + 1}", $"P{i + 2}", $"P{i + 3}"], "SLAB200", $"F{i}", "Story1"))
                .ToArray();
            var stories = new[]
            {
                new StoryInfo("Story1", new Quantity(3.5, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), true, null),
                new StoryInfo("Story2", new Quantity(7.0, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), false, "Story1")
            };
            var loads = Enumerable.Range(1, 10)
                .Select(i => new LoadAssignmentInfo(
                    "area", $"A{i}", "DEAD", "Uniform", "Global", 6,
                    Components: new Dictionary<string, CanonicalValue>(StringComparer.Ordinal)
                    {
                        ["value"] = new CanonicalValue(-5.0, "kN/m2")
                    }))
                .ToArray();
            var details = new[]
            {
                new ObjectDetailsInfo("frame", "F1", "B1", "Story1", [0], false, "D1", null, null, [1], null, null)
            };

            return Task.FromResult(new ModelInspectionSnapshot(
                new ModelFileInfo(@"C:\Models\compact.edb", false, 1024, DateTimeOffset.UtcNow, "sha"),
                new PresentUnitSystem("kN", "m", "C"),
                stories,
                new ModelObjectCounts(stories.Length, points.Length, frames.Length, areas.Length),
                points,
                [],
                frames,
                [],
                [],
                Areas: areas,
                ObjectDetails: details,
                LoadAssignments: loads));
        }
    }

    private sealed class FakeModelEditor : IEtabsModelEditor
    {
        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> vector, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double value, bool replace, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeAnalysisGateway : IEtabsAnalysisGateway
    {
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(true, [], [], []));
        public Task RunAnalysisAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }

    private sealed class FakeResultsGateway : IEtabsResultsGateway
    {
        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BaseReactionResult>>([]);
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointDisplacementResult>>([]);
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointReactionResult>>([]);
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FrameForceResult>>([]);
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AreaForceResult>>([]);
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShellStressResult>>([]);
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PierForceResult>>([]);
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SpandrelForceResult>>([]);
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<StoryDriftResult>>([]);
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModalParticipationResult>>([]);
    }
}
