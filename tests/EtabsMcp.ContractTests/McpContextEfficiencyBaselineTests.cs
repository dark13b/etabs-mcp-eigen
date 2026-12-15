using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Pagination;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Pagination;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Results;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit.Abstractions;

namespace EtabsMcp.ContractTests;

/// <summary>
/// Reproducible, ETABS-free baseline for MCP context and serialized result sizes.
/// The output is intentionally emitted as machine-readable lines so the companion wiki page
/// can be refreshed after an intentional protocol or DTO change without a live ETABS instance.
/// Token counts are estimates using a four UTF-8-byte-per-token heuristic, not a tokenizer.
/// </summary>
public sealed class McpContextEfficiencyBaselineTests(ITestOutputHelper output)
{
    private static readonly Assembly ToolAssembly = typeof(ConnectionTools).Assembly;
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();
    private static readonly ResultPresentationService Presentation = new();
    private static readonly ToolMeta BaselineMeta = new("session-baseline", "r-baseline", 123, []);
    private static readonly int[] RowCounts = [1, 10, 100, 1_000];

    [Fact]
    public void Writes_reproducible_context_and_result_size_baseline()
    {
        var tools = BuildProtocolTools().OrderBy(tool => tool.Name, StringComparer.Ordinal).ToArray();
        var toolsListPayload = JsonSerializer.SerializeToUtf8Bytes(new { tools });

        output.WriteLine($"tool_count={tools.Length}");
        output.WriteLine($"tools_list_payload_bytes={toolsListPayload.Length}");
        output.WriteLine($"total_tool_schema_bytes={tools.Sum(tool => Serialize(tool.InputSchema).Length)}");
        output.WriteLine($"total_tool_description_chars={tools.Sum(tool => tool.Description?.Length ?? 0)}");
        output.WriteLine($"total_tool_description_bytes={tools.Sum(tool => Utf8(tool.Description ?? string.Empty))}");
        output.WriteLine($"structured_content_attribute_count={DiscoverToolMethods().Count(item => item.Attribute.UseStructuredContent)}");
        output.WriteLine($"advertised_output_schema_count={tools.Count(tool => tool.OutputSchema is not null)}");

        foreach (var tool in tools.OrderByDescending(tool => Serialize(tool.InputSchema).Length).ThenBy(tool => tool.Name, StringComparer.Ordinal).Take(5))
        {
            output.WriteLine($"largest_schema|{tool.Name}|{Serialize(tool.InputSchema).Length}|description_chars={tool.Description?.Length ?? 0}");
        }

        foreach (var tool in tools)
        {
            output.WriteLine($"tool_schema|{tool.Name}|{Serialize(tool.InputSchema).Length}|entry_bytes={Serialize(tool).Length}");
        }

        WriteEnvelopeOverhead();
        WriteSingleResult("get_status", new
        {
            connected = true,
            session = new SessionSnapshot(SessionConnectionState.ModelOpen, ConnectionOwnership.Attached,
                @"C:\Models\baseline.EDB", "r-baseline", true, "etabs-baseline")
        });
        WriteSingleResult("model_read", new ModelSummary(
            new ModelFileInfo(@"C:\Models\baseline.EDB", false, 12_345_678,
                new DateTimeOffset(2026, 8, 21, 0, 0, 0, TimeSpan.Zero), "sha256-baseline"),
            new PresentUnitSystem("kN", "m", "C"),
            new ModelObjectCounts(12, 240, 120, 80)));

        WriteRows("get_frame_forces", BuildFrameForces);
        WriteRows("get_story_drifts", BuildStoryDrifts);
        WriteRows("get_modal_participation", BuildModalParticipation);
        WriteRows("get_steel_design_summary", rows => BuildSteelDesignSummaries(rows));
        WriteRows("get_concrete_beam_design_summary", rows => BuildConcreteBeamDesignSummaries(rows));
        WriteRows("get_concrete_column_design_summary", rows => BuildConcreteColumnDesignSummaries(rows));

        WriteCompactBenchmarks("get_frame_forces", ResultFamily.FrameForces, rows => BuildFrameForces(rows).Items);
        WriteCompactBenchmarks("get_story_drifts", ResultFamily.StoryDrifts, rows => BuildStoryDrifts(rows).Items);
        WriteCompactBenchmarks("get_modal_participation", ResultFamily.ModalParticipation, rows => BuildModalParticipation(rows).Items);
        WriteCompactBenchmarks("get_steel_design_summary", ResultFamily.SteelDesign, BuildSteelDesignSummaries);
        WriteCompactBenchmarks("get_concrete_beam_design_summary", ResultFamily.ConcreteBeamDesign, BuildConcreteBeamDesignSummaries);
        WriteCompactBenchmarks("get_concrete_column_design_summary", ResultFamily.ConcreteColumnDesign, BuildConcreteColumnDesignSummaries);
        WriteTargetedDrilldownBenchmarks();

        WriteSummary("get_frame_forces", ResultFamily.FrameForces, rows => BuildFrameForces(rows).Items, 372_968);
        WriteSummary("get_story_drifts", ResultFamily.StoryDrifts, rows => BuildStoryDrifts(rows).Items, 225_934);
        WriteSummary("get_modal_participation", ResultFamily.ModalParticipation, rows => BuildModalParticipation(rows).Items, 221_977);
        WriteSummary("get_steel_design_summary", ResultFamily.SteelDesign, BuildSteelDesignSummaries, 514_064);
        WriteSummary("get_concrete_beam_design_summary", ResultFamily.ConcreteBeamDesign, BuildConcreteBeamDesignSummaries, 939_624);
        WriteSummary("get_concrete_column_design_summary", ResultFamily.ConcreteColumnDesign, BuildConcreteColumnDesignSummaries, 424_624);
        WriteErrorBenchmarks();
    }

