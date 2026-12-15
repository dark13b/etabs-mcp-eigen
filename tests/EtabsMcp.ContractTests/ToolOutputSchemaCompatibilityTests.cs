using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

/// <summary>
/// Guards the Claude Code tool-schema compatibility fix.
///
/// Every tool returns the native <see cref="CallToolResult"/> directly, which allows the server
/// to control <c>IsError</c> and result metadata. Output schemas remain deliberately disabled:
/// the earlier object envelope exposed an unconstrained boolean subschema <c>"data": true</c>
/// when a schema was advertised. That is legal JSON Schema, but Claude Code v2.1.186 validates
/// every entry under <c>properties</c> as a schema *object* and rejected the whole <c>tools/list</c>
/// response with <c>Invalid input (at tools.0.outputSchema.properties.data)</c>.
///
/// The fix is to stop advertising an output schema at all: <c>outputSchema</c> is optional in MCP,
/// and the tools return direct business JSON as text content. These tests assert the
/// tools as actually registered — they are built from the same reflection metadata the MCP server
/// uses — rather than against a hand-written schema fixture.
/// </summary>
public sealed class ToolOutputSchemaCompatibilityTests
{
    private static readonly Assembly ToolAssembly = typeof(ConnectionTools).Assembly;

    /// <summary>
    /// Mirrors how <c>WithToolsFromAssembly</c> discovers tools: every public instance method
    /// carrying <see cref="McpServerToolAttribute"/> on a type carrying
    /// <see cref="McpServerToolTypeAttribute"/>.
    /// </summary>
    private static IEnumerable<(Type ToolType, MethodInfo Method, McpServerToolAttribute Attribute)> DiscoverToolMethods() =>
        from type in ToolAssembly.GetTypes()
        where type.GetCustomAttribute<McpServerToolTypeAttribute>() is not null
        from method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public)
        let attribute = method.GetCustomAttribute<McpServerToolAttribute>()
        where attribute is not null
        select (type, method, attribute);

    /// <summary>
    /// Builds the real <see cref="McpServerTool"/> instances, and therefore the real protocol
    /// schemas, using the same serializer options the server passes to the MCP builder. The target
    /// instance is uninitialized because only the method signature drives schema generation; no
    /// tool body and no ETABS code is executed here.
    /// </summary>
    private static IEnumerable<Tool> BuildProtocolTools() =>
        DiscoverToolMethods().Select(discovered => McpServerTool.Create(
            discovered.Method,
            RuntimeHelpers.GetUninitializedObject(discovered.ToolType),
            new McpServerToolCreateOptions { SerializerOptions = ToolJson.CreateOptions() }).ProtocolTool);

    [Fact]
    public void Every_registered_tool_is_built_and_the_full_catalog_is_present()
    {
        var tools = BuildProtocolTools().ToArray();

        Assert.Equal(85, tools.Length);
        Assert.Equal(85, tools.Select(tool => tool.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(tools, tool => Assert.False(string.IsNullOrWhiteSpace(tool.Name)));

        // Spot-check that the stable public names survive across every tool class.
        Assert.Contains("get_etabs_status", tools.Select(tool => tool.Name));
        Assert.Contains("get_base_reactions", tools.Select(tool => tool.Name));
        Assert.Contains("add_material", tools.Select(tool => tool.Name));
        Assert.Contains("preview_change_set", tools.Select(tool => tool.Name));
        Assert.Contains("run_analysis", tools.Select(tool => tool.Name));
        Assert.Contains("get_steel_design_summary", tools.Select(tool => tool.Name));
        Assert.Contains("get_result_page", tools.Select(tool => tool.Name));
        Assert.Contains("query_model_inventory", tools.Select(tool => tool.Name));
        Assert.Contains("query_analysis_results", tools.Select(tool => tool.Name));
        Assert.Contains("query_design_summary", tools.Select(tool => tool.Name));
    }

    [Fact]
    public void Every_public_tool_method_returns_native_call_tool_result()
    {
        Assert.All(
            DiscoverToolMethods(),
            discovered => Assert.Equal(typeof(Task<CallToolResult>), discovered.Method.ReturnType));
    }

    [Fact]
    public void No_tool_advertises_an_output_schema()
    {
        var offenders = BuildProtocolTools()
            .Where(tool => tool.OutputSchema is not null)
            .Select(tool => tool.Name)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            $"These tools advertise an outputSchema that Claude Code rejects: {string.Join(", ", offenders)}.");
    }

    [Fact]
    public void No_tool_attribute_re_enables_structured_content()
    {
        var offenders = DiscoverToolMethods()
            .Where(discovered => discovered.Attribute.UseStructuredContent)
            .Select(discovered => discovered.Attribute.Name ?? discovered.Method.Name)
            .ToArray();

        Assert.True(
            offenders.Length == 0,
            "Setting UseStructuredContent re-introduces the outputSchema Claude Code rejects. "
                + $"Offending tools: {string.Join(", ", offenders)}.");
    }

    [Fact]
    public void Every_tool_still_advertises_an_object_input_schema()
    {
        var tools = BuildProtocolTools().ToArray();

        Assert.All(tools, tool =>
        {
            Assert.Equal(JsonValueKind.Object, tool.InputSchema.ValueKind);
            Assert.Equal("object", tool.InputSchema.GetProperty("type").GetString());
        });
    }

    /// <summary>
    /// The exact defect: a member typed as <see cref="object"/> exports as the boolean subschema
    /// <c>true</c>. If any advertised schema ever contains a non-object entry under
    /// <c>properties</c>, Claude Code rejects the entire tool list again.
    /// </summary>
    [Fact]
    public void No_advertised_schema_contains_a_boolean_subschema_under_properties()
    {
        foreach (var tool in BuildProtocolTools())
        {
            AssertPropertiesAreSchemaObjects(tool.Name, tool.InputSchema);

            if (tool.OutputSchema is { } outputSchema)
            {
                AssertPropertiesAreSchemaObjects(tool.Name, outputSchema);
            }
        }
    }

    private static void AssertPropertiesAreSchemaObjects(string toolName, JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object)
        {
            foreach (var member in properties.EnumerateObject())
            {
                Assert.True(
                    member.Value.ValueKind == JsonValueKind.Object,
                    $"Tool '{toolName}' advertises a non-object subschema at properties.{member.Name} "
                        + $"({member.Value.ValueKind}: {member.Value.GetRawText()}). Claude Code rejects this.");

                AssertPropertiesAreSchemaObjects(toolName, member.Value);
            }
        }

        foreach (var keyword in new[] { "items", "additionalProperties" })
        {
            if (schema.TryGetProperty(keyword, out var nested))
            {
                AssertPropertiesAreSchemaObjects(toolName, nested);
            }
        }
    }
}
