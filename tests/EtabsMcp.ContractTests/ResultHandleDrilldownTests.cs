using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class ResultHandleDrilldownTests
{
    [Fact]
    public async Task Handle_drilldown_uses_the_stored_result_without_an_etabs_read_path()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenUnsavedModel();
        session.StartAnalysis();
        session.CompleteAnalysis();

        var store = new InMemoryResultStore();
        var binding = new ResultBinding(
            session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.FrameForces,
            session.Snapshot.AnalysisGeneration);
        var stored = store.Store(binding, "frame:F1", [Frame("F1", -200), Frame("F2", 50)]);
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.Analysis, [@"C:\Models"], @"C:\EtabsMcpData\drilldown-test.jsonl");
        var executor = new ToolExecutor(new ServerSession(), session, new DiscardAuditLog(), configuration);
        var tool = new ResultHandleTools(
            store, session, new ResultPresentationService(), new PermissionPolicy(OperatingMode.Analysis), executor);

        var response = await tool.GetResultPage(
            stored.ResultId, ResultDetail.Compact, null, 25,
            ["object_name", "case", "m3"],
            new ResultFilter(ObjectName: "f1"), "m3", ResultRank.MaxAbs, 1);

        Assert.NotEqual(true, response.IsError);
        using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(response.Content)).Text);
        Assert.Equal(1, store.Diagnostics.EntryCount);
        Assert.Equal(1, json.RootElement.GetProperty("total").GetInt32());
    }

    private static FrameForceResult Frame(string name, double m3) => new(
        name, new(0, "m"), $"E-{name}", new(0, "m"), "EQX", "Step", 1,
        new(1, "kN"), new(2, "kN"), new(3, "kN"), new(4, "kN-m"), new(5, "kN-m"), new(m3, "kN-m"));

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
