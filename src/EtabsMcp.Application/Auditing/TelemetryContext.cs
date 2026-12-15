using System.Text.Json.Nodes;
using EtabsMcp.Domain.Auditing;

namespace EtabsMcp.Application.Auditing;

/// <summary>
/// Lightweight, zero-dependency, non-sensitive telemetry context propagated via AsyncLocal
/// for the lifetime of a single MCP tool execution. All recorded fields are strictly
/// numeric counters/timings or allowlisted opaque identifiers and are written only to
/// audit.jsonl — never to model-visible tool responses.
/// </summary>
public static class TelemetryContext
{
    private static readonly AsyncLocal<TelemetryScope?> CurrentScope = new();

    public static TelemetryScope? Current => CurrentScope.Value;

    public static TelemetryScope BeginScope(string? requestId = null, string? taskId = null)
    {
        var previous = CurrentScope.Value;
        var scope = new TelemetryScope(previous, requestId, taskId);
        CurrentScope.Value = scope;
        return scope;
    }

    public const string ExtensionMetaNamespace = "com.github.dark13b/etabs-mcp";

    /// <summary>
    /// Extracts an optional, sanitized task identifier from host-supplied MCP _meta.
    /// Checks top-level <c>task_id</c>/<c>taskId</c> and namespaced
    /// <c>com.github.dark13b/etabs-mcp</c> metadata.
    /// Returns null if absent or if the value fails non-sensitive identifier validation.
    /// Never invents or infers a missing host task identifier.
    /// </summary>
    public static string? TryExtractTaskId(JsonObject? meta)
    {
        if (meta is null)
        {
            return null;
        }

        var direct = TryExtractSanitizedString(meta, "task_id", "taskId");
        if (direct is not null)
        {
            return direct;
        }

        if (meta[ExtensionMetaNamespace] is JsonObject namespaced)
        {
            return TryExtractSanitizedString(namespaced, "task_id", "taskId");
        }

        return null;
    }

    /// <summary>
    /// Extracts an optional, sanitized request identifier from host-supplied MCP _meta
    /// (falling back to the JSON-RPC request id when provided). Returns null if absent or invalid.
    /// </summary>
    public static string? TryExtractRequestId(JsonObject? meta, string? jsonRpcRequestId = null)
    {
        if (meta is not null)
        {
            var direct = TryExtractSanitizedString(meta, "request_id", "requestId");
            if (direct is not null)
            {
                return direct;
            }

            if (meta[ExtensionMetaNamespace] is JsonObject namespaced)
            {
                var scoped = TryExtractSanitizedString(namespaced, "request_id", "requestId");
                if (scoped is not null)
                {
                    return scoped;
                }
            }
        }

        return AuditTelemetrySanitizer.SanitizeIdentifier(jsonRpcRequestId);
    }

    private static string? TryExtractSanitizedString(JsonObject obj, string snakeKey, string camelKey)
    {
        if (obj[snakeKey] is JsonValue direct && direct.TryGetValue<string>(out var directValue))
        {
            return AuditTelemetrySanitizer.SanitizeIdentifier(directValue);
        }

        if (obj[camelKey] is JsonValue camel && camel.TryGetValue<string>(out var camelValue))
        {
            return AuditTelemetrySanitizer.SanitizeIdentifier(camelValue);
        }

        return null;
    }

    public static IDisposable PushExistingScope(TelemetryScope? scope)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new ScopeRestorer(previous);
    }

    internal static void Restore(TelemetryScope? previous) => CurrentScope.Value = previous;

    private sealed class ScopeRestorer(TelemetryScope? previous) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CurrentScope.Value = previous;
        }
    }
}

public sealed class TelemetryScope : IDisposable
{
    private readonly TelemetryScope? previous;
    private readonly object sync = new();
    private bool disposed;

    private string? requestId;
    private string? taskId;
    private long? queueWaitMs;
    private long? comDurationMs;
    private int? comCallCount;
    private bool? cacheHit;
    private int? fullSnapshotCount;
    private int? targetedReadCount;
    private int? resultStoreHits;
    private int? resultStoreMisses;
    private int? resultStoreEntries;
    private string? timeoutOutcome;
    private string? cancellationOutcome;
    private int? retryCount;
    private string? completionState;
    private int? nativeOapiCallCount;
    private long? serializationDurationMs;
    private string? readStrategy;

    internal TelemetryScope(TelemetryScope? previous, string? requestId, string? taskId)
    {
        this.previous = previous;
        this.requestId = AuditTelemetrySanitizer.SanitizeIdentifier(requestId)
            ?? $"req-{Guid.NewGuid():N}"[..20];
        this.taskId = AuditTelemetrySanitizer.SanitizeIdentifier(taskId);
    }

    public string? RequestId
    {
        get { lock (sync) return requestId; }
    }

    public string? TaskId
    {
        get { lock (sync) return taskId; }
    }

