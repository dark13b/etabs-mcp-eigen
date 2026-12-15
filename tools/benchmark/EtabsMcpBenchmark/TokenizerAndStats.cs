using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace EtabsMcpBenchmark;

internal static class BenchmarkStats
{
    public static LatencyDistribution ComputeDistribution(double[] samples)
    {
        if (samples.Length == 0)
        {
            return new LatencyDistribution(0, 0, 0, 0, 0, 0);
        }

        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        var sum = 0.0;
        foreach (var v in sorted)
        {
            sum += v;
        }

        return new LatencyDistribution(
            sorted.Length,
            Math.Round(sum / sorted.Length, 3),
            Math.Round(Percentile(sorted, 0.50), 3),
            Math.Round(Percentile(sorted, 0.95), 3),
            Math.Round(sorted[0], 3),
            Math.Round(sorted[^1], 3));
    }

    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        if (sorted.Length == 1) return sorted[0];
        var rank = p * (sorted.Length - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        if (lower == upper) return sorted[lower];
        return sorted[lower] + (sorted[upper] - sorted[lower]) * (rank - lower);
    }

    public static double? ComputeMcpOverheadMs(double elapsedMs, AuditTelemetryEntry? audit)
    {
        if (elapsedMs < 0 || audit is null)
        {
            return null;
        }

        var comMs = audit.ComDurationMs ?? 0;
        var queueMs = audit.QueueWaitMs ?? 0;
        return Math.Round(Math.Max(0.0, elapsedMs - comMs - queueMs), 3);
    }

    public static ProcessResourceSnapshot SampleProcess(Process process)
    {
        try
        {
            process.Refresh();
            return new ProcessResourceSnapshot(
                Math.Round(process.WorkingSet64 / (1024.0 * 1024.0), 2),
                Math.Round(process.PrivateMemorySize64 / (1024.0 * 1024.0), 2),
                Math.Round(process.PeakWorkingSet64 / (1024.0 * 1024.0), 2),
                Math.Round(process.TotalProcessorTime.TotalMilliseconds, 3));
        }
        catch
        {
            return new ProcessResourceSnapshot(0, 0, 0, 0);
        }
    }

    public static ProcessResourceDelta ComputeResourceDelta(
        ProcessResourceSnapshot before,
        ProcessResourceSnapshot after,
        double wallElapsedMs)
    {
        var cpuDelta = Math.Max(0.0, after.TotalProcessorTimeMs - before.TotalProcessorTimeMs);
        var avgCpuPct = wallElapsedMs > 0.001
            ? Math.Round((cpuDelta / wallElapsedMs) * 100.0, 2)
            : 0.0;
        return new ProcessResourceDelta(
            after.WorkingSetMb,
            after.PrivateMemoryMb,
            after.PeakWorkingSetMb,
            Math.Round(cpuDelta, 3),
            Math.Round(wallElapsedMs, 3),
            avgCpuPct);
    }
}

