using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class S04ResultHandleSecurityContractTests
{
    [Fact]
    public async Task AUD04_ResultHandleTools_enforces_permission_before_checking_handle_existence()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\tower.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();

        var store = new InMemoryResultStore();
        var binding = new ResultBinding(session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.BaseReactions, session.Snapshot.AnalysisGeneration);
        var stored = store.Store(binding, "base:DEAD", [CreateBaseReaction(-100)]);

        var config = EtabsMcpConfiguration.Create(OperatingMode.InspectOnly, [@"C:\Models"], @"C:\EtabsMcpData\s04-audit.jsonl");
        var executor = new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), config);
        var tool = new ResultHandleTools(store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.InspectOnly), executor);

        // Both a real handle AND a fake/nonexistent handle must return MODE_FORBIDS_OPERATION (no existence oracle).
        var realResponse = await tool.GetResultPage(stored.ResultId);
        var fakeResponse = await tool.GetResultPage("res_nonexistent_0000000000");

        Assert.True(realResponse.IsError);
        Assert.True(fakeResponse.IsError);
        Assert.Equal("MODE_FORBIDS_OPERATION", ParseCode(realResponse));
        Assert.Equal("MODE_FORBIDS_OPERATION", ParseCode(fakeResponse));
    }

    [Fact]
    public async Task AUD03_ResultHandleTools_rejects_design_handles_when_ResultsFresh_false_or_MutationStateUncertain_or_unlocked()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\tower.edb");
        session.StartAnalysis();
        session.CompleteAnalysis();
        session.StartDesign();
        session.CompleteDesign();

        var store = new InMemoryResultStore();
        var designBinding = new ResultBinding(session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.SteelDesign, null, session.Snapshot.DesignGeneration);
        var storedDesign = store.Store(designBinding, "frame:F1", [CreateSteelSummary("F1", 0.75)]);

        var config = EtabsMcpConfiguration.Create(OperatingMode.Analysis, [@"C:\Models"], @"C:\EtabsMcpData\s04-audit.jsonl");
        var executor = new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), config);
        var probeReader = new FakeMetadataProbeReader { Probe = new ModelLightProbe(@"C:\Models\tower.edb", true, 1024, DateTimeOffset.UtcNow, new(2, 4, 2, 0)) };
        var tool = new ResultHandleTools(store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.Analysis), executor, probeReader);

        // Valid while ResultsFresh=true and model is locked; response declares historical snapshot scope.
        var ok = await tool.GetResultPage(storedDesign.ResultId);
        Assert.NotEqual(true, ok.IsError);
        using (var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(ok.Content)).Text))
        {
            Assert.Equal(ResultHandleTools.HistoricalSnapshotScope, doc.RootElement.GetProperty("result_snapshot_scope").GetString());
        }

        // External GUI unlocks the model -> handle MUST be rejected as RESULTS_STALE!
        probeReader.Probe = probeReader.Probe with { IsLocked = false };
        var unlockedResponse = await tool.GetResultPage(storedDesign.ResultId);
        Assert.True(unlockedResponse.IsError);
        Assert.Equal("RESULTS_STALE", ParseCode(unlockedResponse));

        // External GUI opens a different model -> handle MUST be rejected as RESULT_MODEL_MISMATCH!
        probeReader.Probe = probeReader.Probe with { IsLocked = true, ModelPath = @"C:\Models\other.edb" };
        var modelChangedResponse = await tool.GetResultPage(storedDesign.ResultId);
        Assert.True(modelChangedResponse.IsError);
        Assert.Equal("RESULT_MODEL_MISMATCH", ParseCode(modelChangedResponse));

        // Restore probe, then trigger MutationStateUncertain -> design handle MUST be rejected as RESULT_STALE!
        probeReader.Probe = probeReader.Probe with { IsLocked = true, ModelPath = @"C:\Models\tower.edb" };
        session.MarkMutationUncertain();
        var uncertainResponse = await tool.GetResultPage(storedDesign.ResultId);
        Assert.True(uncertainResponse.IsError);
        Assert.Equal("RESULT_STALE", ParseCode(uncertainResponse));
    }

    private static string ParseCode(CallToolResult result)
    {
        using var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        return doc.RootElement.GetProperty("code").GetString()!;
    }

    private static BaseReactionResult CreateBaseReaction(double fz) => new(
        "DEAD", "Static", 0,
        new(0, "kN"), new(0, "kN"), new(fz, "kN"),
        new(0, "kN-m"), new(0, "kN-m"), new(0, "kN-m"),
        new(0, "m"), new(0, "m"), new(0, "m"));

    private static SteelDesignSummary CreateSteelSummary(string frame, double ratio) => new(
        frame, "Column", "W14X90", "OK", "COMBO1",
        new(ratio, "ratio"), new(0.2, "ratio"), new(0.3, "ratio"), new(0.1, "ratio"),
        "COMBO1", new(0.1, "ratio"), "COMBO1", new(0.1, "ratio"), true);

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeMetadataProbeReader : IEtabsModelMetadataReader
    {
        public ModelLightProbe Probe { get; set; } = new(@"C:\Models\tower.edb", true, 1024, DateTimeOffset.UtcNow, new(1, 2, 1, 0));
        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken ct = default) => Task.FromResult(Probe);
        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken ct = default) => Task.FromResult(new ModelFileInfo(Probe.ModelPath ?? "", Probe.IsLocked, Probe.FileSizeBytes, Probe.LastWriteTimeUtc));
        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken ct = default) => Task.FromResult(new PresentUnitSystem("kN", "m", "C"));
        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken ct = default) => Task.FromResult(Probe.Counts);
        public Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoryInfo>>([]);
        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken ct = default) => Task.FromResult(new MassSourceInfo(true, false, false, []));
        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken ct = default) => Task.FromResult(new DesignPreferencesInfo("ACI 318-19", "AISC 360-22", "", ""));
    }
}
