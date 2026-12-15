using System.Text.Json;

namespace EtabsMcpBenchmark;

/// <summary>
/// Tails the server's isolated JSONL audit log to correlate each MCP tool call
/// with exact server-side telemetry (queue_wait_ms, com_duration_ms, com_call_count,
/// cache_hit, full_snapshot_count, targeted_read_count, result_store_hits/misses).
/// </summary>
internal sealed class AuditLogReader(string auditLogPath)
{
    private int _consumedLines;

    public AuditTelemetryEntry? ReadLatestForOperation(string expectedOperation)
    {
        if (!File.Exists(auditLogPath))
        {
            return null;
        }

        string[] allLines;
        try
        {
            using var stream = new FileStream(auditLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lines.Add(line);
                }
            }

            allLines = lines.ToArray();
        }
        catch (IOException)
        {
            return null;
        }

        if (allLines.Length <= _consumedLines)
        {
            return null;
        }

        AuditTelemetryEntry? matched = null;
        for (var i = _consumedLines; i < allLines.Length; i++)
        {
            var entry = TryParseLine(allLines[i]);
            if (entry is not null && string.Equals(entry.Operation, expectedOperation, StringComparison.Ordinal))
            {
                matched = entry;
            }
        }

        _consumedLines = allLines.Length;
        return matched;
    }

    public static AuditTelemetryEntry? TryParseLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            return new AuditTelemetryEntry(
                GetString(root, "operation"),
                GetBool(root, "success") ?? false,
                GetString(root, "error_code"),
                GetLong(root, "duration_ms") ?? 0,
                GetInt(root, "response_bytes"),
                GetLong(root, "queue_wait_ms"),
                GetLong(root, "com_duration_ms"),
                GetInt(root, "com_call_count"),
                GetBool(root, "cache_hit"),
                GetInt(root, "full_snapshot_count"),
                GetInt(root, "targeted_read_count"),
                GetInt(root, "result_store_hits"),
                GetInt(root, "result_store_misses"),
                GetInt(root, "result_store_entries"),
                GetString(root, "completion_state"),
                GetInt(root, "native_oapi_call_count"),
                GetLong(root, "serialization_duration_ms"),
                GetString(root, "read_strategy"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static bool? GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False)
            ? prop.GetBoolean()
            : null;

    private static int? GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)
            ? val
            : null;

    private static long? GetLong(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val)
            ? val
            : null;
}