    public void SetRequestId(string? value)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeIdentifier(value);
        if (sanitized is not null)
        {
            lock (sync) requestId = sanitized;
        }
    }

    public void SetTaskId(string? value)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeIdentifier(value);
        lock (sync) taskId = sanitized;
    }

    public void RecordQueueWait(long durationMs)
    {
        if (durationMs < 0) return;
        lock (sync) queueWaitMs = (queueWaitMs ?? 0) + durationMs;
    }

    public void RecordComCall(long durationMs)
    {
        var safeMs = Math.Max(0, durationMs);
        lock (sync)
        {
            comDurationMs = (comDurationMs ?? 0) + safeMs;
            comCallCount = (comCallCount ?? 0) + 1;
        }
    }

    public void RecordCacheHit(bool hit)
    {
        lock (sync) cacheHit = hit;
    }

    public void RecordFullSnapshot()
    {
        lock (sync) fullSnapshotCount = (fullSnapshotCount ?? 0) + 1;
    }

    public void RecordTargetedRead()
    {
        lock (sync) targetedReadCount = (targetedReadCount ?? 0) + 1;
    }

    public void RecordResultStoreHit()
    {
        lock (sync) resultStoreHits = (resultStoreHits ?? 0) + 1;
    }

    public void RecordResultStoreMiss()
    {
        lock (sync) resultStoreMisses = (resultStoreMisses ?? 0) + 1;
    }

    public void SetResultStoreEntries(int entries)
    {
        if (entries < 0) return;
        lock (sync) resultStoreEntries = entries;
    }

    public void SetTimeoutOutcome(string? outcome)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeOutcomeToken(outcome);
        lock (sync) timeoutOutcome = sanitized;
    }

    public void SetCancellationOutcome(string? outcome)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeOutcomeToken(outcome);
        lock (sync) cancellationOutcome = sanitized;
    }

    public void RecordRetry()
    {
        lock (sync) retryCount = (retryCount ?? 0) + 1;
    }

    public void SetCompletionState(string? state)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeOutcomeToken(state);
        lock (sync) completionState = sanitized;
    }

    public void RecordNativeOapiCall()
    {
        lock (sync) nativeOapiCallCount = (nativeOapiCallCount ?? 0) + 1;
    }

    public void RecordSerializationDuration(long durationMs)
    {
        if (durationMs < 0) return;
        lock (sync) serializationDurationMs = (serializationDurationMs ?? 0) + durationMs;
    }

    public void SetReadStrategy(string? strategy)
    {
        var sanitized = AuditTelemetrySanitizer.SanitizeOutcomeToken(strategy);
        lock (sync) readStrategy = sanitized;
    }

    public TelemetrySnapshot CaptureSnapshot()
    {
        lock (sync)
        {
            return new TelemetrySnapshot(
                requestId,
                taskId,
                queueWaitMs,
                comDurationMs,
                comCallCount,
                cacheHit,
                fullSnapshotCount,
                targetedReadCount,
                resultStoreHits,
                resultStoreMisses,
                resultStoreEntries,
                timeoutOutcome,
                cancellationOutcome,
                retryCount,
                completionState,
                nativeOapiCallCount,
                serializationDurationMs,
                readStrategy);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        TelemetryContext.Restore(previous);
    }
}

public sealed record TelemetrySnapshot(
    string? RequestId,
    string? TaskId,
    long? QueueWaitMs,
    long? ComDurationMs,
    int? ComCallCount,
    bool? CacheHit,
    int? FullSnapshotCount,
    int? TargetedReadCount,
    int? ResultStoreHits,
    int? ResultStoreMisses,
    int? ResultStoreEntries,
    string? TimeoutOutcome,
    string? CancellationOutcome,
    int? RetryCount,
    string? CompletionState,
    int? NativeOapiCallCount = null,
    long? SerializationDurationMs = null,
    string? ReadStrategy = null);

/// <summary>
/// Strict allowlist sanitizer ensuring audit telemetry never persists credentials,
/// confirmation tokens, file paths, private model contents, or raw user prompts.
/// </summary>
public static class AuditTelemetrySanitizer
{
    private const int MaxIdentifierLength = 64;
    private const int MaxOutcomeLength = 32;

    private static readonly string[] BlockedPrefixes =
    [
        "eyj",
        "sk-",
        "ghp_",
        "tok_"
    ];

    private static readonly string[] BlockedSubstrings =
    [
        "token",
        "secret",
        "password",
        "passwd",
        "apikey",
        "api_key",
        "bearer",
        "auth",
        "cred",
        "confirm",
        ".edb",
        ".e2k",
        ".$et"
    ];

    public static string? SanitizeIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxIdentifierLength)
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            var allowed = (ch >= 'a' && ch <= 'z')
                || (ch >= 'A' && ch <= 'Z')
                || (ch >= '0' && ch <= '9')
                || ch is '-' or '_' or '.' or ':';
            if (!allowed)
            {
                return null;
            }
        }

        var lower = trimmed.ToLowerInvariant();
        foreach (var prefix in BlockedPrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
            {
                return null;
            }
        }

        foreach (var blocked in BlockedSubstrings)
        {
            if (lower.Contains(blocked, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return trimmed;
    }

    public static string? SanitizeOutcomeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim().ToLowerInvariant();
        if (trimmed.Length == 0 || trimmed.Length > MaxOutcomeLength)
        {
            return null;
        }

        foreach (var ch in trimmed)
        {
            var allowed = (ch >= 'a' && ch <= 'z')
                || (ch >= '0' && ch <= '9')
                || ch == '_';
            if (!allowed)
            {
                return null;
            }
        }

        return trimmed;
    }

    public static AuditRecord Sanitize(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record with
        {
            RequestId = SanitizeIdentifier(record.RequestId),
            TaskId = SanitizeIdentifier(record.TaskId),
            TimeoutOutcome = SanitizeOutcomeToken(record.TimeoutOutcome),
            CancellationOutcome = SanitizeOutcomeToken(record.CancellationOutcome),
            CompletionState = SanitizeOutcomeToken(record.CompletionState),
            ReadStrategy = SanitizeOutcomeToken(record.ReadStrategy)
        };
    }
}
