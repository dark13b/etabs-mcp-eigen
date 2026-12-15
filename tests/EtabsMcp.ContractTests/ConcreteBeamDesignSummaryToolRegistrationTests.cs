using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class ConcreteBeamDesignSummaryToolRegistrationTests
{
    [Fact]
    public void Concrete_beam_design_summary_is_read_only_and_requires_an_exact_frame_name()
    {
        var method = typeof(DesignResultTools).GetMethod("GetConcreteBeamDesignSummary");

        Assert.NotNull(method);
        var tool = method!.GetCustomAttribute<McpServerToolAttribute>();
        Assert.NotNull(tool);
        Assert.Equal("get_concrete_beam_design_summary", tool!.Name);
        Assert.True(tool.ReadOnly);
        Assert.Equal(["frameName", "frameNames", "detail", "cursor", "limit", "cancellationToken"], method.GetParameters().Select(parameter => parameter.Name));
    }
}
