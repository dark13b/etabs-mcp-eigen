using System.ComponentModel;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

public enum ModelInventoryKind
{
    Stories,
    Points,
    Restraints,
    Frames,
    Areas,
    Links,
    Materials,
    FrameSections,
    SlabSections,
    WallSections,
    LinkProperties,
    LoadPatterns,
    AutoLateral,
    LoadCases,
    LoadCombos,
    Groups,
    Diaphragms,
    PierLabels,
    SpandrelLabels,
    GridSystems,
    LoadAssignments,
    MassSource,
    DesignPreferences,
    FileInfo,
    Units,
    AreaSprings,
    PointSprings,
    AreaAutoMesh,
    Openings,
    PDeltaOptions,
    ResponseSpectrumFunctions,
    ConcreteDesignPreferences,
    ConcreteDesignOverwrites,
    DesignStrengthCombos,
    GroupMemberships,
    FramesDetailed,
    AreasDetailed,
    PointsDetailed
}

public enum AnalysisResultKind
{
    BaseReactions,
    JointDisplacements,
    JointReactions,
    FrameForces,
    AreaForces,
    ShellStresses,
    PierForces,
    SpandrelForces,
    StoryDrifts,
    ModalParticipation
}

public enum DesignSummaryKind
{
    Steel,
    ConcreteBeam,
    ConcreteColumn,
    ShearWallPier,
    ShearWallSpandrel,
    SlabPunching
}