internal static class ResponseExtractor
{
    /// <summary>
    /// Extracts item names from BOTH CompactInspectionResponse ({ table: { columns, rows } })
    /// and legacy paged responses ({ items: [{ name: "..." }] }).
    /// </summary>
    public static List<string> ExtractItemNames(string jsonText, int maxCount = int.MaxValue)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(jsonText) || maxCount <= 0)
        {
            return result;
        }

        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;

            // 1) Compact inspection table format: { "table": { "columns": [...], "rows": [[...]] } }
            if (root.TryGetProperty("table", out var tableEl)
                && tableEl.ValueKind == JsonValueKind.Object
                && tableEl.TryGetProperty("columns", out var colsEl)
                && colsEl.ValueKind == JsonValueKind.Array
                && tableEl.TryGetProperty("rows", out var rowsEl)
                && rowsEl.ValueKind == JsonValueKind.Array)
            {
                var nameColIdx = -1;
                var idx = 0;
                foreach (var col in colsEl.EnumerateArray())
                {
                    if (col.ValueKind == JsonValueKind.String
                        && string.Equals(col.GetString(), "name", StringComparison.OrdinalIgnoreCase))
                    {
                        nameColIdx = idx;
                        break;
                    }

                    idx++;
                }

                if (nameColIdx >= 0)
                {
                    foreach (var row in rowsEl.EnumerateArray())
                    {
                        if (row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > nameColIdx)
                        {
                            var cell = row[nameColIdx];
                            if (cell.ValueKind == JsonValueKind.String)
                            {
                                var val = cell.GetString();
                                if (!string.IsNullOrWhiteSpace(val))
                                {
                                    result.Add(val);
                                    if (result.Count >= maxCount) return result;
                                }
                            }
                        }
                    }
                }
            }

            // 2) Legacy / full items format: { "items": [{ "name": "..." }] }
            if (root.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in itemsEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty("name", out var nameProp)
                        && nameProp.ValueKind == JsonValueKind.String)
                    {
                        var val = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            result.Add(val);
                            if (result.Count >= maxCount) return result;
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return result;
    }

    public static string? TryExtractFirstItemName(string jsonText)
    {
        var names = ExtractItemNames(jsonText, 1);
        return names.Count > 0 ? names[0] : null;
    }

    public static string? TryExtractStringProperty(string jsonText, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(jsonText)) return null;
        try
        {
            using var doc = JsonDocument.Parse(jsonText);
            if (doc.RootElement.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public static (int Points, int Frames, int Areas) TryExtractObjectCounts(string summaryJson)
    {
        if (string.IsNullOrWhiteSpace(summaryJson)) return (0, 0, 0);
        try
        {
            using var doc = JsonDocument.Parse(summaryJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("counts", out var counts) && counts.ValueKind == JsonValueKind.Object)
            {
                var pts = counts.TryGetProperty("points", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
                var frms = counts.TryGetProperty("frames", out var f) && f.TryGetInt32(out var fv) ? fv : 0;
                var areas = counts.TryGetProperty("areas", out var a) && a.TryGetInt32(out var av) ? av : 0;
                return (pts, frms, areas);
            }
        }
        catch (JsonException)
        {
        }

        return (0, 0, 0);
    }

    public static double? TryExtractSolverDurationMs(string jobJson)
    {
        var startedText = TryExtractStringProperty(jobJson, "started_utc");
        var completedText = TryExtractStringProperty(jobJson, "completed_utc");
        if (string.IsNullOrWhiteSpace(startedText) || string.IsNullOrWhiteSpace(completedText))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(startedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started)
            && DateTimeOffset.TryParse(completedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var completed))
        {
            return Math.Round(Math.Max(0.0, (completed - started).TotalMilliseconds), 3);
        }

        return null;
    }

    public static (string Descriptions, string InputSchemas, string OutputSchemas) ExtractCatalogSegments(string toolsListResultRawJson)
    {
        var descriptions = new StringBuilder();
        var inputSchemas = new StringBuilder();
        var outputSchemas = new StringBuilder();

        using var doc = JsonDocument.Parse(toolsListResultRawJson);
        if (doc.RootElement.TryGetProperty("tools", out var toolsEl) && toolsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var toolEl in toolsEl.EnumerateArray())
            {
                if (toolEl.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String)
                {
                    if (descriptions.Length > 0) descriptions.Append('\n');
                    descriptions.Append(descEl.GetString());
                }

                if (toolEl.TryGetProperty("inputSchema", out var inEl))
                {
                    if (inputSchemas.Length > 0) inputSchemas.Append('\n');
                    inputSchemas.Append(inEl.GetRawText());
                }

                if (toolEl.TryGetProperty("outputSchema", out var outEl) && outEl.ValueKind != JsonValueKind.Null)
                {
                    if (outputSchemas.Length > 0) outputSchemas.Append('\n');
                    outputSchemas.Append(outEl.GetRawText());
                }
            }
        }

        return (descriptions.ToString(), inputSchemas.ToString(), outputSchemas.ToString());
    }
}

internal static class TokenizerRunner
{
    private const string PythonScript =
        "import json, sys, tiktoken\n" +
        "c = tiktoken.get_encoding('cl100k_base')\n" +
        "o = tiktoken.get_encoding('o200k_base')\n" +
        "texts = json.loads(sys.stdin.read())\n" +
        "counts = [[len(c.encode(t)), len(o.encode(t))] for t in texts]\n" +
        "sys.stdout.write(json.dumps({'version': tiktoken.__version__, 'counts': counts}))\n";

    public static TokenBatchResult TokenizeBatch(IReadOnlyList<string> texts, bool requireRealTokenizer = false)
    {
        foreach (var pythonExe in new[] { "python", "python3" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                    StandardOutputEncoding = new UTF8Encoding(false)
                };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(PythonScript);

                using var proc = Process.Start(psi);
                if (proc is null) continue;

                var inputJson = JsonSerializer.Serialize(texts);
                proc.StandardInput.Write(inputJson);
                proc.StandardInput.Close();

                var stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(30_000);
                if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout)) continue;

                using var doc = JsonDocument.Parse(stdout);
                var version = doc.RootElement.GetProperty("version").GetString() ?? "unknown";
                var countsEl = doc.RootElement.GetProperty("counts");
                var counts = new List<TokenCounts>(texts.Count);
                foreach (var pair in countsEl.EnumerateArray())
                {
                    counts.Add(new TokenCounts(pair[0].GetInt32(), pair[1].GetInt32()));
                }

                if (counts.Count == texts.Count)
                {
                    return new TokenBatchResult($"tiktoken {version} (cl100k_base, o200k_base)", false, counts);
                }
            }
            catch
            {
            }
        }

        if (requireRealTokenizer)
        {
            throw new InvalidOperationException("Real tokenizer (Python tiktoken) is required (--require-real-tokenizer) but could not be executed.");
        }

        var fallback = new List<TokenCounts>(texts.Count);
        foreach (var text in texts)
        {
            var est = string.IsNullOrEmpty(text) ? 0 : (int)Math.Ceiling(Encoding.UTF8.GetByteCount(text) / 4.0);
            fallback.Add(new TokenCounts(est, est));
        }

        return new TokenBatchResult("proxy:utf8_bytes_div_4 (tiktoken unavailable)", true, fallback);
    }
}
