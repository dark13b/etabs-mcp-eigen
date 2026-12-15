using System.ComponentModel;
using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class AnalysisResultToolRegistrationTests
{
    [Fact]
    public void Pier_and_spandrel_force_metadata_does_not_claim_a_global_coordinate_convention()
    {
        var descriptions = new[] { nameof(AnalysisResultTools.GetPierForces), nameof(AnalysisResultTools.GetSpandrelForces) }
            .Select(methodName => typeof(AnalysisResultTools).GetMethod(methodName)!.GetCustomAttribute<DescriptionAttribute>()!.Description)
            .ToArray();

        Assert.Equal(
            [
                "Read integrated axial force, shear, and moment for a shear wall pier label.",
                "Read integrated shear force and bending moment for a spandrel beam label."
            ],
            descriptions);
    }

    [Fact]
    public void Initial_result_tools_have_stable_catalog_names()
    {
        var actualNames = typeof(AnalysisResultTools).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .Select(attribute =>
                attribute.Name
                ?? throw new InvalidOperationException(
                    "A method decorated with McpServerToolAttribute has no tool name."))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["get_area_forces", "get_base_reactions", "get_frame_forces", "get_joint_displacements", "get_joint_reactions", "get_modal_participation", "get_pier_forces", "get_shell_stresses", "get_spandrel_forces", "get_story_drifts"], actualNames);
    }
}
