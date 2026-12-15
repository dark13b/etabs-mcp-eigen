using System.Text.Json.Serialization;

namespace EtabsMcp.Domain.Session;

public sealed record SessionRuntimeTelemetry(
    long TotalMcpCalls,
    long TotalStaDispatches,
    long TotalNativeOapiCalls,
    long TotalComDurationMs,
    long TotalQueueWaitMs,
    long TotalSerializationDurationMs,
    long TotalResponseBytes);

public sealed record SessionSnapshot(
    SessionConnectionState State,
    ConnectionOwnership? Ownership,
    string? ModelPath,
    string ModelRevision,
    bool ResultsFresh,
    string? ModelInstanceId = null,
    [property: JsonIgnore] long AnalysisGeneration = 0,
    [property: JsonIgnore] long DesignGeneration = 0,
    bool MutationStateUncertain = false,
    int? AttachedProcessId = null,
    DateTimeOffset? AttachedProcessStartTimeUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SessionRuntimeTelemetry? RuntimeTelemetry = null);
