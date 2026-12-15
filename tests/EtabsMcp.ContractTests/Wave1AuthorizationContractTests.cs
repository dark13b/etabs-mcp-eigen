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
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class Wave1AuthorizationContractTests
{
    [Fact]
    public async Task B4_InspectOnly_forbids_open_model_design_results_and_design_result_handles()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\tower.edb");

        var permissions = new PermissionPolicy(OperatingMode.InspectOnly);
        var config = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"audit-{Guid.NewGuid():N}.jsonl"));
        var executor = new ToolExecutor(new ServerSession(), session, new NoopAuditLog(), config);

        var connectionTools = new ConnectionTools(new ConnectionService(new FakeLifecycleGateway(), session), session, permissions, executor);
        var openResult = await connectionTools.OpenModel(@"C:\Models\other.edb", CancellationToken.None);
        Assert.True(openResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)openResult.Content[0]).Text, StringComparison.Ordinal);

        var designTools = new DesignResultTools(
            new DesignResultsService(new FakeDesignGateway(), session),
            new ResultPresentationService(),
            new ModelInspectionService(new FakeModelReader(), session),
            permissions,
            executor);
        var steelResult = await designTools.GetSteelDesignSummary("F1");
        Assert.True(steelResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)steelResult.Content[0]).Text, StringComparison.Ordinal);

        var store = new InMemoryResultStore(ResultStoreOptions.Default);
        var binding = new ResultBinding(session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.SteelDesign, null, session.Snapshot.DesignGeneration);
        var stored = store.Store<SteelDesignSummary>(binding, "frame:F1", []);
        var handleTools = new ResultHandleTools(store, session, new ResultPresentationService(), permissions, executor);
        var handleResult = await handleTools.GetResultPage(stored.ResultId);
        Assert.True(handleResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)handleResult.Content[0]).Text, StringComparison.Ordinal);
    }

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeLifecycleGateway : IEtabsGateway
    {
        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }

    private sealed class FakeModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
