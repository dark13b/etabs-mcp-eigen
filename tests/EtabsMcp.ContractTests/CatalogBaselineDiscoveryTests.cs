using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit.Abstractions;

namespace EtabsMcp.ContractTests;

public sealed class CatalogBaselineDiscoveryTests(ITestOutputHelper output)
{
    private static readonly Assembly ToolAssembly = typeof(ConnectionTools).Assembly;
    private static readonly JsonSerializerOptions JsonOptions = ToolJson.CreateOptions();

    public static IEnumerable<(Type ToolType, MethodInfo Method, McpServerToolAttribute Attribute)> DiscoverToolMethods() =>
        from type in ToolAssembly.GetTypes()
        where type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null
        from method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        let attribute = method.GetCustomAttribute<McpServerToolAttribute>()
        where attribute is not null
        select (type, method, attribute);

    public static Tool[] BuildProtocolTools() => DiscoverToolMethods()
        .Select(discovered => McpServerTool.Create(
            discovered.Method,
            RuntimeHelpers.GetUninitializedObject(discovered.ToolType),
            new McpServerToolCreateOptions { SerializerOptions = JsonOptions }).ProtocolTool)
        .OrderBy(t => t.Name, StringComparer.Ordinal)
        .ToArray();

    public static string ClassifyFamily(string toolName)
    {
        if (toolName is "get_etabs_status" or "start_etabs" or "attach_to_etabs" or "disconnect" or "prepare_close_etabs" or "close_etabs" or "get_session_info")
            return "connection/lifecycle";
        if (toolName is "open_model" or "create_model" or "save_model_as")
            return "model lifecycle";
        if (toolName is "get_model_summary" or "get_file_info" or "get_units" or "get_mass_source" or "get_design_preferences" or "get_object_details")
            return "model inspection";
        if (toolName.StartsWith("list_"))
            return "geometry/model reads";
        if (toolName is "validate_model" or "run_analysis" or "get_analysis_status" or "cancel_analysis")
            return "analysis execution";
        if (toolName is "run_design" or "get_design_status")
            return "design execution";
        if (toolName is "get_base_reactions" or "get_joint_displacements" or "get_joint_reactions" or "get_frame_forces" or "get_area_forces" or "get_shell_stresses" or "get_pier_forces" or "get_spandrel_forces" or "get_story_drifts" or "get_modal_participation")
            return "analysis results";
        if (toolName is "get_steel_design_summary" or "get_concrete_beam_design_summary" or "get_concrete_column_design_summary")
            return "design results";
        if (toolName is "get_result_page")
            return "result handles";
        if (toolName.StartsWith("add_") || toolName.StartsWith("assign_") || toolName == "set_mass_source")
            return "editing";
        if (toolName is "preview_change_set" or "apply_change_set")
            return "change sets";
        if (toolName is "restore_backup")
            return "backup/recovery";
        return "other";
    }

