using EtabsMcp.Application.Auditing;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Server.Runtime;

public sealed class ServerSession
{
    private long totalMcpCalls;
    private long totalStaDispatches;
    private long totalNativeOapiCalls;
    private long totalComDurationMs;
    private long totalQueueWaitMs;
    private long totalSerializationDurationMs;
    private long totalResponseBytes;

    public string Id { get; } = $"session-{Guid.NewGuid():N}";

    public void RecordToolExecution(TelemetrySnapshot? telemetry, int responseBytes)
    {
        Interlocked.Increment(ref totalMcpCalls);
        if (responseBytes > 0)
        {
            Interlocked.Add(ref totalResponseBytes, responseBytes);
        }

        if (telemetry is null)
        {
            return;
        }

        if (telemetry.ComCallCount is > 0)
        {
            Interlocked.Add(ref totalStaDispatches, telemetry.ComCallCount.Value);
        }

        if (telemetry.NativeOapiCallCount is > 0)
        {
            Interlocked.Add(ref totalNativeOapiCalls, telemetry.NativeOapiCallCount.Value);
        }

        if (telemetry.ComDurationMs is > 0)
        {
            Interlocked.Add(ref totalComDurationMs, telemetry.ComDurationMs.Value);
        }

        if (telemetry.QueueWaitMs is > 0)
        {
            Interlocked.Add(ref totalQueueWaitMs, telemetry.QueueWaitMs.Value);
        }

        if (telemetry.SerializationDurationMs is > 0)
        {
            Interlocked.Add(ref totalSerializationDurationMs, telemetry.SerializationDurationMs.Value);
        }
    }

    public SessionRuntimeTelemetry CaptureTelemetry() => new(
        TotalMcpCalls: Interlocked.Read(ref totalMcpCalls),
        TotalStaDispatches: Interlocked.Read(ref totalStaDispatches),
        TotalNativeOapiCalls: Interlocked.Read(ref totalNativeOapiCalls),
        TotalComDurationMs: Interlocked.Read(ref totalComDurationMs),
        TotalQueueWaitMs: Interlocked.Read(ref totalQueueWaitMs),
        TotalSerializationDurationMs: Interlocked.Read(ref totalSerializationDurationMs),
        TotalResponseBytes: Interlocked.Read(ref totalResponseBytes));
}
