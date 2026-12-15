using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class ConcreteColumnDesignSummaryToolRegistrationTests
{
    [Fact]
    public void Concrete_column_design_summary_is_read_only_and_requires_an_exact_frame_name()
    {
        var method = typeof(DesignResultTools).GetMethod("GetConcreteColumnDesignSummary");

        Assert.NotNull(method);
        var tool = method!.GetCustomAttribute<McpServerToolAttribute>();
        Assert.NotNull(tool);
        Assert.Equal("get_concrete_column_design_summary", tool!.Name);
        Assert.True(tool.ReadOnly);
        Assert.False(tool.OpenWorld);
        Assert.Equal(["frameName", "frameNames", "detail", "cursor", "limit", "cancellationToken"], method.GetParameters().Select(parameter => parameter.Name));
    }
}
