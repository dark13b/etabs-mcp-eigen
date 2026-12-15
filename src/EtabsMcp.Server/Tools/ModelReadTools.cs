using System.ComponentModel;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class ModelReadTools(
    ModelInspectionService inspections,
    PermissionPolicy permissions,
    ToolExecutor executor,
    EtabsMcpConfiguration? configuration = null)
{
    private bool UseLegacyWireSchema(ResultDetail? detail, string[]? fields, bool countOnly) =>
        detail is null
        && fields is null
        && !countOnly
        && (configuration?.CatalogProfile ?? CatalogProfile.LegacyFull) == CatalogProfile.LegacyFull;
    [McpServerTool(Name = "get_model_summary", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect model file metadata, lock status, units, and structural object counts.")]
    public Task<CallToolResult> GetModelSummary(bool refresh = false, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_model_summary", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetSummaryAsync(token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "get_file_info", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect model file path, lock state, file size, and timestamp on disk.")]
    public Task<CallToolResult> GetFileInfo(bool refresh = false, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_file_info", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetFileInfoAsync(token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "get_units", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect ETABS model active force, length, and temperature unit system.")]
    public Task<CallToolResult> GetUnits(bool refresh = false, CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_units", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetUnitsAsync(token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "list_stories", ReadOnly = true, OpenWorld = false)]
    [Description("List story definitions, elevations, and story heights in the model.")]
    public Task<CallToolResult> ListStories(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_stories", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)await inspections.GetStoriesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            }

            var effectiveDetail = detail ?? ResultDetail.Compact;
            if (effectiveDetail == ResultDetail.Summary && !countOnly)
            {
                var all = await inspections.GetStoriesFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                return (object)CompactInspectionTableFactory.FormatStories(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
            }

            var page = await inspections.GetStoriesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            return (object)CompactInspectionTableFactory.FormatStories(page.Items, page.Total, effectiveDetail, fields, countOnly, page.NextCursor);
        }, cancellationToken);

    [McpServerTool(Name = "list_points", ReadOnly = true, OpenWorld = false)]
    [Description("List point objects with global coordinates in canonical units.")]
    public Task<CallToolResult> ListPoints(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_points", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)await inspections.GetPointsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            }

            var effectiveDetail = detail ?? ResultDetail.Compact;
            if (effectiveDetail == ResultDetail.Summary && !countOnly)
            {
                var all = await inspections.GetPointsFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                return (object)CompactInspectionTableFactory.FormatPoints(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
            }

            var page = await inspections.GetPointsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            return (object)CompactInspectionTableFactory.FormatPoints(page.Items, page.Total, effectiveDetail, fields, countOnly, page.NextCursor);
        }, cancellationToken);

    [McpServerTool(Name = "list_restraints", ReadOnly = true, OpenWorld = false)]
    [Description("List support restraint conditions and degrees of freedom for point objects.")]
    public Task<CallToolResult> ListRestraints(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_restraints", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetRestraintsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "list_frames", ReadOnly = true, OpenWorld = false)]
    [Description("List frame objects with connectivity endpoints and assigned section properties.")]
    public Task<CallToolResult> ListFrames(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_frames", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)await inspections.GetFramesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            }

            var effectiveDetail = detail ?? ResultDetail.Compact;
            if (effectiveDetail == ResultDetail.Summary && !countOnly)
            {
                var all = await inspections.GetFramesFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                return (object)CompactInspectionTableFactory.FormatFrames(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
            }

            var page = await inspections.GetFramesPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            return (object)CompactInspectionTableFactory.FormatFrames(page.Items, page.Total, effectiveDetail, fields, countOnly, page.NextCursor);
        }, cancellationToken);

    [McpServerTool(Name = "list_frame_sections", ReadOnly = true, OpenWorld = false)]
    [Description("List defined frame cross-section properties and section types.")]
    public Task<CallToolResult> ListFrameSections(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_frame_sections", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetFrameSectionsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "list_load_patterns", ReadOnly = true, OpenWorld = false)]
    [Description("List defined load patterns, pattern types, and self-weight multipliers.")]
    public Task<CallToolResult> ListLoadPatterns(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("list_load_patterns", async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return await inspections.GetLoadPatternsPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
        }, cancellationToken);

    [McpServerTool(Name = "list_auto_lateral_definitions", ReadOnly = true, OpenWorld = false)]
    [Description("List code-generated wind and seismic auto-lateral load definitions per pattern.")]
    public Task<CallToolResult> ListAutoLateralDefinitions(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_auto_lateral_definitions", token => inspections.GetAutoLateralDefinitionsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_materials", ReadOnly = true, OpenWorld = false)]
    [Description("List material definitions and ETABS material types.")]
    public Task<CallToolResult> ListMaterials(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_materials", token => inspections.GetMaterialsDetailedPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_load_cases", ReadOnly = true, OpenWorld = false)]
    [Description("List defined analysis load cases and case solver types.")]
    public Task<CallToolResult> ListLoadCases(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_load_cases", token => inspections.GetLoadCasesDetailedPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_load_combos", ReadOnly = true, OpenWorld = false)]
    [Description("List response combinations, design combination types, and component scale factors.")]
    public Task<CallToolResult> ListLoadCombinations(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_load_combos", token => inspections.GetLoadCombinationsDetailedPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_groups", ReadOnly = true, OpenWorld = false)]
    [Description("List named object selection groups in the model.")]
    public Task<CallToolResult> ListGroups(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_groups", token => inspections.GetGroupsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_diaphragms", ReadOnly = true, OpenWorld = false)]
    [Description("List rigid and semi-rigid diaphragm definitions in the model.")]
    public Task<CallToolResult> ListDiaphragms(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_diaphragms", token => inspections.GetDiaphragmsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_pier_labels", ReadOnly = true, OpenWorld = false)]
    [Description("List defined shear wall pier labels.")]
    public Task<CallToolResult> ListPierLabels(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_pier_labels", token => inspections.GetPierLabelsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_spandrel_labels", ReadOnly = true, OpenWorld = false)]
    [Description("List defined shear wall spandrel labels and multi-story span types.")]
    public Task<CallToolResult> ListSpandrelLabels(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_spandrel_labels", token => inspections.GetSpandrelLabelsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_grid_systems", ReadOnly = true, OpenWorld = false)]
    [Description("List grid system origins, orientations, and grid line definitions.")]
    public Task<CallToolResult> ListGridSystems(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_grid_systems", token => inspections.GetGridSystemsPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_areas", ReadOnly = true, OpenWorld = false)]
    [Description("List area objects with boundary polygon points, property, and story.")]
    public Task<CallToolResult> ListAreas(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_areas", async token =>
        {
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)await inspections.GetAreasPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            }

            var effectiveDetail = detail ?? ResultDetail.Compact;
            if (effectiveDetail == ResultDetail.Summary && !countOnly)
            {
                var all = await inspections.GetAreasFilteredAsync(namePattern, token, refresh).ConfigureAwait(false);
                return (object)CompactInspectionTableFactory.FormatAreas(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
            }

            var page = await inspections.GetAreasPageAsync(cursor, limit, namePattern, token, refresh).ConfigureAwait(false);
            return (object)CompactInspectionTableFactory.FormatAreas(page.Items, page.Total, effectiveDetail, fields, countOnly, page.NextCursor);
        }, cancellationToken);

    [McpServerTool(Name = "list_links", ReadOnly = true, OpenWorld = false)]
    [Description("List link objects with endpoint connectivity and assigned link property.")]
    public Task<CallToolResult> ListLinks(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_links", token => inspections.GetLinksPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_slab_sections", ReadOnly = true, OpenWorld = false)]
    [Description("List floor slab section definitions, thicknesses, and shell properties.")]
    public Task<CallToolResult> ListSlabSections(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_slab_sections", token => inspections.GetSlabSectionsDetailedPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_wall_sections", ReadOnly = true, OpenWorld = false)]
    [Description("List wall section definitions, thicknesses, and shell properties.")]
    public Task<CallToolResult> ListWallSections(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_wall_sections", token => inspections.GetWallSectionsDetailedPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "list_link_properties", ReadOnly = true, OpenWorld = false)]
    [Description("List link property definitions and ETABS link types.")]
    public Task<CallToolResult> ListLinkProperties(
        string? cursor = null,
        int limit = 100,
        [Description("Glob (*, ?).")] string? namePattern = null,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_link_properties", token => inspections.GetLinkPropertiesPageAsync(cursor, limit, namePattern, token, refresh), cancellationToken);

    [McpServerTool(Name = "get_mass_source", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect active seismic mass source definitions, flags, and pattern multipliers.")]
    public Task<CallToolResult> GetMassSource(bool refresh = false, CancellationToken cancellationToken = default) =>
        ExecuteList("get_mass_source", token => inspections.GetMassSourceAsync(token, refresh), cancellationToken);

    [McpServerTool(Name = "get_design_preferences", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect active structural design codes for steel, concrete, and composite members.")]
    public Task<CallToolResult> GetDesignPreferences(bool refresh = false, CancellationToken cancellationToken = default) =>
        ExecuteList("get_design_preferences", token => inspections.GetDesignPreferencesAsync(token, refresh), cancellationToken);

    [McpServerTool(Name = "get_object_details", ReadOnly = true, OpenWorld = false)]
    [Description("Inspect assignments, local axes, modifiers, releases, and offsets for a model object.")]
    public Task<CallToolResult> GetObjectDetails(
        string objectType,
        string name,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("get_object_details", async token =>
        {
            var details = await inspections.GetObjectDetailsAsync(objectType, name, token, refresh).ConfigureAwait(false);
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)details;
            }

            return (object)CompactInspectionTableFactory.FormatObjectDetails([details], 1, detail ?? ResultDetail.Compact, fields, countOnly);
        }, cancellationToken);

    [McpServerTool(Name = "list_load_assignments", ReadOnly = true, OpenWorld = false)]
    [Description("List assigned point, frame, and area loads filtered by pattern or location.")]
    public Task<CallToolResult> ListLoadAssignments(
        string? cursor = null,
        int limit = 100,
        [Description("Filter by load pattern name.")] string? pattern = null,
        [Description("Filter by object type ('point', 'frame', 'area', 'link').")] string? objectType = null,
        [Description("Glob (*, ?).")] string? namePattern = null,
        [Description("Filter by story name.")] string? story = null,
        ResultDetail? detail = null,
        string[]? fields = null,
        bool countOnly = false,
        bool refresh = false,
        CancellationToken cancellationToken = default) =>
        ExecuteList("list_load_assignments", async token =>
        {
            if (UseLegacyWireSchema(detail, fields, countOnly))
            {
                return (object)await inspections.GetLoadAssignmentsPageAsync(
                    cursor, limit, pattern, objectType, namePattern, story, token, refresh).ConfigureAwait(false);
            }

            var effectiveDetail = detail ?? ResultDetail.Compact;
            if (effectiveDetail == ResultDetail.Summary && !countOnly)
            {
                var all = await inspections.GetLoadAssignmentsFilteredAsync(
                    pattern, objectType, namePattern, story, token, refresh).ConfigureAwait(false);
                return (object)CompactInspectionTableFactory.FormatLoadAssignments(all, all.Count, ResultDetail.Summary, fields, countOnly: false, nextCursor: null);
            }

            var page = await inspections.GetLoadAssignmentsPageAsync(
                cursor, limit, pattern, objectType, namePattern, story, token, refresh).ConfigureAwait(false);
            return (object)CompactInspectionTableFactory.FormatLoadAssignments(page.Items, page.Total, effectiveDetail, fields, countOnly, page.NextCursor);
        }, cancellationToken);

    private Task<CallToolResult> ExecuteList<T>(string operation, Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(operation, async token =>
        {
            permissions.Demand(PermissionOperation.ReadStatus);
            return (object)(await read(token).ConfigureAwait(false))!;
        }, cancellationToken);
}
