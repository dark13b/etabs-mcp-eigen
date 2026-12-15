using System.ComponentModel;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class ChangeSetTools(ChangeSetService changes, PermissionPolicy permissions, ToolExecutor executor)
{
    [McpServerTool(Name = "preview_change_set", ReadOnly = true, OpenWorld = false)]
    [Description("Preview and validate a transactional batch of mutations on an existing model and get a confirmation token (use create_model_batch for new models).")]
    public Task<CallToolResult> Preview(string changeSetId, string expectedModelRevision, ChangeSetOperation[] operations, CancellationToken cancellationToken = default) =>
        Execute("preview_change_set", token => changes.PreviewAsync(changeSetId, expectedModelRevision, operations, token), cancellationToken);

    [McpServerTool(Name = "apply_change_set", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Apply a previously previewed change set to an existing model using its valid confirmation token.")]
    public Task<CallToolResult> Apply(string changeSetId, string confirmationToken, CancellationToken cancellationToken = default) =>
        Execute("apply_change_set", token => changes.ApplyAsync(changeSetId, confirmationToken, token), cancellationToken);

    [McpServerTool(Name = "restore_backup", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Restore an existing ETABS model from a timestamped backup copy created before change-set mutation.")]
    public Task<CallToolResult> RestoreBackup(string backupPath, CancellationToken cancellationToken = default) =>
        Execute("restore_backup", token => changes.RestoreBackupAsync(backupPath, token), cancellationToken);

    private Task<CallToolResult> Execute<T>(string name, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(name, async token => { permissions.Demand(PermissionOperation.EditModel); return (object)(await action(token).ConfigureAwait(false))!; }, cancellationToken);
}