    private void WriteEnvelopeOverhead()
    {
        var emptyData = new { };
        var emptyDataPayload = Serialize(emptyData);
        var emptyDataBytes = emptyDataPayload.Length;
        var legacyPayload = Serialize(ToolResponse<object>.Success(emptyData, BaselineMeta));
        var emptyResponseBytes = legacyPayload.Length;
        var legacyWireBytes = Serialize(LegacyWire(legacyPayload)).Length;
        var nativeResult = NativeSuccess(emptyDataPayload);
        var nativeTextBytes = TextBytes(nativeResult);
        var nativeWireBytes = Serialize(nativeResult).Length;
        var metadataObjectBytes = Serialize(BaselineMeta).Length;
        var metadataMemberBytes = Serialize(new { meta = BaselineMeta }).Length;

        output.WriteLine($"empty_success_response_bytes={emptyResponseBytes}");
        output.WriteLine($"empty_success_wire_bytes_before={legacyWireBytes}");
        output.WriteLine($"empty_success_model_text_bytes_before={emptyResponseBytes}");
        output.WriteLine($"empty_success_model_text_bytes_after={nativeTextBytes}");
        output.WriteLine($"empty_success_wire_bytes_after={nativeWireBytes}");
        output.WriteLine($"success_envelope_overhead_bytes={emptyResponseBytes - emptyDataBytes}");
        output.WriteLine($"success_model_facing_overhead_before={emptyResponseBytes - emptyDataBytes}");
        output.WriteLine($"success_model_facing_overhead_after={nativeTextBytes - emptyDataBytes}");
        output.WriteLine($"metadata_object_bytes={metadataObjectBytes}");
        output.WriteLine($"metadata_member_bytes={metadataMemberBytes}");
    }

    private void WriteSingleResult(string scenario, object data)
    {
        var dataBytes = Serialize(data);
        var legacyPayload = Serialize(ToolResponse<object>.Success(data, BaselineMeta));
        var oldBytes = legacyPayload.Length;
        var oldWireBytes = Serialize(LegacyWire(legacyPayload)).Length;
        var nativeResult = NativeSuccess(dataBytes);
        var newTextBytes = TextBytes(nativeResult);
        var newWireBytes = Serialize(nativeResult).Length;
        output.WriteLine($"result|{scenario}|rows=-|bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_text_bytes={newTextBytes}|new_wire_bytes={newWireBytes}|tokens_est={EstimateTokens(oldBytes)}|new_tokens_est={EstimateTokens(newTextBytes)}|data_bytes={dataBytes.Length}|text_reduction_percent={Reduction(oldBytes, newTextBytes):F2}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}|row_property_name_bytes=-");
    }

