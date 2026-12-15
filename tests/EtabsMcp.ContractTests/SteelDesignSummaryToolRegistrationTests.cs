using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class SteelDesignSummaryToolRegistrationTests
{
    [Fact]
    public void Steel_design_summary_is_read_only_and_requires_an_exact_frame_name()
    {
        var method = typeof(DesignResultTools).GetMethod(nameof(DesignResultTools.GetSteelDesignSummary))!;
        var tool = method.GetCustomAttribute<McpServerToolAttribute>()!;

        Assert.Equal("get_steel_design_summary", tool.Name);
        Assert.True(tool.ReadOnly);
        Assert.Equal(["frameName", "frameNames", "detail", "cursor", "limit", "cancellationToken"], method.GetParameters().Select(parameter => parameter.Name));
    }
}
