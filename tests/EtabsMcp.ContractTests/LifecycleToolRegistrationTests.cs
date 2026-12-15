using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class LifecycleToolRegistrationTests
{
    [Fact]
    public void Lifecycle_tools_are_discoverable_with_the_stable_catalog_names()
    {
        var toolType = typeof(ConnectionTools);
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
                "attach_to_etabs",
                "close_etabs",
                "disconnect",
                "get_etabs_status",
                "get_session_info",
                "open_model",
                "prepare_close_etabs",
                "start_etabs"
            ],
            actualNames);

        var attributes = toolType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>())
            .OfType<McpServerToolAttribute>()
            .ToDictionary(attribute => attribute.Name!, StringComparer.Ordinal);

        Assert.True(attributes["close_etabs"].Destructive);
        Assert.True(attributes["open_model"].Destructive);
    }
}
