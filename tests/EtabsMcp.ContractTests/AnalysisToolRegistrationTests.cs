using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class AnalysisToolRegistrationTests
{
    [Fact]
    public void Analysis_tools_have_stable_catalog_names()
    {
        var actualNames = typeof(AnalysisTools).GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .Select(attribute =>
                attribute.Name
                ?? throw new InvalidOperationException(
                    "A method decorated with McpServerToolAttribute has no tool name."))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["cancel_analysis", "get_analysis_status", "get_design_status", "run_analysis", "run_design", "validate_model"], actualNames);
    }
}
