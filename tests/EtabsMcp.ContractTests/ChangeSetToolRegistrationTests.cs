using System.Reflection;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Server;

namespace EtabsMcp.ContractTests;

public sealed class ChangeSetToolRegistrationTests
{
    [Fact]
    public void Change_set_tools_have_stable_names_and_mutation_annotations()
    {
        var methods = typeof(ChangeSetTools).GetMethods(BindingFlags.Instance | BindingFlags.Public).Select(method => method.GetCustomAttribute<McpServerToolAttribute>()).Where(attribute => attribute is not null).ToArray();
        Assert.Equal(["apply_change_set", "preview_change_set", "restore_backup"], methods.Select(item => item!.Name).OrderBy(name => name));
        Assert.False(methods.Single(item => item!.Name == "apply_change_set")!.ReadOnly);
        Assert.True(methods.Single(item => item!.Name == "apply_change_set")!.Destructive);
        Assert.True(methods.Single(item => item!.Name == "restore_backup")!.Destructive);
    }
}
