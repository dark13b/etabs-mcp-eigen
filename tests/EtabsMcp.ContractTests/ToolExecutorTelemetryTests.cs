using System.Text;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class ToolExecutorTelemetryTests
{
    [Fact]
    public async Task ExecuteAsync_records_telemetry_in_audit_only_and_keeps_model_visible_text_clean()
    {
        var audit = new CaptureAuditLog();
        var executor = CreateExecutor(audit);

        using var scope = TelemetryContext.BeginScope("req-test-1", "task-99");
        var result = await executor.ExecuteAsync("get_model_summary", _ =>
        {
            TelemetryContext.Current!.RecordQueueWait(4);
            TelemetryContext.Current.RecordComCall(18);
            TelemetryContext.Current.RecordCacheHit(true);
            TelemetryContext.Current.RecordTargetedRead();
            return Task.FromResult<object>(new { connected = true });
        }, CancellationToken.None);

        var text = Assert.Single(result.Content.OfType<TextContentBlock>()).Text;
        Assert.Equal("{\"connected\":true}", text);
        Assert.DoesNotContain("request_id", text);
        Assert.DoesNotContain("queue_wait_ms", text);
        Assert.DoesNotContain("task-99", text);

        var record = Assert.Single(audit.Records);
        Assert.True(record.Success);
        Assert.Equal("req-test-1", record.RequestId);
        Assert.Equal("task-99", record.TaskId);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), record.ResponseBytes);
        Assert.Equal(4, record.QueueWaitMs);
        Assert.Equal(18, record.ComDurationMs);
        Assert.Equal(1, record.ComCallCount);
        Assert.True(record.CacheHit);
        Assert.Equal(1, record.TargetedReadCount);
        Assert.Equal("succeeded", record.CompletionState);
    }

    [Fact]
    public async Task ExecuteAsync_records_timeout_and_cancellation_outcomes_in_audit()
    {
        var audit = new CaptureAuditLog();
        var executor = CreateExecutor(audit);

        var timeoutResult = await executor.ExecuteAsync("get_story_drifts", _ =>
            Task.FromException<object>(new EtabsMcpException(ErrorCode.OperationTimeout, "Timed out.")),
            CancellationToken.None);
        Assert.True(timeoutResult.IsError);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelResult = await executor.ExecuteAsync("get_frame_forces", token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<object>(new { });
        }, cts.Token);
        Assert.True(cancelResult.IsError);

        Assert.Equal(2, audit.Records.Count);
        Assert.Equal("operation_timeout", audit.Records[0].TimeoutOutcome);
        Assert.Equal("timed_out", audit.Records[0].CompletionState);
        Assert.NotNull(audit.Records[0].RequestId);

        Assert.Equal("cancelled", audit.Records[1].CancellationOutcome);
        Assert.Equal("cancelled", audit.Records[1].CompletionState);
    }

    private static ToolExecutor CreateExecutor(IAuditLog auditLog)
    {
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [Path.GetTempPath()],
            Path.Combine(Path.GetTempPath(), "audit-telemetry-test.jsonl"));
        return new ToolExecutor(new ServerSession(), new SessionStateMachine(), auditLog, configuration);
    }

    private sealed class CaptureAuditLog : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];

        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
