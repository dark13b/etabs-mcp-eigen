using System.Text;
using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class ToolExecutorResponseSizeTests
{
    [Fact]
    public async Task Response_exceeding_configured_utf8_ceiling_returns_native_error_without_data()
    {
        var response = await CreateExecutor(maxStructuredResponseBytes: 1_024).ExecuteAsync(
            "list_frames",
            _ => Task.FromResult<object>(new { model_derived_text = new string('x', 2_048) }),
            CancellationToken.None);

        Assert.True(response.IsError);
        using var json = ParseText(response);
        Assert.Equal("RESPONSE_TOO_LARGE", json.RootElement.GetProperty("code").GetString());
        Assert.False(json.RootElement.TryGetProperty("data", out _));
        Assert.Null(response.StructuredContent);
    }

    [Fact]
    public async Task Response_within_configured_utf8_ceiling_preserves_native_success_text()
    {
        var response = await CreateExecutor(maxStructuredResponseBytes: 1_024).ExecuteAsync(
            "get_session_info",
            _ => Task.FromResult<object>(new { model_derived_text = "safe" }),
            CancellationToken.None);

        Assert.False(response.IsError);
        using var json = ParseText(response);
        Assert.Equal("safe", json.RootElement.GetProperty("model_derived_text").GetString());
        Assert.False(json.RootElement.TryGetProperty("success", out _));
        Assert.False(json.RootElement.TryGetProperty("data", out _));
        Assert.Null(response.StructuredContent);
    }

    [Fact]
    public async Task Multibyte_utf8_content_below_the_character_ceiling_is_rejected_by_the_byte_ceiling()
    {
        var executor = CreateExecutor(maxStructuredResponseBytes: 1_024);
        var modelText = new string('\u20ac', 600);

        var response = await executor.ExecuteAsync(
            "list_frames",
            _ => Task.FromResult<object>(new { model_derived_text = modelText }),
            CancellationToken.None);

        Assert.True(modelText.Length < 1_024);
        Assert.True(response.IsError);
        Assert.Equal("RESPONSE_TOO_LARGE", ParseText(response).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Oversized_expected_error_is_replaced_without_its_original_text()
    {
        var originalText = new string('e', 2_048);

        var response = await CreateExecutor(maxStructuredResponseBytes: 1_024).ExecuteAsync(
            "list_frames",
            _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, originalText),
            CancellationToken.None);

        AssertOversizedError(response, originalText);
    }

    [Fact]
    public async Task Oversized_unexpected_error_is_replaced_without_internal_detail()
    {
        var originalText = new string('u', 2_048);

        var response = await CreateExecutor(maxStructuredResponseBytes: 1_024).ExecuteAsync(
            "list_frames",
            _ => throw new InvalidOperationException(originalText),
            CancellationToken.None);

        Assert.True(response.IsError);
        using var json = ParseText(response);
        Assert.Equal("INTERNAL_ERROR", json.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain(originalText, json.RootElement.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Response_too_large_error_text_fits_the_minimum_configured_limit()
    {
        var maximumBytes = EtabsMcpConfiguration.MinimumMaxStructuredResponseBytes;
        var response = await CreateExecutor(maximumBytes).ExecuteAsync(
            "list_frames",
            _ => Task.FromResult<object>(new { model_derived_text = new string('x', 2_048) }),
            CancellationToken.None);

        Assert.Equal("RESPONSE_TOO_LARGE", ParseText(response).RootElement.GetProperty("code").GetString());
        Assert.InRange(Encoding.UTF8.GetByteCount(Assert.Single(response.Content.OfType<TextContentBlock>()).Text), 1, maximumBytes);
    }

    private static ToolExecutor CreateExecutor(int maxStructuredResponseBytes)
    {
        var configuration = EtabsMcpConfiguration.Create(
            EtabsMcp.Domain.Security.OperatingMode.InspectOnly,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            maxStructuredResponseBytes);

        return new ToolExecutor(new ServerSession(), new SessionStateMachine(), new DiscardAuditLog(), configuration);
    }

    private static void AssertOversizedError(CallToolResult response, string originalText)
    {
        Assert.True(response.IsError);
        using var json = ParseText(response);
        Assert.Equal("RESPONSE_TOO_LARGE", json.RootElement.GetProperty("code").GetString());
        Assert.Equal("Use narrower filters or pagination; export large results instead.", json.RootElement.GetProperty("suggested_action").GetString());
        Assert.DoesNotContain(originalText, json.RootElement.ToString(), StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(Assert.Single(response.Content.OfType<TextContentBlock>()).Text), 1, 1_024);
        Assert.False(json.RootElement.TryGetProperty("data", out _));
    }

    private static JsonDocument ParseText(CallToolResult response) =>
        JsonDocument.Parse(Assert.Single(response.Content.OfType<TextContentBlock>()).Text);

    private sealed class DiscardAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
