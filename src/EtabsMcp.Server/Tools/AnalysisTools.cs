using System.ComponentModel;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class AnalysisTools(AnalysisJobService jobs, DesignJobService designJobs, PermissionPolicy permissions, ToolExecutor executor)
{
    [McpServerTool(Name = "validate_model", ReadOnly = true, OpenWorld = false)]
    [Description("Validate structural model geometry, loads, and cases prior to analysis execution.")]
    public Task<CallToolResult> Validate(CancellationToken cancellationToken) =>
        executor.ExecuteAsync("validate_model", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await jobs.ValidateAsync(token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "run_analysis", ReadOnly = false, OpenWorld = false)]
    [Description("Start asynchronous structural analysis solver execution for the open model, optionally waiting up to 60 seconds.")]
    public Task<CallToolResult> Run(int waitSeconds = 0, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("run_analysis", async token =>
        {
            permissions.Demand(PermissionOperation.RunAnalysis);
            return (object)await jobs.StartAndWaitAsync(waitSeconds, token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "run_design", ReadOnly = false, OpenWorld = false)]
    [Description("Start asynchronous concrete, steel, or concrete_slab design calculations in ETABS (shear_wall reports NATIVE_OAPI_UNSUPPORTED), optionally waiting up to 60 seconds.")]
    public Task<CallToolResult> RunDesign(string designType, int waitSeconds = 0, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("run_design", async token =>
        {
            permissions.Demand(PermissionOperation.RunAnalysis);
            return (object)await designJobs.StartAndWaitAsync(designType, waitSeconds, token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "get_analysis_status", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect execution progress, state, and diagnostics for an active analysis job, optionally waiting up to 60 seconds.")]
    public Task<CallToolResult> GetStatus(string jobId, int waitSeconds = 0, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_analysis_status", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return (object)await jobs.GetAndWaitAsync(jobId, waitSeconds, token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "get_design_status", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect execution status and result availability for an active design job, optionally waiting up to 60 seconds.")]
    public Task<CallToolResult> GetDesignStatus(string jobId, int waitSeconds = 0, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_design_status", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return (object)await designJobs.GetAndWaitAsync(jobId, waitSeconds, token).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "cancel_analysis", ReadOnly = false, OpenWorld = false)]
    [Description("Cancel a queued analysis job before solver start (cannot abort an already-running ETABS solve; reports cancellation status).")]
    public Task<CallToolResult> Cancel(string jobId, CancellationToken cancellationToken) =>
        executor.ExecuteAsync("cancel_analysis", async _ =>
        {
            permissions.Demand(PermissionOperation.RunAnalysis);
            return await jobs.CancelAsync(jobId).ConfigureAwait(false);
        }, cancellationToken);
}
