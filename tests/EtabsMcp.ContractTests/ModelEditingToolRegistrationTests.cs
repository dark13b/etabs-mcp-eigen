using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class ModelEditingToolRegistrationTests
{
    [Fact]
    public void Initial_creation_tools_have_stable_names()
    {
        var actualNames = typeof(ModelEditingTools).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .Select(attribute =>
                attribute.Name
                ?? throw new InvalidOperationException(
                    "A method decorated with McpServerToolAttribute has no tool name."))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["add_area", "add_diaphragm", "add_frame", "add_frame_section", "add_grid_system", "add_load_case", "add_load_combo", "add_load_pattern", "add_material", "add_pier_label", "add_point", "add_slab_section", "add_spandrel_label", "add_stories", "add_wall_section", "assign_diaphragm", "assign_load", "assign_pier_label", "assign_restraint", "assign_spandrel_label", "create_model", "create_model_batch", "save_model_as", "set_mass_source"], actualNames);

        var createModel = typeof(ModelEditingTools).GetMethod(nameof(ModelEditingTools.CreateModel))!;
        Assert.True(createModel.GetCustomAttribute<McpServerToolAttribute>()!.Destructive);
    }

    [Fact]
    public void ENG03_Engineering_sensitive_creation_tool_parameters_have_no_silent_defaults()
    {
        var toolType = typeof(ModelEditingTools);
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddSlabSection), "shellType");
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddWallSection), "shellType");
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddDiaphragm), "semiRigid");
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddSpandrelLabel), "isMultiStory");
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddLoadPattern), "selfWeightMultiplier");
        AssertRequiredParameter(toolType, nameof(ModelEditingTools.AddLoadCase), "scaleFactor");
    }

    private static void AssertRequiredParameter(Type type, string methodName, string parameterName)
    {
        var method = type.GetMethod(methodName);
        Assert.NotNull(method);
        var parameter = method!.GetParameters().Single(p => p.Name == parameterName);
        Assert.False(parameter.HasDefaultValue, $"Parameter '{parameterName}' on '{methodName}' must be explicit (no silent engineering default).");
    }
}
