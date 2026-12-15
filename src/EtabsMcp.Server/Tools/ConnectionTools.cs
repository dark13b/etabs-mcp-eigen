using System.ComponentModel;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class ConnectionTools(
    ConnectionService connections,
    SessionStateMachine session,
    PermissionPolicy permissions,
    ToolExecutor executor,
    ServerSession? serverSession = null)
{
    [McpServerTool(Name = "get_etabs_status", ReadOnly = true, OpenWorld = false)]
    [Description("Check live ETABS process connection, session ownership, and API heartbeat (calls ETABS; use get_session_info for cached state).")]
    public Task<CallToolResult> GetStatus(CancellationToken cancellationToken) =>
        executor.ExecuteAsync("get_etabs_status", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            var snapshot = session.Snapshot;
            var connected = snapshot.State is not (SessionConnectionState.NoConnection or SessionConnectionState.Disconnected or SessionConnectionState.ConnectionLost)
                && await connections.HeartbeatAsync(token).ConfigureAwait(false);
            return new { connected, session = session.Snapshot };
        }, cancellationToken);

    [McpServerTool(Name = "start_etabs", ReadOnly = false, OpenWorld = false)]
    [Description("Launch and connect to a new server-owned ETABS 22 instance.")]
    public Task<CallToolResult> Start(CancellationToken cancellationToken) =>
        executor.ExecuteAsync("start_etabs", async token =>
        {
            permissions.Demand(PermissionOperation.StartEtabs);
            return await connections.StartAsync(token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "attach_to_etabs", ReadOnly = false, OpenWorld = false)]
    [Description("Attach to a running user-owned ETABS instance and inspect its model. When multiple ETABS instances are running, pass an explicit `processId` (and optional `expectedStartTimeUtc` to guard against PID reuse); omitting `processId` refuses ambiguous multi-instance attachment.")]
    public Task<CallToolResult> Attach(int? processId = null, DateTimeOffset? expectedStartTimeUtc = null, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("attach_to_etabs", async token =>
        {
            permissions.Demand(PermissionOperation.AttachEtabs);
            return await connections.AttachAsync(processId, expectedStartTimeUtc, token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "open_model", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Open an existing .EDB model in the connected ETABS instance, replacing the currently open model. Requires an active connection (start_etabs or attach_to_etabs first). `path` must be an existing .edb file under a configured allowlisted root; otherwise the call fails with a path-not-allowed or invalid-model-file error. Returns the canonical path and model revision.")]
    public Task<CallToolResult> OpenModel(string path, CancellationToken cancellationToken) =>
        executor.ExecuteAsync("open_model", async token =>
        {
            permissions.Demand(session.Snapshot.Ownership == ConnectionOwnership.StartedByServer
                ? PermissionOperation.OpenModelOnServerOwned
                : PermissionOperation.OpenModelOnAttached);
            await connections.OpenModelAsync(path, token).ConfigureAwait(false);
            return new { path = session.Snapshot.ModelPath, revision = session.Snapshot.ModelRevision };
        }, cancellationToken);

    [McpServerTool(Name = "disconnect", ReadOnly = false, OpenWorld = false)]
    [Description("Release the API connection while leaving the ETABS instance running.")]
    public Task<CallToolResult> Disconnect(CancellationToken cancellationToken) =>
        executor.ExecuteAsync("disconnect", async token =>
        {
            permissions.Demand(PermissionOperation.Disconnect);
            await connections.DisconnectAsync(token).ConfigureAwait(false);
            return new { disconnected = true };
        }, cancellationToken);

    [McpServerTool(Name = "prepare_close_etabs", ReadOnly = true, OpenWorld = false)]
    [Description("Generate a confirmation challenge bound to the `save` flag and model revision for closing an open server-owned ETABS model (requires out-of-band local human approval before close_etabs will execute).")]
    public Task<CallToolResult> PrepareClose(bool save = false, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("prepare_close_etabs", async token =>
        {
            permissions.Demand(session.Snapshot.Ownership == ConnectionOwnership.StartedByServer
                ? PermissionOperation.CloseServerOwnedEtabs
                : PermissionOperation.CloseAttachedEtabs);
            var confirmation = await connections.PrepareCloseAsync(save, token).ConfigureAwait(false);
            return new { confirmationToken = confirmation.Token, expiresAt = confirmation.ExpiresAt, save, humanApprovalRequired = true };
        }, cancellationToken);

    [McpServerTool(Name = "close_etabs", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Close the server-owned ETABS instance, saving the model first when `save` is true. When a model is open, `confirmationToken` from prepare_close_etabs is required; it can be omitted only when connected with no model open. Ends the session connection.")]
    public Task<CallToolResult> Close(bool save, string? confirmationToken = null, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("close_etabs", async token =>
        {
            permissions.Demand(session.Snapshot.Ownership == ConnectionOwnership.StartedByServer
                ? PermissionOperation.CloseServerOwnedEtabs
                : PermissionOperation.CloseAttachedEtabs);
            await connections.CloseAsync(save, confirmationToken, token).ConfigureAwait(false);
            return new { closed = true, saved = save };
        }, cancellationToken);

    [McpServerTool(Name = "get_session_info", ReadOnly = true, OpenWorld = false)]
    [Description("Read cached server session state, model revision, and cumulative runtime COM/STA telemetry without calling ETABS (unlike get_etabs_status, no live heartbeat).")]
    public Task<CallToolResult> GetSessionInfo(CancellationToken cancellationToken) =>
        executor.ExecuteAsync("get_session_info", _ =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            var snapshot = serverSession is null
                ? session.Snapshot
                : session.Snapshot with { RuntimeTelemetry = serverSession.CaptureTelemetry() };
            return Task.FromResult<object>(snapshot);
        }, cancellationToken);
}
