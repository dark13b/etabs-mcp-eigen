using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Units;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class ToolResponseContractTests
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    [Fact]
    public async Task Native_success_result_contains_only_business_text_and_operational_meta()
    {
        var response = await CreateExecutor().ExecuteAsync(
            "get_session_info",
            _ => Task.FromResult<object>(new { version = "22.7.0" }),
            CancellationToken.None);

        Assert.False(response.IsError);
        Assert.Null(response.StructuredContent);
        var text = Assert.Single(response.Content.OfType<TextContentBlock>()).Text;
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;

        Assert.Equal("22.7.0", root.GetProperty("version").GetString());
        Assert.False(root.TryGetProperty("success", out _));
        Assert.False(root.TryGetProperty("data", out _));
        Assert.False(root.TryGetProperty("meta", out _));
        Assert.False(root.TryGetProperty("schema_version", out _));
        Assert.DoesNotContain("session-1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("duration_ms", text, StringComparison.Ordinal);

        var resultMeta = response.Meta ?? throw new InvalidOperationException("Native result metadata was missing.");
        var metadata = Assert.IsType<JsonObject>(resultMeta["com.github.dark13b/etabs-mcp"]);
        Assert.False(string.IsNullOrWhiteSpace(metadata["session_id"]!.GetValue<string>()));
        Assert.Equal("r0", metadata["model_revision"]!.GetValue<string>());
        Assert.InRange(metadata["duration_ms"]!.GetValue<long>(), 0, long.MaxValue);
        Assert.Equal("kN-m-C", metadata["units_system"]!.GetValue<string>());
        Assert.IsType<JsonArray>(metadata["warnings"]);
    }

    [Fact]
    public async Task Native_error_result_uses_is_error_and_preserves_recovery_contract()
    {
        var response = await CreateExecutor().ExecuteAsync(
            "get_model_summary",
            _ => throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS model is open."),
            CancellationToken.None);

        Assert.True(response.IsError);
        var text = Assert.Single(response.Content.OfType<TextContentBlock>()).Text;
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;

        Assert.Equal("NO_MODEL_OPEN", root.GetProperty("code").GetString());
        Assert.Equal("No ETABS model is open.", root.GetProperty("message").GetString());
        Assert.True(root.GetProperty("recoverable").GetBoolean());
        Assert.Equal("Open a model, then retry.", root.GetProperty("suggested_action").GetString());
        Assert.False(root.TryGetProperty("success", out _));
        Assert.False(root.TryGetProperty("error", out _));
        Assert.False(root.TryGetProperty("schema_version", out _));
        Assert.Null(response.StructuredContent);
    }

    [Fact]
    public void Tool_error_optional_etabs_provenance_remains_serializable()
    {
        var error = new ToolError("ETABS_ERROR", "The ETABS operation failed.", true, "Retry.",
            EtabsReturnCode: 17, EtabsFunction: "SapModel.Analyze.RunAnalysis", Operation: "run_analysis", OperationId: "op-1");

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(error, JsonOptions));
        Assert.Equal(17, json.RootElement.GetProperty("etabs_return_code").GetInt32());
        Assert.Equal("SapModel.Analyze.RunAnalysis", json.RootElement.GetProperty("etabs_function").GetString());
        Assert.Equal("run_analysis", json.RootElement.GetProperty("operation").GetString());
        Assert.Equal("op-1", json.RootElement.GetProperty("operation_id").GetString());
    }

    [Theory]
    [InlineData(EngineeringUnit.Kilonewton, "kN")]
    [InlineData(EngineeringUnit.KilonewtonMeter, "kN-m")]
    [InlineData(EngineeringUnit.Meter, "m")]
    [InlineData(EngineeringUnit.Millimeter, "mm")]
    [InlineData(EngineeringUnit.Megapascal, "MPa")]
    [InlineData(EngineeringUnit.KilonewtonPerSquareMeter, "kN/m2")]
    public void Quantity_units_serialize_as_fixed_symbols(EngineeringUnit unit, string symbol)
    {
        var json = JsonSerializer.Serialize(new Quantity(12.5, unit), JsonOptions);
        using var document = JsonDocument.Parse(json);

        Assert.Equal(12.5, document.RootElement.GetProperty("value").GetDouble());
        Assert.Equal(symbol, document.RootElement.GetProperty("unit").GetString());
    }

    private static ToolExecutor CreateExecutor()
    {
        var configuration = EtabsMcpConfiguration.Create(
            EtabsMcp.Domain.Security.OperatingMode.InspectOnly,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl");

        return new ToolExecutor(new ServerSession(), new SessionStateMachine(), new DiscardAuditLog(), configuration);
    }

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