    public static (int PropertyCount, int RequiredCount, int MaxDepth, int EnumCount, int DefsCount) AnalyzeSchema(JsonElement schema)
    {
        int propertyCount = 0;
        int requiredCount = 0;
        int maxDepth = 0;
        int enumCount = 0;
        int defsCount = 0;

        void Traverse(JsonElement node, int currentDepth)
        {
            if (currentDepth > maxDepth) maxDepth = currentDepth;

            if (node.ValueKind == JsonValueKind.Object)
            {
                if (node.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in props.EnumerateObject())
                    {
                        propertyCount++;
                        Traverse(prop.Value, currentDepth + 1);
                    }
                }
                if (node.TryGetProperty("required", out var reqs) && reqs.ValueKind == JsonValueKind.Array)
                {
                    requiredCount += reqs.GetArrayLength();
                }
                if (node.TryGetProperty("enum", out var enumVals) && enumVals.ValueKind == JsonValueKind.Array)
                {
                    enumCount += enumVals.GetArrayLength();
                }
                if (node.TryGetProperty("$defs", out var defs) && defs.ValueKind == JsonValueKind.Object)
                {
                    foreach (var def in defs.EnumerateObject())
                    {
                        defsCount++;
                        Traverse(def.Value, currentDepth + 1);
                    }
                }
                foreach (var child in node.EnumerateObject())
                {
                    if (child.Name is not ("properties" or "required" or "enum" or "$defs"))
                    {
                        Traverse(child.Value, currentDepth + 1);
                    }
                }
            }
            else if (node.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in node.EnumerateArray())
                {
                    Traverse(item, currentDepth + 1);
                }
            }
        }

        Traverse(schema, 1);
        return (propertyCount, requiredCount, maxDepth, enumCount, defsCount);
    }

    [Fact]
    public void Detailed_Baseline_Audit()
    {
        var tools = BuildProtocolTools();
        var toolsListPayload = JsonSerializer.SerializeToUtf8Bytes(new { tools });

        var sb = new StringBuilder();
        sb.AppendLine($"BASELINE TOTALS:");
        sb.AppendLine($"tool count: {tools.Length}");
        sb.AppendLine($"tools/list bytes: {toolsListPayload.Length}");
        sb.AppendLine($"tool name bytes: {tools.Sum(t => Encoding.UTF8.GetByteCount(t.Name))}");
        sb.AppendLine($"description bytes: {tools.Sum(t => Encoding.UTF8.GetByteCount(t.Description ?? string.Empty))}");
        sb.AppendLine($"input-schema bytes: {tools.Sum(t => JsonSerializer.SerializeToUtf8Bytes(t.InputSchema, JsonOptions).Length)}");
        sb.AppendLine($"annotations/other bytes: {tools.Sum(t => (t.Annotations != null ? JsonSerializer.SerializeToUtf8Bytes(t.Annotations, JsonOptions).Length : 0))}");

        var toolStats = tools.Select(t =>
        {
            var family = ClassifyFamily(t.Name);
            var entryBytes = JsonSerializer.SerializeToUtf8Bytes(t, JsonOptions).Length;
            var descUtf8Bytes = Encoding.UTF8.GetByteCount(t.Description ?? string.Empty);
            var descChars = t.Description?.Length ?? 0;
            var schemaBytes = JsonSerializer.SerializeToUtf8Bytes(t.InputSchema, JsonOptions).Length;
            var annotBytes = t.Annotations != null ? JsonSerializer.SerializeToUtf8Bytes(t.Annotations, JsonOptions).Length : 0;
            var (propCount, reqCount, maxDepth, enumCount, defsCount) = AnalyzeSchema(t.InputSchema);

            return new
            {
                t.Name,
                Family = family,
                EntryBytes = entryBytes,
                DescBytes = descUtf8Bytes,
                DescChars = descChars,
                SchemaBytes = schemaBytes,
                AnnotBytes = annotBytes,
                PropCount = propCount,
                ReqCount = reqCount,
                MaxDepth = maxDepth,
                EnumCount = enumCount,
                DefsCount = defsCount,
                Description = t.Description ?? string.Empty
            };
        }).OrderByDescending(x => x.EntryBytes).ThenBy(x => x.Name, StringComparer.Ordinal).ToArray();

        sb.AppendLine("\nTOP 20 LARGEST TOOLS (by serialized entry bytes):");
        for (int i = 0; i < Math.Min(20, toolStats.Length); i++)
        {
            var x = toolStats[i];
            sb.AppendLine($"{i + 1}. {x.Name} | total={x.EntryBytes}B | schema={x.SchemaBytes}B | desc={x.DescBytes}B ({x.DescChars} chars) | family={x.Family} | props={x.PropCount} (req={x.ReqCount}) | depth={x.MaxDepth} | enums={x.EnumCount} | defs={x.DefsCount}");
        }

        sb.AppendLine("\nALL 81 TOOLS RANKED:");
        foreach (var x in toolStats)
        {
            sb.AppendLine($"{x.Name}|family={x.Family}|total={x.EntryBytes}|schema={x.SchemaBytes}|desc={x.DescBytes}|descChars={x.DescChars}|props={x.PropCount}|req={x.ReqCount}|depth={x.MaxDepth}|enums={x.EnumCount}|defs={x.DefsCount}|desc={x.Description}");
        }

        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "detailed_baseline_report.txt"), sb.ToString());
    }
}