[McpServerToolType]
public sealed class CompactWorkflowTools(
    ModelInspectionService inspections,
    AnalysisResultsService analysisResults,
    DesignResultsService designResults,
    ResultPresentationService presentation,
    PermissionPolicy permissions,
    ToolExecutor executor)
{
    [McpServerTool(Name = "query_model_inventory", ReadOnly = true, OpenWorld = false)]
    [Description("Query typed model inventory (stories, points/points_detailed, restraints, frames/frames_detailed, areas/areas_detailed, openings, links, materials, sections, springs, area_auto_mesh, loads, seismic/RS/P-Delta, groups, diaphragms, piers, spandrels, grids, mass, design prefs/overwrites, units, file info).")]
    public Task<CallToolResult> QueryModelInventory(
        ModelInventoryKind kind,
        string? cursor = null,
        int limit = 100,
        string? namePattern = null,
        string? pattern = null,
        string? objectType = null,
        string? story = null,
        ResultDetail detail = ResultDetail.Compact,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("query_model_inventory", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            if (!Enum.IsDefined(kind))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported model inventory kind '{kind}'.");
            }

            switch (kind)
            {
                case ModelInventoryKind.Stories:
                    if (detail == ResultDetail.Summary && !countOnly)
                    {
                        var all = await inspections.GetStoriesFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatStories(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
                    }
                    else
                    {
                        var page = await inspections.GetStoriesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatStories(page.Items, page.Total, detail, fields, countOnly, page.NextCursor);
                    }
                case ModelInventoryKind.Points:
                    if (detail == ResultDetail.Summary && !countOnly)
                    {
                        var all = await inspections.GetPointsFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatPoints(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
                    }
                    else
                    {
                        var page = await inspections.GetPointsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatPoints(page.Items, page.Total, detail, fields, countOnly, page.NextCursor);
                    }
                case ModelInventoryKind.Frames:
                    if (detail == ResultDetail.Summary && !countOnly)
                    {
                        var all = await inspections.GetFramesFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatFrames(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
                    }
                    else
                    {
                        var page = await inspections.GetFramesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatFrames(page.Items, page.Total, detail, fields, countOnly, page.NextCursor);
                    }
                case ModelInventoryKind.Areas:
                    if (detail == ResultDetail.Summary && !countOnly)
                    {
                        var all = await inspections.GetAreasFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatAreas(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
                    }
                    else
                    {
                        var page = await inspections.GetAreasPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatAreas(page.Items, page.Total, detail, fields, countOnly, page.NextCursor);
                    }
                case ModelInventoryKind.LoadAssignments:
                    if (detail == ResultDetail.Summary && !countOnly)
                    {
                        var all = await inspections.GetLoadAssignmentsFilteredAsync(pattern, objectType, namePattern, story, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatLoadAssignments(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
                    }
                    else
                    {
                        var page = await inspections.GetLoadAssignmentsPageAsync(cursor, limit, pattern, objectType, namePattern, story, token, refresh).ConfigureAwait(false);
                        return (object)CompactInspectionTableFactory.FormatLoadAssignments(page.Items, page.Total, detail, fields, countOnly, page.NextCursor);
                    }
                case ModelInventoryKind.Restraints:
                    return (object)await inspections.GetRestraintsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Links:
                    return (object)await inspections.GetLinksPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Materials:
                    return (object)await inspections.GetMaterialsDetailedPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.FrameSections:
                    return (object)await inspections.GetFrameSectionsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.SlabSections:
                    return (object)await inspections.GetSlabSectionsDetailedPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.WallSections:
                    return (object)await inspections.GetWallSectionsDetailedPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.LinkProperties:
                    return (object)await inspections.GetLinkPropertiesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.LoadPatterns:
                    return (object)await inspections.GetLoadPatternsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.AutoLateral:
                    return (object)await inspections.GetAutoLateralDefinitionsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.LoadCases:
                    return (object)await inspections.GetLoadCasesDetailedPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.LoadCombos:
                    return (object)await inspections.GetLoadCombinationsDetailedPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Groups:
                    return (object)await inspections.GetGroupsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Diaphragms:
                    return (object)await inspections.GetDiaphragmsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.PierLabels:
                    return (object)await inspections.GetPierLabelsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.SpandrelLabels:
                    return (object)await inspections.GetSpandrelLabelsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.GridSystems:
                    var grids = await inspections.GetGridSystemsFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                    return (object)CompactInspectionTableFactory.FormatGridSystems(grids, cursor, limit, inspections.CurrentModelRevision, detail, fields, countOnly);
                case ModelInventoryKind.MassSource:
                    return (object)await inspections.GetMassSourceAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.DesignPreferences:
                    return (object)await inspections.GetDesignPreferencesAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.FileInfo:
                    return (object)await inspections.GetFileInfoAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Units:
                    return (object)await inspections.GetUnitsAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.AreaSprings:
                    return (object)await inspections.GetAreaSpringsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.PointSprings:
                    return (object)await inspections.GetPointSpringsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.AreaAutoMesh:
                    return (object)await inspections.GetAreaAutoMeshAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.Openings:
                    return (object)await inspections.GetOpeningsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.PDeltaOptions:
                    return (object)await inspections.GetPDeltaOptionsAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.ResponseSpectrumFunctions:
                    return (object)await inspections.GetResponseSpectrumFunctionsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.ConcreteDesignPreferences:
                    return (object)await inspections.GetConcreteDesignPreferencesReportAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.ConcreteDesignOverwrites:
                    var owPage = await inspections.GetConcreteDesignOverwritesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                    return (object)CompactInspectionTableFactory.FormatConcreteDesignOverwrites(owPage.Items, owPage.Total, detail, fields, countOnly, owPage.NextCursor);
                case ModelInventoryKind.DesignStrengthCombos:
                    return (object)await inspections.GetDesignStrengthCombosAsync(token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.GroupMemberships:
                    return (object)await inspections.GetGroupMembershipsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
                case ModelInventoryKind.FramesDetailed:
                    var fdPage = await inspections.GetBulkObjectDetailsPageAsync("frame", cursor, limit, namePattern, story, token, refresh).ConfigureAwait(false);
                    return (object)CompactInspectionTableFactory.FormatBulkObjectDetails("frames_detailed", fdPage.Items, fdPage.Total, detail, fields, countOnly, fdPage.NextCursor);
                case ModelInventoryKind.AreasDetailed:
                    var adPage = await inspections.GetBulkObjectDetailsPageAsync("area", cursor, limit, namePattern, story, token, refresh).ConfigureAwait(false);
                    return (object)CompactInspectionTableFactory.FormatBulkObjectDetails("areas_detailed", adPage.Items, adPage.Total, detail, fields, countOnly, adPage.NextCursor);
                case ModelInventoryKind.PointsDetailed:
                    var pdPage = await inspections.GetBulkObjectDetailsPageAsync("point", cursor, limit, namePattern, story, token, refresh).ConfigureAwait(false);
                    return (object)CompactInspectionTableFactory.FormatBulkObjectDetails("points_detailed", pdPage.Items, pdPage.Total, detail, fields, countOnly, pdPage.NextCursor);
                default:
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported model inventory kind '{kind}'.");
            }
        }, cancellationToken);

    [McpServerTool(Name = "query_analysis_results", ReadOnly = true, OpenWorld = false)]
    [Description("Read governing-first structural analysis results (base reactions, joint displacements/reactions, frame forces, area forces, shell stresses, pier/spandrel forces, story drifts, modal participation) with multi-object support and resultId drilldown.")]
    public Task<CallToolResult> QueryAnalysisResults(
        AnalysisResultKind kind,
        string[]? objectNames = null,
        string? labelName = null,
        string[]? cases = null,
        string[]? combinations = null,
        ResultDetail detail = ResultDetail.Summary,
        string? cursor = null,
        int limit = 25,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("query_analysis_results", async token =>
        {
            permissions.Demand(PermissionOperation.ReadAnalysisResults);
            if (!Enum.IsDefined(kind))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported analysis result kind '{kind}'.");
            }

            return kind switch
            {
                AnalysisResultKind.BaseReactions => (object)presentation.Present(
                    await analysisResults.GetBaseReactionsResultAsync(cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.JointDisplacements => (object)presentation.Present(
                    await analysisResults.GetJointDisplacementsResultAsync(null, objectNames, cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.JointReactions => (object)presentation.Present(
                    await analysisResults.GetJointReactionsResultAsync(null, objectNames, cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.FrameForces => (object)presentation.Present(
                    await analysisResults.GetFrameForcesResultAsync(null, objectNames, cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.AreaForces => (object)presentation.Present(
                    await analysisResults.GetAreaForcesResultAsync(null, objectNames, cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.ShellStresses => (object)presentation.Present(
                    await analysisResults.GetShellStressesResultAsync(null, objectNames, cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.PierForces => (object)presentation.Present(
                    await analysisResults.GetPierForcesResultAsync(RequireLabel(labelName, "pier_forces"), cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.SpandrelForces => (object)presentation.Present(
                    await analysisResults.GetSpandrelForcesResultAsync(RequireLabel(labelName, "spandrel_forces"), cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.StoryDrifts => (object)presentation.Present(
                    await analysisResults.GetStoryDriftsResultAsync(cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                AnalysisResultKind.ModalParticipation => (object)presentation.Present(
                    await analysisResults.GetModalParticipationResultAsync(cases, combinations, token).ConfigureAwait(false), detail, cursor, limit),
                _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported analysis result kind '{kind}'.")
            };
        }, cancellationToken);

    [McpServerTool(Name = "query_design_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Read steel frame, concrete beam/column, shear wall pier/spandrel, or slab punching shear design summaries with governing demand-to-capacity ratios, reinforcement, design code, and resultId drilldown.")]
    public Task<CallToolResult> QueryDesignSummary(
        DesignSummaryKind kind,
        string[]? frameNames = null,
        ResultDetail detail = ResultDetail.Summary,
        string? cursor = null,
        int limit = 25,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("query_design_summary", async token =>
        {
            permissions.Demand(PermissionOperation.ReadAnalysisResults);
            if (!Enum.IsDefined(kind))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported design summary kind '{kind}'.");
            }

            var preferences = await inspections.GetDesignPreferencesAsync(token).ConfigureAwait(false);
            string code;
            ResultResponse presented;
            switch (kind)
            {
                case DesignSummaryKind.Steel:
                    presented = presentation.Present(
                        await designResults.GetSteelSummaryResultAsync(null, frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.SteelCode;
                    break;
                case DesignSummaryKind.ConcreteBeam:
                    presented = presentation.Present(
                        await designResults.GetConcreteBeamSummaryResultAsync(null, frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.ConcreteCode;
                    break;
                case DesignSummaryKind.ConcreteColumn:
                    presented = presentation.Present(
                        await designResults.GetConcreteColumnSummaryResultAsync(null, frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.ConcreteCode;
                    break;
                case DesignSummaryKind.ShearWallPier:
                    presented = presentation.Present(
                        await designResults.GetShearWallPierSummaryResultAsync(frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.ConcreteCode;
                    break;
                case DesignSummaryKind.ShearWallSpandrel:
                    presented = presentation.Present(
                        await designResults.GetShearWallSpandrelSummaryResultAsync(frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.ConcreteCode;
                    break;
                case DesignSummaryKind.SlabPunching:
                    presented = presentation.Present(
                        await designResults.GetSlabPunchingShearResultAsync(frameNames, token).ConfigureAwait(false), detail, cursor, limit);
                    code = preferences.ConcreteCode;
                    break;
                default:
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported design summary kind '{kind}'.");
            }

            return (object)(presented with { DesignCode = string.IsNullOrWhiteSpace(code) ? null : code });
        }, cancellationToken);

    private static string RequireLabel(string? labelName, string kindName) =>
        string.IsNullOrWhiteSpace(labelName)
            ? throw new EtabsMcpException(ErrorCode.InvalidFilter, $"query_analysis_results kind='{kindName}' requires a non-empty labelName.")
            : labelName.Trim();
}
