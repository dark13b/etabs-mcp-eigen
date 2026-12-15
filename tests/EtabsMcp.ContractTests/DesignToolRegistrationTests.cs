using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class DesignToolRegistrationTests
{
    [Fact]
    public void Design_tools_expose_only_concrete_or_steel_submission_and_read_only_status()
    {
        var run = typeof(AnalysisTools).GetMethod(nameof(AnalysisTools.RunDesign))!;
        var status = typeof(AnalysisTools).GetMethod(nameof(AnalysisTools.GetDesignStatus))!;

        Assert.Equal("designType", Assert.Single(run.GetParameters(), parameter => parameter.Name == "designType").Name);
        Assert.False(run.GetCustomAttribute<McpServerToolAttribute>()!.ReadOnly);
        Assert.True(status.GetCustomAttribute<McpServerToolAttribute>()!.ReadOnly);
        Assert.Equal("get_design_status", status.GetCustomAttribute<McpServerToolAttribute>()!.Name);
    }
}
