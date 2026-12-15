using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Domain.Auditing;

namespace EtabsMcp.UnitTests;

public sealed class TelemetryAndAuditSanitizationTests
{
    [Fact]
    public void TelemetryContext_propagates_across_async_and_restores_previous_scope()
    {
        Assert.Null(TelemetryContext.Current);

        using (var outer = TelemetryContext.BeginScope("req-outer", "task-001"))
        {
            Assert.Same(outer, TelemetryContext.Current);
            outer.RecordQueueWait(12);
            outer.RecordComCall(25);
            outer.RecordComCall(15);
            outer.RecordCacheHit(false);
            outer.RecordFullSnapshot();
            outer.RecordTargetedRead();
            outer.RecordResultStoreHit();
            outer.RecordResultStoreMiss();
            outer.SetResultStoreEntries(7);
            outer.RecordRetry();
            outer.SetTimeoutOutcome("operation_timeout");
            outer.SetCancellationOutcome("none");
            outer.SetCompletionState("timed_out");

            using (var inner = TelemetryContext.BeginScope("req-inner", "task-002"))
            {
                Assert.Same(inner, TelemetryContext.Current);
                Assert.Equal("req-inner", inner.RequestId);
                Assert.Equal("task-002", inner.TaskId);
            }

            Assert.Same(outer, TelemetryContext.Current);
            var snapshot = outer.CaptureSnapshot();
            Assert.Equal("req-outer", snapshot.RequestId);
            Assert.Equal("task-001", snapshot.TaskId);
            Assert.Equal(12, snapshot.QueueWaitMs);
            Assert.Equal(40, snapshot.ComDurationMs);
            Assert.Equal(2, snapshot.ComCallCount);
            Assert.False(snapshot.CacheHit);
            Assert.Equal(1, snapshot.FullSnapshotCount);
            Assert.Equal(1, snapshot.TargetedReadCount);
            Assert.Equal(1, snapshot.ResultStoreHits);
            Assert.Equal(1, snapshot.ResultStoreMisses);
            Assert.Equal(7, snapshot.ResultStoreEntries);
            Assert.Equal(1, snapshot.RetryCount);
            Assert.Equal("operation_timeout", snapshot.TimeoutOutcome);
            Assert.Equal("none", snapshot.CancellationOutcome);
            Assert.Equal("timed_out", snapshot.CompletionState);
        }

        Assert.Null(TelemetryContext.Current);
    }

    [Theory]
    [InlineData("C:\\Users\\alice\\Documents\\TowerProject.edb")]
    [InlineData("/home/alice/models/secret.edb")]
    [InlineData("Please analyze my 40-story concrete tower for seismic loads")]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9")]
    [InlineData("confirm-98ab12cd")]
    [InlineData("tok_secret_12345")]
    [InlineData("sk-live-1234567890")]
    [InlineData("ghp_1234567890abcdef")]
    [InlineData("password=supersecret")]
    [InlineData("model.edb")]
    public void Sanitizer_rejects_sensitive_paths_prompts_tokens_and_credentials(string sensitiveValue)
    {
        Assert.Null(AuditTelemetrySanitizer.SanitizeIdentifier(sensitiveValue));
    }

    [Theory]
    [InlineData("req-a1b2c3d4e5f6")]
    [InlineData("task_42")]
    [InlineData("550e8400-e29b-41d4-a716-446655440000")]
    [InlineData("turn:12.3")]
    public void Sanitizer_accepts_safe_opaque_identifiers(string safeValue)
    {
        Assert.Equal(safeValue, AuditTelemetrySanitizer.SanitizeIdentifier(safeValue));
    }

    [Fact]
    public void TryExtractTaskId_supports_snake_and_camel_case_and_drops_sensitive_values()
    {
        var snake = new JsonObject { ["task_id"] = "task-123" };
        var camel = new JsonObject { ["taskId"] = "task_456" };
        var sensitive = new JsonObject { ["task_id"] = "C:\\Users\\secret\\tower.edb" };

        Assert.Equal("task-123", TelemetryContext.TryExtractTaskId(snake));
        Assert.Equal("task_456", TelemetryContext.TryExtractTaskId(camel));
        Assert.Null(TelemetryContext.TryExtractTaskId(sensitive));
        Assert.Null(TelemetryContext.TryExtractTaskId(null));
    }

    [Fact]
    public async Task JsonlAuditLog_omits_null_telemetry_fields_and_sanitizes_sensitive_values()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-mcp-telemetry-{Guid.NewGuid():N}");
        var path = Path.Combine(directory, "audit.jsonl");
        try
        {
            var audit = new JsonlAuditLog(path);

            // 1. Minimal record: nullable telemetry fields must be omitted.
            await audit.AppendAsync(new AuditRecord(
                DateTimeOffset.UtcNow,
                "session-min",
                "get_session_info",
                true,
                null,
                1,
                "r0"));

            // 2. Populated record with sensitive values injected into string telemetry fields.
            await audit.AppendAsync(new AuditRecord(
                DateTimeOffset.UtcNow,
                "session-full",
                "get_model_summary",
                true,
                null,
                42,
                "r1",
                RequestId: "C:\\secret\\tower.edb",
                TaskId: "Please design my secret building with token=abc",
                ResponseBytes: 512,
                QueueWaitMs: 3,
                ComDurationMs: 35,
                ComCallCount: 2,
                CacheHit: true,
                FullSnapshotCount: 0,
                TargetedReadCount: 1,
                ResultStoreHits: 4,
                ResultStoreMisses: 1,
                ResultStoreEntries: 10,
                TimeoutOutcome: "none",
                CancellationOutcome: "none",
                RetryCount: 0,
                CompletionState: "succeeded"));

            var lines = await File.ReadAllLinesAsync(path);
            Assert.Equal(2, lines.Length);

            using var minDoc = JsonDocument.Parse(lines[0]);
            Assert.False(minDoc.RootElement.TryGetProperty("request_id", out _));
            Assert.False(minDoc.RootElement.TryGetProperty("task_id", out _));
            Assert.False(minDoc.RootElement.TryGetProperty("response_bytes", out _));
            Assert.False(minDoc.RootElement.TryGetProperty("queue_wait_ms", out _));

            using var fullDoc = JsonDocument.Parse(lines[1]);
            Assert.False(fullDoc.RootElement.TryGetProperty("request_id", out _));
            Assert.False(fullDoc.RootElement.TryGetProperty("task_id", out _));
            Assert.Equal(512, fullDoc.RootElement.GetProperty("response_bytes").GetInt32());
            Assert.Equal(3, fullDoc.RootElement.GetProperty("queue_wait_ms").GetInt64());
            Assert.Equal(35, fullDoc.RootElement.GetProperty("com_duration_ms").GetInt64());
            Assert.Equal(2, fullDoc.RootElement.GetProperty("com_call_count").GetInt32());
            Assert.True(fullDoc.RootElement.GetProperty("cache_hit").GetBoolean());
            Assert.Equal(1, fullDoc.RootElement.GetProperty("targeted_read_count").GetInt32());
            Assert.Equal(4, fullDoc.RootElement.GetProperty("result_store_hits").GetInt32());
            Assert.Equal(1, fullDoc.RootElement.GetProperty("result_store_misses").GetInt32());
            Assert.Equal(10, fullDoc.RootElement.GetProperty("result_store_entries").GetInt32());
            Assert.Equal("succeeded", fullDoc.RootElement.GetProperty("completion_state").GetString());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
