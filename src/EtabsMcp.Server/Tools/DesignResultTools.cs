using System.ComponentModel;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class DesignResultTools(
    DesignResultsService results,
    ResultPresentationService presentation,
    ModelInspectionService inspections,
    PermissionPolicy permissions,
    ToolExecutor executor)
{
    [McpServerTool(Name = "get_steel_design_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Read steel frame demand-to-capacity ratios, governing combinations, and status (steel frames only; use get_concrete_* for concrete).")]
    public Task<CallToolResult> GetSteelDesignSummary(
        string? frameName = null, string[]? frameNames = null, ResultDetail detail = ResultDetail.Summary, string? cursor = null, int limit = 25,
        CancellationToken cancellationToken = default) =>
        Execute("get_steel_design_summary", token => results.GetSteelSummaryResultAsync(frameName, frameNames, token), p => p.SteelCode, detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_concrete_beam_design_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Read concrete beam top, bottom, and shear reinforcement requirements for one or more frames (concrete beams only).")]
    public Task<CallToolResult> GetConcreteBeamDesignSummary(
        string? frameName = null, string[]? frameNames = null, ResultDetail detail = ResultDetail.Summary, string? cursor = null, int limit = 25,
        CancellationToken cancellationToken = default) =>
        Execute("get_concrete_beam_design_summary", token => results.GetConcreteBeamSummaryResultAsync(frameName, frameNames, token), p => p.ConcreteCode, detail, cursor, limit, cancellationToken);

    [McpServerTool(Name = "get_concrete_column_design_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Read concrete column longitudinal steel area, P-M-M ratios, and shear ties for one or more frames (concrete columns only).")]
    public Task<CallToolResult> GetConcreteColumnDesignSummary(
        string? frameName = null, string[]? frameNames = null, ResultDetail detail = ResultDetail.Summary, string? cursor = null, int limit = 25,
        CancellationToken cancellationToken = default) =>
        Execute("get_concrete_column_design_summary", token => results.GetConcreteColumnSummaryResultAsync(frameName, frameNames, token), p => p.ConcreteCode, detail, cursor, limit, cancellationToken);

    private Task<CallToolResult> Execute<T>(
        string operation,
        Func<CancellationToken, Task<StoredResult<T>>> read,
        Func<DesignPreferencesInfo, string> designCode,
        ResultDetail detail,
        string? cursor,
        int limit,
        CancellationToken cancellationToken) =>
        executor.ExecuteAsync(operation, async token =>
        {
            permissions.Demand(PermissionOperation.ReadAnalysisResults);
            var stored = await read(token).ConfigureAwait(false);
            // Delegate directly to ModelInspectionService so StartedByServer caches per revision
            // while externally-attached GUI models always perform fresh targeted reads (ENG-01).
            var preferences = await inspections.GetDesignPreferencesAsync(token).ConfigureAwait(false);
            var code = designCode(preferences);
            return (object)(presentation.Present(stored, detail, cursor, limit) with
            {
                DesignCode = string.IsNullOrWhiteSpace(code) ? null : code
            });
        }, cancellationToken);
}
