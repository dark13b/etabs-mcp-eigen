using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class ModelReadToolRegistrationTests
{
    [Fact]
    public void Initial_model_read_tools_are_discoverable_with_stable_names()
    {
        var toolType = typeof(ModelReadTools);
        Assert.NotNull(toolType.GetCustomAttribute<McpServerToolTypeAttribute>());

        var actualNames = toolType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .Select(attribute =>
                attribute.Name
                ?? throw new InvalidOperationException(
                    "A method decorated with McpServerToolAttribute has no tool name."))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            [
                "get_design_preferences", "get_file_info", "get_mass_source", "get_model_summary", "get_object_details", "get_units", "list_areas", "list_auto_lateral_definitions", "list_diaphragms", "list_frame_sections",
                "list_frames", "list_grid_systems", "list_groups", "list_link_properties", "list_links", "list_load_assignments", "list_load_cases", "list_load_combos",
                "list_load_patterns", "list_materials", "list_pier_labels", "list_points", "list_restraints",
                "list_slab_sections", "list_spandrel_labels", "list_stories", "list_wall_sections"
            ],
            actualNames);
    }
}
