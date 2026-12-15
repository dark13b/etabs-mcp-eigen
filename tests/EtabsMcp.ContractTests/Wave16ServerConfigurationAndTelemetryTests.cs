using System.Text.Json.Nodes;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using Microsoft.Extensions.Configuration;

namespace EtabsMcp.ContractTests;

public sealed class Wave16ServerConfigurationAndTelemetryTests
{
    // =========================================================================
    // AUD-12: MaxModelVisibleResponseBytes configuration binding
    // =========================================================================

    [Fact]
    public void AUD12_BuildConfiguration_binds_valid_MaxModelVisibleResponseBytes()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = "16384"
            })
            .Build();

        var resolved = Program.BuildConfiguration(config);

        Assert.Equal(16_384, resolved.MaxModelVisibleResponseBytes);
    }

    [Theory]
    [InlineData("not-an-integer")]
    [InlineData("16384.5")]
    [InlineData("999999999999999")]
    public void AUD12_BuildConfiguration_rejects_invalid_MaxModelVisibleResponseBytes(string rawValue)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = rawValue
            })
            .Build();

        Assert.Throws<InvalidOperationException>(() => Program.BuildConfiguration(config));
    }

    [Fact]
    public void AUD12_BuildConfiguration_enforces_minimum_MaxModelVisibleResponseBytes()
    {
        var atMinimum = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = EtabsMcpConfiguration.MinimumMaxModelVisibleResponseBytes.ToString()
            })
            .Build();

        var resolvedMin = Program.BuildConfiguration(atMinimum);
        Assert.Equal(EtabsMcpConfiguration.MinimumMaxModelVisibleResponseBytes, resolvedMin.MaxModelVisibleResponseBytes);

        var belowMinimum = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = (EtabsMcpConfiguration.MinimumMaxModelVisibleResponseBytes - 1).ToString()
            })
            .Build();

        Assert.Throws<ArgumentOutOfRangeException>(() => Program.BuildConfiguration(belowMinimum));
    }

    [Fact]
    public void AUD12_BuildConfiguration_enforces_maximum_equal_to_MaxStructuredResponseBytes()
    {
        var atMaximum = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxStructuredResponseBytes"] = "32768",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = "32768"
            })
            .Build();

        var resolvedMax = Program.BuildConfiguration(atMaximum);
        Assert.Equal(32_768, resolvedMax.MaxModelVisibleResponseBytes);

        var aboveMaximum = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                ["EtabsMcp:MaxStructuredResponseBytes"] = "32768",
                ["EtabsMcp:MaxModelVisibleResponseBytes"] = "32769"
            })
            .Build();

        Assert.Throws<ArgumentOutOfRangeException>(() => Program.BuildConfiguration(aboveMaximum));
    }

    [Fact]
    public void AUD12_BuildConfiguration_overrides_env_var_and_default_when_configured_via_IConfiguration()
    {
        var priorEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar);
        var priorConfigEnv = Environment.GetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar, "24576");
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar, null);

            var configWithOverride = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12",
                    ["EtabsMcp:MaxModelVisibleResponseBytes"] = "8192"
                })
                .Build();

            var overridden = Program.BuildConfiguration(configWithOverride);
            Assert.Equal(8_192, overridden.MaxModelVisibleResponseBytes);

            // When omitted from IConfiguration, env var fallback still applies.
            var configWithoutOverride = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["EtabsMcp:DataRoot"] = @"C:\Temp\EtabsMcpAud12"
                })
                .Build();

            var fromEnv = Program.BuildConfiguration(configWithoutOverride);
            Assert.Equal(24_576, fromEnv.MaxModelVisibleResponseBytes);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesEnvVar, priorEnv);
            Environment.SetEnvironmentVariable(EtabsMcpConfiguration.MaxModelVisibleResponseBytesConfigEnvVar, priorConfigEnv);
        }
    }

    // =========================================================================
    // TEL-1: Task correlation telemetry through supported request metadata
    // =========================================================================

    [Theory]
    [InlineData("task_id", "task-corr-001", false)]
    [InlineData("taskId", "task-corr-002", false)]
    [InlineData("task_id", "task-corr-003", true)]
    [InlineData("taskId", "task-corr-004", true)]
    public async Task TEL1_CallToolTelemetryScope_propagates_host_task_id_from_meta_to_AuditRecord(
        string key,
        string expectedTaskId,
        bool namespaced)
    {
        var audit = new CapturingAuditLog();
        var executor = CreateExecutor(audit);

        var meta = namespaced
            ? new JsonObject
            {
                [TelemetryContext.ExtensionMetaNamespace] = new JsonObject { [key] = expectedTaskId }
            }
            : new JsonObject { [key] = expectedTaskId };

        using (Program.BeginCallToolTelemetryScope(meta, jsonRpcRequestId: "rpc-42"))
        {
            await executor.ExecuteAsync("get_session_info", _ => Task.FromResult<object>(new { ok = true }), CancellationToken.None);
        }

        Assert.Single(audit.Records);
        Assert.Equal(expectedTaskId, audit.Records[0].TaskId);
        Assert.Equal("rpc-42", audit.Records[0].RequestId);
    }

    [Fact]
    public async Task TEL1_CallToolTelemetryScope_never_invents_or_infers_missing_or_sensitive_task_id()
    {
        var audit = new CapturingAuditLog();
        var executor = CreateExecutor(audit);

        // 1. Null _meta
        using (Program.BeginCallToolTelemetryScope(null, jsonRpcRequestId: "rpc-1"))
        {
            await executor.ExecuteAsync("get_session_info", _ => Task.FromResult<object>(new { ok = true }), CancellationToken.None);
        }

        // 2. Empty _meta
        using (Program.BeginCallToolTelemetryScope(new JsonObject(), jsonRpcRequestId: "rpc-2"))
        {
            await executor.ExecuteAsync("get_session_info", _ => Task.FromResult<object>(new { ok = true }), CancellationToken.None);
        }

        // 3. Secret-like task_id rejected by sanitizer (must remain null, never invented)
        using (Program.BeginCallToolTelemetryScope(new JsonObject { ["task_id"] = "sk-live-secret-1234" }, jsonRpcRequestId: "rpc-3"))
        {
            await executor.ExecuteAsync("get_session_info", _ => Task.FromResult<object>(new { ok = true }), CancellationToken.None);
        }

        Assert.Equal(3, audit.Records.Count);
        Assert.All(audit.Records, record => Assert.Null(record.TaskId));
        Assert.Equal("rpc-1", audit.Records[0].RequestId);
        Assert.Equal("rpc-2", audit.Records[1].RequestId);
        Assert.Equal("rpc-3", audit.Records[2].RequestId);
    }

    private static ToolExecutor CreateExecutor(CapturingAuditLog audit)
    {
        var config = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models"],
            @"C:\Temp\audit.jsonl");
        return new ToolExecutor(new ServerSession(), new SessionStateMachine(), audit, config);
    }

    private sealed class CapturingAuditLog : IAuditLog
    {
        public List<AuditRecord> Records { get; } = [];
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }
}