    private void WriteRows(string scenario, Func<int, object> createData)
    {
        foreach (var rows in RowCounts)
        {
            var data = createData(rows);
            var dataBytes = Serialize(data);
            var legacyPayload = Serialize(ToolResponse<object>.Success(data, BaselineMeta));
            var oldBytes = legacyPayload.Length;
            var oldWireBytes = Serialize(LegacyWire(legacyPayload)).Length;
            var nativeResult = NativeSuccess(dataBytes);
            var newTextBytes = TextBytes(nativeResult);
            var newWireBytes = Serialize(nativeResult).Length;
            using var document = JsonDocument.Parse(dataBytes);
            var rowPropertyNameBytes = RowPropertyNameBytes(document.RootElement);
            output.WriteLine($"result|{scenario}|rows={rows}|bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_text_bytes={newTextBytes}|new_wire_bytes={newWireBytes}|tokens_est={EstimateTokens(oldBytes)}|new_tokens_est={EstimateTokens(newTextBytes)}|data_bytes={dataBytes.Length}|text_reduction_percent={Reduction(oldBytes, newTextBytes):F2}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}|row_property_name_bytes={rowPropertyNameBytes}");
        }
    }

    private void WriteSummary<T>(string scenario, ResultFamily family, Func<int, IReadOnlyList<T>> createRows, int legacyBytes)
    {
        var rows = createRows(1_000);
        var binding = new ResultBinding(
            "etabs-baseline", "r-baseline", family,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null);
        var stored = new StoredResult<T>("res_aaaaaaaaaaaaaaaaaaaaaa", family, binding, "baseline", rows, rows.Count, 0);
        var data = Presentation.Present(stored, ResultDetail.Summary, null, 25);
        var dataBytes = Serialize(data);
        object legacyData = family is ResultFamily.FrameForces or ResultFamily.StoryDrifts or ResultFamily.ModalParticipation
            ? new PageResult<T>(rows, null, rows.Count)
            : rows;
        var legacyPayload = Serialize(ToolResponse<object>.Success(legacyData, BaselineMeta));
        var oldBytes = legacyPayload.Length;
        var oldWireBytes = Serialize(LegacyWire(legacyPayload)).Length;
        Assert.Equal(legacyBytes, oldBytes);
        var nativeResult = NativeSuccess(dataBytes);
        var newTextBytes = TextBytes(nativeResult);
        var newWireBytes = Serialize(nativeResult).Length;
        var reduction = Reduction(oldBytes, newTextBytes);
        Assert.True(newTextBytes <= oldBytes * 1.05,
            $"SUMMARY regression exceeded 5% for {scenario}: {oldBytes} -> {newTextBytes} bytes.");
        output.WriteLine($"summary|{scenario}|old_bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_bytes={newTextBytes}|new_wire_bytes={newWireBytes}|tokens_est={EstimateTokens(newTextBytes)}|reduction_percent={reduction.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}|canonical_rows={rows.Count}|model_facing_rows=0|result_id_present=true|data_bytes={dataBytes.Length}");
    }

    private void WriteCompactBenchmarks<T>(string scenario, ResultFamily family, Func<int, IReadOnlyList<T>> createRows)
    {
        foreach (var rowsCount in new[] { 10, 25, 100 })
        {
            var rows = createRows(rowsCount);
            var binding = new ResultBinding(
                "etabs-baseline", "r-baseline", family,
                family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
                family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null);
            var stored = new StoredResult<T>("res_aaaaaaaaaaaaaaaaaaaaaa", family, binding, "baseline", rows, rows.Count, 0);
            var newResponse = Presentation.Present(stored, ResultDetail.Compact, null, rowsCount);
            var oldResponse = new ResultResponse(
                ResultDetail.Compact, stored.ResultId, ResultPresentationService.Kind(family), rows.Count,
                Items: LegacyCompactItems(family, rows),
                RequiresEngineerReview: IsDesignFamily(family) ? true : null);
            var oldPayload = Serialize(ToolResponse<object>.Success(oldResponse, BaselineMeta));
            var oldBytes = oldPayload.Length;
            var oldWireBytes = Serialize(LegacyWire(oldPayload)).Length;
            var nativeResult = NativeSuccess(Serialize(newResponse));
            var newBytes = TextBytes(nativeResult);
            var newWireBytes = Serialize(nativeResult).Length;
            var reduction = (1d - newBytes / (double)oldBytes) * 100d;
            var target = IsDesignFamily(family) || family == ResultFamily.FrameForces ? 50d : 40d;
            Assert.True(rowsCount != 100 || reduction >= target,
                $"COMPACT reduction target missed for {scenario}: {reduction:F2}% < {target:F2}%.");
            output.WriteLine($"compact|{scenario}|rows={rowsCount}|old_object_bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_table_bytes={newBytes}|new_wire_bytes={newWireBytes}|old_tokens_est={EstimateTokens(oldBytes)}|new_tokens_est={EstimateTokens(newBytes)}|reduction_percent={reduction.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}");

            if (rowsCount == 100 && newResponse.Table is { } table
                && family is ResultFamily.FrameForces or ResultFamily.ConcreteBeamDesign)
            {
                output.WriteLine($"compact_breakdown|{scenario}|rows=100|columns_bytes={Serialize(table.Columns).Length}|units_bytes={Serialize(table.Units ?? new Dictionary<string, string>()).Length}|rows_bytes={Serialize(table.Rows).Length}");
            }
        }
    }

