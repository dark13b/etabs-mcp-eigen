using System.Security.Cryptography;
using System.Text.Json;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class Wave19CompactWorkflowTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public void CompactWorkflow_exposes_bounded_consolidated_catalog_and_preserves_LegacyFull_82_tools()
    {
        var allTools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        Assert.Equal(85, allTools.Length);

        var legacyEdit = Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.LegacyFull);
        Assert.Equal(82, legacyEdit.Length);
        Assert.DoesNotContain(legacyEdit, t => t.Name is "query_model_inventory" or "query_analysis_results" or "query_design_summary");

        var compactInspect = Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.CompactWorkflow);
        var compactAnalysis = Program.FilterToolsList(allTools, OperatingMode.Analysis, CatalogProfile.CompactWorkflow);
        var compactEdit = Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.CompactWorkflow);

        Assert.Equal(10, compactInspect.Length);
        Assert.Equal(19, compactAnalysis.Length);
        Assert.Equal(25, compactEdit.Length);

        // Strict ordinal sorting and prompt-cache determinism across 10 runs
        string? firstSha = null;
        for (var i = 0; i < 10; i++)
        {
            var runTools = Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.CompactWorkflow);
            var names = runTools.Select(t => t.Name).ToArray();
            Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal).ToArray(), names);
            var bytes = SerializeListTools(runTools);
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            firstSha ??= sha;
            Assert.Equal(firstSha, sha);
        }

        // Verify major payload reduction vs LegacyFull
        var legacyBytes = SerializeListTools(legacyEdit).Length;
        var compactEditBytes = SerializeListTools(compactEdit).Length;
        var compactInspectBytes = SerializeListTools(compactInspect).Length;

        var editReduction = (1.0 - compactEditBytes / (double)legacyBytes) * 100.0;
        var inspectReduction = (1.0 - compactInspectBytes / (double)legacyBytes) * 100.0;

        Assert.True(editReduction >= 55.0, $"Expected >=55% reduction for CompactWorkflow(EditWithConfirmation), got {editReduction:F2}%.");
        Assert.True(inspectReduction >= 80.0, $"Expected >=80% reduction for CompactWorkflow(InspectOnly), got {inspectReduction:F2}%.");

        // Verify schema compaction removes redundant "default":null while keeping valid object schemas & enums
        foreach (var tool in compactEdit)
        {
            Assert.Equal(JsonValueKind.Object, tool.InputSchema.ValueKind);
            Assert.Equal("object", tool.InputSchema.GetProperty("type").GetString());
            Assert.DoesNotContain("\"default\":null", tool.InputSchema.GetRawText(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Configuration_resolves_CompactWorkflow_from_explicit_and_env()
    {
        var prevEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar);
        var prevCfgEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, null);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar, null);

            var explicitCfg = EtabsMcpConfiguration.Create(
                OperatingMode.EditWithConfirmation,
                [@"C:\Models"],
                Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
                catalogProfile: CatalogProfile.CompactWorkflow);
            Assert.Equal(CatalogProfile.CompactWorkflow, explicitCfg.CatalogProfile);

            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, "CompactWorkflow");
            var envCfg = EtabsMcpConfiguration.Create(
                OperatingMode.InspectOnly,
                [@"C:\Models"],
                Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"));
            Assert.Equal(CatalogProfile.CompactWorkflow, envCfg.CatalogProfile);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileEnvVar, prevEnv);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.CatalogProfileConfigEnvVar, prevCfgEnv);
        }
    }

    [Fact]
    public async Task CompactWorkflowTools_executes_typed_inventory_analysis_and_design_queries_and_enforces_modes()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();

        var config = EtabsMcpConfiguration.Create(
            OperatingMode.Analysis,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"),
            catalogProfile: CatalogProfile.CompactWorkflow);
        var store = new InMemoryResultStore(ResultStoreOptions.Default);
        var executor = new ToolExecutor(new ServerSession(), session, new NoopAuditLog(), config);
        var tools = new CompactWorkflowTools(
            new ModelInspectionService(new StubModelReader(), session),
            new AnalysisResultsService(new StubResultsGateway(), session, config, store),
            new DesignResultsService(new StubDesignGateway(), session, store, config),
            new ResultPresentationService(),
            new PermissionPolicy(OperatingMode.Analysis),
            executor);

        // 1. Model inventory queries
        var pts = await tools.QueryModelInventory(ModelInventoryKind.Points, detail: ResultDetail.Compact);
        Assert.False(pts.IsError);
        Assert.Contains("\"table\"", ((TextContentBlock)pts.Content[0]).Text, StringComparison.Ordinal);

        var prefs = await tools.QueryModelInventory(ModelInventoryKind.DesignPreferences);
        Assert.False(prefs.IsError);
        Assert.Contains("AISC 360-22", ((TextContentBlock)prefs.Content[0]).Text, StringComparison.Ordinal);

        // 2. Analysis result queries
        var drifts = await tools.QueryAnalysisResults(AnalysisResultKind.StoryDrifts, cases: ["EQX"]);
        Assert.False(drifts.IsError);
        Assert.Contains("\"kind\":\"story_drifts\"", ((TextContentBlock)drifts.Content[0]).Text, StringComparison.Ordinal);

        var pierMissingLabel = await tools.QueryAnalysisResults(AnalysisResultKind.PierForces, cases: ["EQX"]);
        Assert.True(pierMissingLabel.IsError);
        Assert.Contains("labelName", ((TextContentBlock)pierMissingLabel.Content[0]).Text, StringComparison.Ordinal);

        // 3. Design summary queries
        var steel = await tools.QueryDesignSummary(DesignSummaryKind.Steel, frameNames: ["B1"]);
        Assert.False(steel.IsError);
        var steelText = ((TextContentBlock)steel.Content[0]).Text;
        Assert.Contains("\"design_code\":\"AISC 360-22\"", steelText, StringComparison.Ordinal);
        Assert.Contains("\"result_id\"", steelText, StringComparison.Ordinal);

        // 4. InspectOnly mode fails closed on analysis/design result queries
        var inspectTools = new CompactWorkflowTools(
            new ModelInspectionService(new StubModelReader(), session),
            new AnalysisResultsService(new StubResultsGateway(), session, config, store),
            new DesignResultsService(new StubDesignGateway(), session, store, config),
            new ResultPresentationService(),
            new PermissionPolicy(OperatingMode.InspectOnly),
            executor);
        var deniedAnalysis = await inspectTools.QueryAnalysisResults(AnalysisResultKind.BaseReactions, cases: ["DEAD"]);
        var deniedDesign = await inspectTools.QueryDesignSummary(DesignSummaryKind.Steel, frameNames: ["B1"]);
        Assert.True(deniedAnalysis.IsError);
        Assert.True(deniedDesign.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)deniedAnalysis.Content[0]).Text, StringComparison.Ordinal);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)deniedDesign.Content[0]).Text, StringComparison.Ordinal);
    }

    private static byte[] SerializeListTools(Tool[] tools) =>
        JsonSerializer.SerializeToUtf8Bytes(new ListToolsResult
        {
            Tools = tools,
            TimeToLive = TimeSpan.FromHours(1),
            CacheScope = CacheScope.Private
        }, JsonOptions);

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelInspectionSnapshot(
                new ModelFileInfo(@"C:\Models\tower.edb", false, 1024, DateTimeOffset.UtcNow, "sha"),
                new PresentUnitSystem("kN", "m", "C"),
                [new StoryInfo("Story1", new Quantity(3.5, EngineeringUnit.Meter), new Quantity(3.5, EngineeringUnit.Meter), true, null)],
                new ModelObjectCounts(1, 2, 1, 0),
                [
                    new PointInfo("P1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter)),
                    new PointInfo("P2", new Quantity(5, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter))
                ],
                [],
                [new FrameInfo("B1", "P1", "P2", "W18X50", null)],
                [new FrameSectionInfo("W18X50", "I")],
                [new LoadPatternInfo("DEAD", "Dead")],
                DesignPreferences: new DesignPreferencesInfo("ACI 318-19", "AISC 360-22", "AISC 360-22", "AISC 360-22")));
    }

    private sealed class StubResultsGateway : IEtabsResultsGateway
    {
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoryDriftResult>>([
                new StoryDriftResult("Story1", "EQX", "Single", 0, "X", 0.0025, "P2",
                    new CanonicalValue(5, "m"), new CanonicalValue(0, "m"), new CanonicalValue(3.5, "m"))
            ]);
        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BaseReactionResult>>([]);
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointDisplacementResult>>([]);
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<JointReactionResult>>([]);
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<FrameForceResult>>([]);
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<AreaForceResult>>([]);
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ShellStressResult>>([]);
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PierForceResult>>([]);
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SpandrelForceResult>>([]);
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ModalParticipationResult>>([]);
    }

    private sealed class StubDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteelDesignSummary>>([
                new SteelDesignSummary(frameName, "Beam", "W18X50", "No Messages", "ULS",
                    new CanonicalValue(0.72, "ratio"), new CanonicalValue(0.10, "ratio"),
                    new CanonicalValue(0.62, "ratio"), new CanonicalValue(0.05, "ratio"),
                    "ULS", new CanonicalValue(0.20, "ratio"), "ULS", new CanonicalValue(0.05, "ratio"), false)
            ]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }
}
