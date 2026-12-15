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
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class DesignCodeContractTests
{
    [Fact]
    public async Task Design_summaries_state_the_design_code_from_design_preferences()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenUnsavedModel();
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.Analysis, [@"C:\Models"], @"C:\EtabsMcpData\design-code-test.jsonl");
        var tool = new DesignResultTools(
            new DesignResultsService(new SteelGateway(), session),
            new ResultPresentationService(),
            new ModelInspectionService(new PreferencesReader(), session),
            new PermissionPolicy(OperatingMode.Analysis),
            new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), configuration));

        var response = await tool.GetSteelDesignSummary("B1");

        Assert.NotEqual(true, response.IsError);
        using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text);
        Assert.Equal("AISC 360-22", json.RootElement.GetProperty("design_code").GetString());
        Assert.True(json.RootElement.GetProperty("requires_engineer_review").GetBoolean());
    }

    [Fact]
    public async Task Design_result_tools_cache_design_preferences_per_model_revision_for_server_owned_sessions_and_support_multi_frame_queries()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenUnsavedModel();
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.Analysis, [@"C:\Models"], @"C:\EtabsMcpData\design-code-cache-test.jsonl");
        var reader = new PreferencesReader();
        var tool = new DesignResultTools(
            new SteelGatewayServiceGatewayWrapper(new SteelGateway()).CreateService(session),
            new ResultPresentationService(),
            new ModelInspectionService(reader, session),
            new PermissionPolicy(OperatingMode.Analysis),
            new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), configuration));

        var first = await tool.GetSteelDesignSummary(frameNames: ["B1", "B2"], detail: ResultDetail.Compact);
        var second = await tool.GetSteelDesignSummary(frameName: "B1");

        Assert.NotEqual(true, first.IsError);
        Assert.NotEqual(true, second.IsError);
        // Process ownership != exclusive control of model state (AUD-17):
        // design preferences are read fresh on every call even for StartedByServer.
        Assert.Equal(2, reader.ReadCount);

        using var doc = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(first.Content)).Text);
        Assert.Equal("AISC 360-22", doc.RootElement.GetProperty("design_code").GetString());
        Assert.Equal("B2", doc.RootElement.GetProperty("table").GetProperty("rows")[0][0].GetString());

        session.MarkModelMutated();
        var afterMutation = await tool.GetSteelDesignSummary(frameName: "B1");
        Assert.NotEqual(true, afterMutation.IsError);
        Assert.Equal(3, reader.ReadCount);
    }

    [Fact]
    public async Task Design_result_tools_bypass_preference_and_result_caches_for_attached_sessions()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenUnsavedModel();
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.Analysis, [@"C:\Models"], @"C:\EtabsMcpData\design-code-attached-test.jsonl");
        var reader = new PreferencesReader();
        var steelGateway = new CountingSteelGateway();
        var tool = new DesignResultTools(
            new DesignResultsService(steelGateway, session),
            new ResultPresentationService(),
            new ModelInspectionService(reader, session),
            new PermissionPolicy(OperatingMode.Analysis),
            new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), configuration));

        var first = await tool.GetSteelDesignSummary(frameName: "B1");
        var second = await tool.GetSteelDesignSummary(frameName: "B1");

        Assert.NotEqual(true, first.IsError);
        Assert.NotEqual(true, second.IsError);
        Assert.Equal(2, reader.ReadCount);
        Assert.Equal(2, steelGateway.ReadCount);
    }

    private sealed class SteelGatewayServiceGatewayWrapper(IEtabsDesignGateway gateway)
    {
        public DesignResultsService CreateService(SessionStateMachine session) => new(gateway, session);
    }

    private sealed class SteelGateway : IEtabsDesignGateway
    {
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteelDesignSummary>>([new(
                frameName, "Beam", "W12X26", "No Messages", "COMB1", new(frameName == "B2" ? 0.95 : 0.82, "ratio"), new(0.1, "ratio"),
                new(0.7, "ratio"), new(0.02, "ratio"), "COMB1", new(0.3, "ratio"), "COMB2", new(0.01, "ratio"), false)]);

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class CountingSteelGateway : IEtabsDesignGateway
    {
        public int ReadCount { get; private set; }
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return Task.FromResult<IReadOnlyList<SteelDesignSummary>>([new(
                frameName, "Beam", "W12X26", "No Messages", "COMB1", new(0.82, "ratio"), new(0.1, "ratio"),
                new(0.7, "ratio"), new(0.02, "ratio"), "COMB1", new(0.3, "ratio"), "COMB2", new(0.01, "ratio"), false)]);
        }

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class PreferencesReader : IEtabsModelReader
    {
        public int ReadCount { get; private set; }
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return Task.FromResult(new ModelInspectionSnapshot(null!, null!, [], null!,
                DesignPreferences: new("ACI 318-19", "AISC 360-22", "AISC 360-22", "AISC 360-22")));
        }
    }

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