    private void WriteTargetedDrilldownBenchmarks()
    {
        WriteTargeted("frame_m3_top5", ResultFamily.FrameForces, rows => BuildFrameForces(rows).Items,
            ["object_name", "object_station", "case", "m3"], null, "m3", ResultRank.MaxAbs, 5, 50d);
        WriteTargeted("story_x_drift_top5", ResultFamily.StoryDrifts, rows => BuildStoryDrifts(rows).Items,
            ["story", "case", "direction", "drift_ratio"], new ResultFilter(Direction: "X"), "drift_ratio", ResultRank.MaxAbs, 5, 40d);
        WriteTargeted("modal_mode_range", ResultFamily.ModalParticipation, rows => BuildModalParticipation(rows).Items,
            ["mode", "period", "sum_ux", "sum_uy", "sum_uz"], new ResultFilter(ModeMin: 2, ModeMax: 6), null, ResultRank.Natural, null, 30d);
        WriteTargeted("steel_pmm_top10", ResultFamily.SteelDesign, BuildSteelDesignSummaries,
            ["frame_name", "status", "governing_pmm_combo", "pmm_ratio"], null, "pmm_ratio", ResultRank.Max, 10, 40d);
        WriteTargeted("concrete_beam_top_area_top10", ResultFamily.ConcreteBeamDesign, BuildConcreteBeamDesignSummaries,
            ["frame_name", "location", "top_combo", "top_area_required"], null, "top_area_required", ResultRank.Max, 10, 50d);
        WriteTargeted("concrete_column_pmm_top10", ResultFamily.ConcreteColumnDesign, BuildConcreteColumnDesignSummaries,
            ["frame_name", "location", "governing_pmm_combo", "pmm_ratio"], null, "pmm_ratio", ResultRank.Max, 10, 40d);
    }

    private void WriteTargeted<T>(
        string scenario,
        ResultFamily family,
        Func<int, IReadOnlyList<T>> createRows,
        IReadOnlyList<string> columns,
        ResultFilter? filter,
        string? rankBy,
        ResultRank rank,
        int? top,
        double minimumReduction)
    {
        var rows = createRows(1_000);
        var binding = new ResultBinding(
            "etabs-baseline", "r-baseline", family,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? null : 1,
            family is ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign ? 1 : null);
        var oldStored = new StoredResult<T>("res_aaaaaaaaaaaaaaaaaaaaaa", family, binding, "baseline", createRows(25), 25, 0);
        var stored = new StoredResult<T>("res_aaaaaaaaaaaaaaaaaaaaaa", family, binding, "baseline", rows, rows.Count, 0);
        var old = Presentation.Present(oldStored, ResultDetail.Compact, null, 25);
        var current = Presentation.Present(stored, ResultDetail.Compact, null, 25, columns, filter, rankBy, rank, top);
        var oldPayload = Serialize(ToolResponse<object>.Success(old, BaselineMeta));
        var oldBytes = oldPayload.Length;
        var oldWireBytes = Serialize(LegacyWire(oldPayload)).Length;
        var nativeResult = NativeSuccess(Serialize(current));
        var newBytes = TextBytes(nativeResult);
        var newWireBytes = Serialize(nativeResult).Length;
        var reduction = (1d - newBytes / (double)oldBytes) * 100d;
        Assert.InRange(newBytes, 1, 4 * 1024);
        Assert.True(reduction >= minimumReduction,
            $"Targeted drilldown reduction missed for {scenario}: {reduction:F2}% < {minimumReduction:F2}%.");
        output.WriteLine($"drilldown|{scenario}|old_bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_bytes={newBytes}|new_wire_bytes={newWireBytes}|old_tokens_est={EstimateTokens(oldBytes)}|new_tokens_est={EstimateTokens(newBytes)}|reduction_percent={reduction.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}|source_total={current.SourceTotal}|matched_total={current.MatchedTotal}|total={current.Total}");
    }

