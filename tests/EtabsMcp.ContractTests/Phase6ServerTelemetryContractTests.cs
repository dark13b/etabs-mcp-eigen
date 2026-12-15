using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;

namespace EtabsMcp.ContractTests;

public sealed class Phase6ServerTelemetryContractTests
{
    [Fact]
    public async Task GetSessionInfo_exposes_cumulative_real_runtime_telemetry_counters()
    {
        var serverSession = new ServerSession();
        var session = new SessionStateMachine();
        var audit = new InMemoryAuditLog();
        var config = EtabsMcpConfiguration.Create(OperatingMode.InspectOnly, [Path.GetTempPath()], Path.Combine(Path.GetTempPath(), "p6-contract-audit.jsonl"));
        var executor = new ToolExecutor(serverSession, session, audit, config);

        var res1 = await executor.ExecuteAsync("simulated_read", _ =>
        {
            TelemetryContext.Current?.RecordQueueWait(2);
            TelemetryContext.Current?.RecordComCall(15);
            TelemetryContext.Current?.RecordNativeOapiCall();
            TelemetryContext.Current?.RecordNativeOapiCall();
            TelemetryContext.Current?.RecordNativeOapiCall();
            return Task.FromResult<object>(new { ok = true });
        }, CancellationToken.None);
        Assert.False(res1.IsError);

        var tools = new ConnectionTools(
            new ConnectionService(new NoOpGateway(), session, new PathAllowlist([Path.GetTempPath()])),
            session,
            new PermissionPolicy(OperatingMode.InspectOnly),
            executor,
            serverSession);

        var infoResult = await tools.GetSessionInfo(CancellationToken.None);
        Assert.False(infoResult.IsError);

        var text = ((ModelContextProtocol.Protocol.TextContentBlock)infoResult.Content[0]).Text;
        using var doc = JsonDocument.Parse(text);
        var rt = doc.RootElement.GetProperty("runtime_telemetry");
        Assert.Equal(1, rt.GetProperty("total_mcp_calls").GetInt64());
        Assert.Equal(1, rt.GetProperty("total_sta_dispatches").GetInt64());
        Assert.Equal(3, rt.GetProperty("total_native_oapi_calls").GetInt64());
        Assert.Equal(15, rt.GetProperty("total_com_duration_ms").GetInt64());
        Assert.Equal(2, rt.GetProperty("total_queue_wait_ms").GetInt64());
        Assert.True(rt.GetProperty("total_response_bytes").GetInt64() > 0);
    }

    private sealed class InMemoryAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoOpGateway : IEtabsGateway
    {
        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
