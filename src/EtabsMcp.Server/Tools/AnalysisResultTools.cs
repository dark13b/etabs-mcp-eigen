using System.ComponentModel;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class AnalysisResultTools(
    AnalysisResultsService results,
    ResultPresentationService presentation,
    PermissionPolicy permissions,
    ToolExecutor executor)
{
    [McpServerTool(Name = "get_base_reactions", ReadOnly = true, OpenWorld = false)]
    [Description("Read global base reaction forces and overturning moments for selected cases or combinations (use get_joint_reactions for individual supports).")]
    public Task<CallToolResult> GetBaseReactions(
        string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_base_reactions", token => results.GetBaseReactionsResultAsync(cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_joint_displacements", ReadOnly = true, OpenWorld = false)]
    [Description("Read translation and rotation displacements for one or more point objects and selected cases.")]
    public Task<CallToolResult> GetJointDisplacements(
        string? pointName = null, string[]? objectNames = null, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_joint_displacements", token => results.GetJointDisplacementsResultAsync(pointName, objectNames, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_joint_reactions", ReadOnly = true, OpenWorld = false)]
    [Description("Read individual point support reaction forces and moments for one or more joints (use get_base_reactions for global totals).")]
    public Task<CallToolResult> GetJointReactions(
        string? pointName = null, string[]? objectNames = null, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_joint_reactions", token => results.GetJointReactionsResultAsync(pointName, objectNames, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_frame_forces", ReadOnly = true, OpenWorld = false)]
    [Description("Read station axial, shear, and moment forces along one or more frame objects.")]
    public Task<CallToolResult> GetFrameForces(
        string? frameName = null, string[]? frameNames = null, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_frame_forces", token => results.GetFrameForcesResultAsync(frameName, frameNames, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_area_forces", ReadOnly = true, OpenWorld = false)]
    [Description("Read integrated shell section forces (membrane, bending, transverse shear) for one or more area objects (use get_shell_stresses for stresses).")]
    public Task<CallToolResult> GetAreaForces(
        string? areaName = null, string[]? objectNames = null, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_area_forces", token => results.GetAreaForcesResultAsync(areaName, objectNames, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_shell_stresses", ReadOnly = true, OpenWorld = false)]
    [Description("Read top, bottom, and mid-surface shell stresses for one or more area objects (use get_area_forces for integrated section forces).")]
    public Task<CallToolResult> GetShellStresses(
        string? areaName = null, string[]? objectNames = null, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_shell_stresses", token => results.GetShellStressesResultAsync(areaName, objectNames, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_pier_forces", ReadOnly = true, OpenWorld = false)]
    [Description("Read integrated axial force, shear, and moment for a shear wall pier label.")]
    public Task<CallToolResult> GetPierForces(
        string labelName, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_pier_forces", token => results.GetPierForcesResultAsync(labelName, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_spandrel_forces", ReadOnly = true, OpenWorld = false)]
    [Description("Read integrated shear force and bending moment for a spandrel beam label.")]
    public Task<CallToolResult> GetSpandrelForces(
        string labelName, string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_spandrel_forces", token => results.GetSpandrelForcesResultAsync(labelName, cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_story_drifts", ReadOnly = true, OpenWorld = false)]
    [Description("Read story drift ratios and controlling displacement locations across stories.")]
    public Task<CallToolResult> GetStoryDrifts(
        string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_story_drifts", token => results.GetStoryDriftsResultAsync(cases, combinations, token), detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_modal_participation", ReadOnly = true, OpenWorld = false)]
    [Description("Read modal periods, frequencies, and mass participation ratios across modes.")]
    public Task<CallToolResult> GetModalParticipation(
        string[]? cases = null, string[]? combinations = null, ResultDetail detail = ResultDetail.Summary,
        string? cursor = null, int limit = 25, CancellationToken cancellationToken = default) =>
        Execute("get_modal_participation", token => results.GetModalParticipationResultAsync(cases, combinations, token), detail, cursor, limit, cancellationToken);

    private Task<CallToolResult> Execute<T>(
        string operation,
        Func<CancellationToken, Task<StoredResult<T>>> read,
        ResultDetail detail,
        string? cursor,
        int limit,
        CancellationToken cancellationToken) =>
        executor.ExecuteAsync(operation, async token =>
        {
            permissions.Demand(PermissionOperation.ReadAnalysisResults);
            var stored = await read(token).ConfigureAwait(false);
            return (object)presentation.Present(stored, detail, cursor, limit);
        }, cancellationToken);
}