    private void WriteErrorBenchmarks()
    {
        var scenarios = new[]
        {
            ("no_model", new ToolError("NO_MODEL_OPEN", "No ETABS model is open.", true, "Open a model, then retry.")),
            ("stale_result", new ToolError("RESULT_STALE", "The stored result is stale.", true, "Run analysis again, then retry.")),
            ("invalid_filter", new ToolError("INVALID_FILTER", "The requested filter is invalid.", true, "Use a supported exact filter.")),
            ("etabs_failure", new ToolError("ETABS_ERROR", "The ETABS operation failed.", true, "Check ETABS and retry.", 17, "SapModel.Analyze.RunAnalysis", "run_analysis", "op-baseline")),
            ("response_too_large", new ToolError("RESPONSE_TOO_LARGE", "The response is too large.", true, "Use narrower filters or pagination; export large results instead."))
        };

        foreach (var (scenario, error) in scenarios)
        {
            var oldPayload = Serialize(ToolResponse<object>.Failure(error, BaselineMeta));
            var oldBytes = oldPayload.Length;
            var oldWireBytes = Serialize(LegacyWire(oldPayload)).Length;
            var errorPayload = Serialize(error);
            var nativeResult = NativeError(errorPayload);
            var newTextBytes = TextBytes(nativeResult);
            var newWireBytes = Serialize(nativeResult).Length;
            output.WriteLine($"error|{scenario}|old_bytes={oldBytes}|old_wire_bytes={oldWireBytes}|new_text_bytes={newTextBytes}|new_wire_bytes={newWireBytes}|old_tokens_est={EstimateTokens(oldBytes)}|new_tokens_est={EstimateTokens(newTextBytes)}|text_reduction_percent={Reduction(oldBytes, newTextBytes):F2}|wire_reduction_percent={Reduction(oldWireBytes, newWireBytes):F2}");
        }
    }

    private static CallToolResult LegacyWire(byte[] legacyPayload) => new()
    {
        Content = [new TextContentBlock { Text = Encoding.UTF8.GetString(legacyPayload) }]
    };

    private static CallToolResult NativeSuccess(byte[] businessPayload) => new()
    {
        Content = [new TextContentBlock { Text = Encoding.UTF8.GetString(businessPayload) }],
        Meta = NativeMeta()
    };

    private static CallToolResult NativeError(byte[] errorPayload) => new()
    {
        Content = [new TextContentBlock { Text = Encoding.UTF8.GetString(errorPayload) }],
        IsError = true,
        Meta = NativeMeta()
    };

    private static JsonObject NativeMeta() => new()
    {
        ["com.github.dark13b/etabs-mcp"] = new JsonObject
        {
            ["session_id"] = "session-baseline",
            ["model_revision"] = "r-baseline",
            ["duration_ms"] = 123,
            ["units_system"] = "kN-m-C",
            ["warnings"] = new JsonArray()
        }
    };

    private static int TextBytes(CallToolResult result) =>
        Encoding.UTF8.GetByteCount(((TextContentBlock)result.Content.Single()).Text);

    private static double Reduction(int oldBytes, int newBytes) =>
        (1d - newBytes / (double)oldBytes) * 100d;

    private static object LegacyCompactItems<T>(ResultFamily family, IReadOnlyList<T> rows)
    {
        if (!IsDesignFamily(family))
        {
            return rows;
        }

        return rows.Select(row =>
        {
            var node = JsonSerializer.SerializeToNode(row, JsonOptions)?.AsObject()
                ?? throw new InvalidOperationException("A baseline design row could not be serialized.");
            node.Remove("requires_engineer_review");
            return node;
        }).ToArray();
    }

    private static bool IsDesignFamily(ResultFamily family) => family is
        ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign;

    private static IEnumerable<(Type ToolType, MethodInfo Method, McpServerToolAttribute Attribute)> DiscoverToolMethods() =>
        from type in ToolAssembly.GetTypes()
        where type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null
        from method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        let attribute = method.GetCustomAttribute<McpServerToolAttribute>()
        where attribute is not null
        select (type, method, attribute);

