using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Application.Session;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.Server.Runtime;

public sealed class ToolExecutor(
    ServerSession serverSession,
    SessionStateMachine session,
    IAuditLog auditLog,
    EtabsMcpConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    public async Task<CallToolResult> ExecuteAsync(
        string operationName,
        Func<CancellationToken, Task<object>> operation,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        using var ownedScope = TelemetryContext.Current is null ? TelemetryContext.BeginScope() : null;
        var scope = TelemetryContext.Current;
        try
        {
            var data = await operation(cancellationToken).ConfigureAwait(false);
            return await CompleteResponseAsync(operationName, data, false, null, "succeeded", stopwatch, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (EtabsMcpException exception)
        {
            var completionState = "failed";
            if (exception.Code == ErrorCode.OperationTimeout)
            {
                scope?.SetTimeoutOutcome("operation_timeout");
                completionState = "timed_out";
            }
            else if (exception.Code == ErrorCode.UncertainMutationState)
            {
                scope?.SetTimeoutOutcome("uncertain_mutation_state");
                completionState = "uncertain_mutation_state";
            }

            var error = new ToolError(
                ToWireCode(exception.Code),
                exception.Message,
                IsRecoverable(exception.Code),
                SuggestedAction(exception.Code));
            return await CompleteResponseAsync(operationName, error, true, error.Code, completionState, stopwatch, scope, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var completionState = "failed";
            if (exception is OperationCanceledException || cancellationToken.IsCancellationRequested)
            {
                scope?.SetCancellationOutcome("cancelled");
                completionState = "cancelled";
            }

            var error = new ToolError("INTERNAL_ERROR", "The server encountered an unexpected local error.", true,
                "Inspect the ETABS window and server audit log, then retry after resolving the reported local error.");
            return await CompleteResponseAsync(operationName, error, true, error.Code, completionState, stopwatch, scope, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<CallToolResult> CompleteResponseAsync(
        string operationName,
        object payload,
        bool isError,
        string? errorCode,
        string completionState,
        Stopwatch stopwatch,
        TelemetryScope? scope,
        CancellationToken cancellationToken)
    {
        var serializeStart = Stopwatch.GetTimestamp();
        var text = JsonSerializer.Serialize(payload, JsonOptions);
        var responseBytes = Encoding.UTF8.GetByteCount(text);
        if (responseBytes > configuration.MaxStructuredResponseBytes)
        {
            var oversizedError = CreateResponseTooLargeError();
            payload = oversizedError;
            isError = true;
            errorCode = oversizedError.Code;
            completionState = "response_too_large";
            text = JsonSerializer.Serialize(payload, JsonOptions);
            responseBytes = Encoding.UTF8.GetByteCount(text);
        }
        else if (responseBytes > configuration.MaxModelVisibleResponseBytes)
        {
            var budgetError = CreateModelVisibleBudgetExceededError(responseBytes);
            payload = budgetError;
            isError = true;
            errorCode = budgetError.Code;
            completionState = "response_too_large";
            text = JsonSerializer.Serialize(payload, JsonOptions);
            responseBytes = Encoding.UTF8.GetByteCount(text);
        }

        scope?.RecordSerializationDuration((long)Stopwatch.GetElapsedTime(serializeStart).TotalMilliseconds);
        scope?.SetCompletionState(completionState);

        var telemetrySnapshot = scope?.CaptureSnapshot();
        serverSession.RecordToolExecution(telemetrySnapshot, responseBytes);

        await WriteAuditAsync(
            operationName,
            !isError,
            errorCode,
            stopwatch.ElapsedMilliseconds,
            responseBytes,
            completionState,
            telemetrySnapshot,
            cancellationToken.IsCancellationRequested ? CancellationToken.None : cancellationToken).ConfigureAwait(false);

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = text }],
            IsError = isError,
            Meta = CreateMeta(stopwatch.ElapsedMilliseconds)
        };
    }

    private ToolError CreateResponseTooLargeError() => new(
        ToWireCode(ErrorCode.ResponseTooLarge),
        $"Structured response exceeds the configured {configuration.MaxStructuredResponseBytes}-byte limit.",
        IsRecoverable(ErrorCode.ResponseTooLarge),
        SuggestedAction(ErrorCode.ResponseTooLarge));

    private ToolError CreateModelVisibleBudgetExceededError(int actualBytes) => new(
        ToWireCode(ErrorCode.ResponseTooLarge),
        $"Structured response ({actualBytes} bytes) exceeds the configured {configuration.MaxModelVisibleResponseBytes}-byte model-visible context budget.",
        IsRecoverable(ErrorCode.ResponseTooLarge),
        "Reduce payload size using detail=summary, detail=compact, limit, fields projection, or paginate with get_result_page.");

    private Task WriteAuditAsync(
        string operationName,
        bool success,
        string? errorCode,
        long durationMs,
        int responseBytes,
        string completionState,
        TelemetrySnapshot? telemetry,
        CancellationToken cancellationToken) =>
        auditLog.AppendAsync(new AuditRecord(
            DateTimeOffset.UtcNow,
            serverSession.Id,
            operationName,
            success,
            errorCode,
            durationMs,
            session.Snapshot.ModelRevision,
            RequestId: telemetry?.RequestId,
            TaskId: telemetry?.TaskId,
            ResponseBytes: responseBytes,
            QueueWaitMs: telemetry?.QueueWaitMs,
            ComDurationMs: telemetry?.ComDurationMs,
            ComCallCount: telemetry?.ComCallCount,
            CacheHit: telemetry?.CacheHit,
            FullSnapshotCount: telemetry?.FullSnapshotCount,
            TargetedReadCount: telemetry?.TargetedReadCount,
            ResultStoreHits: telemetry?.ResultStoreHits,
            ResultStoreMisses: telemetry?.ResultStoreMisses,
            ResultStoreEntries: telemetry?.ResultStoreEntries,
            TimeoutOutcome: telemetry?.TimeoutOutcome,
            CancellationOutcome: telemetry?.CancellationOutcome,
            RetryCount: telemetry?.RetryCount,
            CompletionState: telemetry?.CompletionState ?? completionState,
            NativeOapiCallCount: telemetry?.NativeOapiCallCount,
            SerializationDurationMs: telemetry?.SerializationDurationMs,
            ReadStrategy: telemetry?.ReadStrategy), cancellationToken);

    private JsonObject CreateMeta(long durationMs) => new()
    {
        ["com.github.dark13b/etabs-mcp"] = new JsonObject
        {
            ["session_id"] = serverSession.Id,
            ["model_revision"] = session.Snapshot.ModelRevision,
            ["duration_ms"] = durationMs,
            ["units_system"] = "kN-m-C",
            ["warnings"] = new JsonArray()
        }
    };

    private static string ToWireCode(ErrorCode code)
    {
        var name = code.ToString();
        var result = new System.Text.StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index]))
            {
                result.Append('_');
            }

            result.Append(char.ToUpperInvariant(name[index]));
        }

        return result.ToString();
    }

    private static bool IsRecoverable(ErrorCode code) => code is not ErrorCode.EtabsVersionUnsupported;

    private static string SuggestedAction(ErrorCode code) => code switch
    {
        ErrorCode.NoModelOpen => "Open a model, then retry.",
        ErrorCode.OperationTimeout => "Check the ETABS window for a modal dialog, resolve it, then retry.",
        ErrorCode.ModeForbidsOperation => "Disconnect instead, or use an authorized stronger-control workflow.",
        ErrorCode.ConfirmationRequired => "Use the confirmation-token workflow, then retry with the issued token.",
        ErrorCode.ConfirmationExpired => "Preview the change set again to issue a fresh confirmation token.",
        ErrorCode.ModelLocked => "Unlock the ETABS model, then preview the change set again.",
        ErrorCode.ResponseTooLarge => "Use narrower filters or pagination; export large results instead.",
        ErrorCode.QueueCapacityExceeded => "Reduce concurrent tool calls and retry once earlier ETABS operations complete.",
        ErrorCode.MultipleEtabsInstances => "Close every ETABS instance except the one you want to use, or call attach_to_etabs with an explicit processId (and optional expectedStartTimeUtc).",
        ErrorCode.UncertainMutationState => "Inspect the ETABS model state or restore the latest backup via restore_backup before issuing further mutations.",
        ErrorCode.InvalidIdentifier => "Provide a valid, non-empty identifier without control characters or unsupported length, then retry.",
        _ => "Check ETABS status and retry when the reported condition is resolved."
    };
}