    private static Tool[] BuildProtocolTools() => DiscoverToolMethods()
        .Select(discovered => McpServerTool.Create(
            discovered.Method,
            RuntimeHelpers.GetUninitializedObject(discovered.ToolType),
            new McpServerToolCreateOptions { SerializerOptions = JsonOptions }).ProtocolTool)
        .ToArray();

    private static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);

    private static int Utf8(string value) => Encoding.UTF8.GetByteCount(value);

    private static int EstimateTokens(int bytes) => (int)Math.Ceiling(bytes / 4d);

    private static int RowPropertyNameBytes(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray().Sum(PropertyNameBytes);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        if (value.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            return items.EnumerateArray().Sum(PropertyNameBytes);
        }

        return 0;
    }

    private static int PropertyNameBytes(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray().Sum(PropertyNameBytes);
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        var total = 0;
        foreach (var property in value.EnumerateObject())
        {
            total += JsonEncodedText.Encode(property.Name).EncodedUtf8Bytes.Length + 1;
            total += PropertyNameBytes(property.Value);
        }

        return total;
    }

    private static PageResult<FrameForceResult> BuildFrameForces(int rows) =>
        new(Enumerable.Range(0, rows).Select(index => new FrameForceResult(
            $"F{index + 1}", C(index * 0.25, "m"), $"E{index + 1}", C(index * 0.125, "m"),
            "EQX", "Step", index + 1, C(10 + index), C(2 + index), C(3 + index),
            C(1 + index, "kN-m"), C(4 + index, "kN-m"), C(5 + index, "kN-m"))).ToArray(),
            rows < 1_000 ? "baseline-next-cursor" : null, 1_000);

    private static PageResult<StoryDriftResult> BuildStoryDrifts(int rows) =>
        new(Enumerable.Range(0, rows).Select(index => new StoryDriftResult(
            $"STORY{index + 1}", "EQX", "Step", index + 1, "X", 0.001 + index * 0.000001,
            $"P{index + 1}", C(index * 0.1, "m"), C(index * 0.2, "m"), C(index * 3.0, "m"))).ToArray(),
            rows < 1_000 ? "baseline-next-cursor" : null, 1_000);

    private static PageResult<ModalParticipationResult> BuildModalParticipation(int rows) =>
        new(Enumerable.Range(0, rows).Select(index => new ModalParticipationResult(
            "Modal", "Step", index + 1, C(0.25 + index * 0.01, "s"),
            0.10, 0.20, 0.30, 0.10, 0.20, 0.30, 0.01, 0.02, 0.03, 0.01, 0.02, 0.03)).ToArray(),
            rows < 1_000 ? "baseline-next-cursor" : null, 1_000);

    private static IReadOnlyList<SteelDesignSummary> BuildSteelDesignSummaries(int rows) =>
        Enumerable.Range(0, rows).Select(index => new SteelDesignSummary(
            $"F{index + 1}", "Beam", "W14X22", "OK", "COMB1", C(0.45, "ratio"),
            C(0.12, "ratio"), C(0.20, "ratio"), C(0.18, "ratio"), "COMB1", C(0.30, "ratio"),
            "COMB1", C(0.25, "ratio"), true)).ToArray();

    private static IReadOnlyList<ConcreteBeamDesignSummary> BuildConcreteBeamDesignSummaries(int rows) =>
        Enumerable.Range(0, rows).Select(index => new ConcreteBeamDesignSummary(
            $"F{index + 1}", C(index * 0.25, "m"), "COMB1", C(120, "mm2"), C(100, "mm2"),
            C(80, "mm2"), C(130, "mm2"), "COMB1", C(110, "mm2"), C(90, "mm2"), C(70, "mm2"),
            C(120, "mm2"), "COMB1", C(20, "mm2"), C(18, "mm2"), C(10, "mm2"), C(22, "mm2"),
            "COMB1", C(5, "mm2"), "COMB1", C(6, "mm2"), "", "", true)).ToArray();

    private static IReadOnlyList<ConcreteColumnDesignSummary> BuildConcreteColumnDesignSummaries(int rows) =>
        Enumerable.Range(0, rows).Select(index => new ConcreteColumnDesignSummary(
            $"C{index + 1}", 1, C(index * 0.25, "m"), "COMB1", C(2400, "mm2"), C(0.40, "ratio"),
            "COMB1", C(10, "mm2"), "COMB1", C(9, "mm2"), "", "", true)).ToArray();

    private static CanonicalValue C(double value, string unit = "kN") => new(value, unit);
}
