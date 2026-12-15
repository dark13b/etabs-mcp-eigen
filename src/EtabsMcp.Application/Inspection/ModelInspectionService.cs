using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Concurrency;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Pagination;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Pagination;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Inspection;

public sealed partial class ModelInspectionService : IDisposable
{
    private readonly IEtabsModelReader reader;
    private readonly IEtabsModelMetadataReader? metadataReader;
    private readonly IEtabsGeometryReader? geometryReader;
    private readonly IEtabsDefinitionsReader? definitionsReader;
    private readonly IEtabsLoadAssignmentReader? loadAssignmentReader;
    private readonly IEtabsStiffnessGateway? stiffnessGateway;
    private readonly IEtabsFoundationGateway? foundationGateway;
    private readonly IEtabsLoadingAnalysisGateway? loadingAnalysisGateway;
    private readonly IEtabsConcreteDesignGateway? concreteDesignGateway;
    private readonly IEtabsPhase5ModelingGateway? phase5ModelingGateway;
    private readonly SessionStateMachine session;
    private readonly ConcurrentDictionary<string, object> sliceCache = new(StringComparer.Ordinal);
    private readonly SingleFlightCoalescer inFlight = new();
    private long invalidationEpoch;
    private int disposedFlag;

    public ModelInspectionService(
        IEtabsModelReader reader,
        SessionStateMachine session,
        IEtabsModelMetadataReader? metadataReader = null,
        IEtabsGeometryReader? geometryReader = null,
        IEtabsDefinitionsReader? definitionsReader = null,
        IEtabsLoadAssignmentReader? loadAssignmentReader = null,
        IEtabsStiffnessGateway? stiffnessGateway = null,
        IEtabsFoundationGateway? foundationGateway = null,
        IEtabsLoadingAnalysisGateway? loadingAnalysisGateway = null,
        IEtabsConcreteDesignGateway? concreteDesignGateway = null,
        IEtabsPhase5ModelingGateway? phase5ModelingGateway = null)
    {
        this.reader = reader;
        this.session = session;
        this.metadataReader = metadataReader ?? reader as IEtabsModelMetadataReader;
        this.geometryReader = geometryReader ?? reader as IEtabsGeometryReader;
        this.definitionsReader = definitionsReader ?? reader as IEtabsDefinitionsReader;
        this.loadAssignmentReader = loadAssignmentReader ?? reader as IEtabsLoadAssignmentReader;
        this.stiffnessGateway = stiffnessGateway ?? reader as IEtabsStiffnessGateway;
        this.foundationGateway = foundationGateway ?? reader as IEtabsFoundationGateway;
        this.loadingAnalysisGateway = loadingAnalysisGateway ?? reader as IEtabsLoadingAnalysisGateway;
        this.concreteDesignGateway = concreteDesignGateway ?? reader as IEtabsConcreteDesignGateway;
        this.phase5ModelingGateway = phase5ModelingGateway ?? reader as IEtabsPhase5ModelingGateway;
        this.session.StateInvalidated += OnSessionStateInvalidated;
    }

    public async Task<ModelSummary> GetSummaryAsync(CancellationToken cancellationToken = default, bool refresh = false)
    {
        if (metadataReader is not null)
        {
            var file = await GetFileInfoAsync(cancellationToken, refresh).ConfigureAwait(false);
            var units = await GetUnitsAsync(cancellationToken, refresh).ConfigureAwait(false);
            var counts = await GetCountsAsync(cancellationToken, refresh).ConfigureAwait(false);
            return new(file, units, counts);
        }

        var snapshot = await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false);
        return new(snapshot.File, snapshot.PresentUnits, snapshot.Counts);
    }

    public async Task<ModelFileInfo> GetFileInfoAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("file_info", metadataReader.ReadFileInfoAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).File;

    public async Task<PresentUnitSystem> GetUnitsAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("units", metadataReader.ReadUnitsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).PresentUnits;

    public async Task<ModelObjectCounts> GetCountsAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("counts", metadataReader.ReadCountsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Counts;

    public async Task<IReadOnlyList<StoryInfo>> GetStoriesAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("stories", metadataReader.ReadStoriesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Stories;

    public async Task<IReadOnlyList<StoryInfo>> GetStoriesFilteredAsync(
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var stories = await GetStoriesAsync(cancellationToken, refresh).ConfigureAwait(false);
        return ModelNameFilter.Apply(stories, namePattern, story => story.Name);
    }

    public async Task<PageResult<StoryInfo>> GetStoriesPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var stories = await GetStoriesAsync(cancellationToken, refresh).ConfigureAwait(false);
        return PageByName(stories, story => story.Name, cursor, limit, namePattern);
    }

    public async Task<IReadOnlyList<PointInfo>> GetPointsFilteredAsync(
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var points = geometryReader is not null
            ? await GetOrReadSliceAsync("points", geometryReader.ReadPointsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Points ?? [];
        return ModelNameFilter.Apply(points, namePattern, point => point.Name);
    }

    public async Task<PageResult<PointInfo>> GetPointsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var points = geometryReader is not null
            ? await GetOrReadSliceAsync("points", geometryReader.ReadPointsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Points ?? [];
        return PageByName(points, point => point.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<PointRestraintInfo>> GetRestraintsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var restraints = geometryReader is not null
            ? await GetOrReadSliceAsync("restraints", geometryReader.ReadRestraintsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Restraints ?? [];
        return PageByName(restraints, restraint => restraint.PointName, cursor, limit, namePattern);
    }

    public async Task<IReadOnlyList<FrameInfo>> GetFramesFilteredAsync(
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var frames = geometryReader is not null
            ? await GetOrReadSliceAsync("frames", geometryReader.ReadFramesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Frames ?? [];
        return ModelNameFilter.Apply(frames, namePattern, frame => frame.Name);
    }

    public async Task<PageResult<FrameInfo>> GetFramesPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var frames = geometryReader is not null
            ? await GetOrReadSliceAsync("frames", geometryReader.ReadFramesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Frames ?? [];
        return PageByName(frames, frame => frame.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<FrameSectionInfo>> GetFrameSectionsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var sections = definitionsReader is not null
            ? await GetOrReadSliceAsync("frame_sections", definitionsReader.ReadFrameSectionsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).FrameSections ?? [];
        var page = PageByName(sections, section => section.Name, cursor, limit, namePattern);
        var enriched = await EnrichFrameSectionsAsync(page.Items, cancellationToken).ConfigureAwait(false);
        return page with { Items = enriched };
    }

    public async Task<PageResult<LoadPatternInfo>> GetLoadPatternsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var patterns = definitionsReader is not null
            ? await GetOrReadSliceAsync("load_patterns", definitionsReader.ReadLoadPatternsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).LoadPatterns ?? [];
        return PageByName(patterns, pattern => pattern.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<AutoLateralDefinitionInfo>> GetAutoLateralDefinitionsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var patterns = definitionsReader is not null
            ? await GetOrReadSliceAsync("load_patterns", definitionsReader.ReadLoadPatternsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).LoadPatterns ?? [];
        var definitions = patterns.Select(ProjectAutoLateral).ToArray();
        var page = PageByName(definitions, definition => definition.Name, cursor, limit, namePattern);
        var enriched = await EnrichAutoLateralDefinitionsAsync(page.Items, cancellationToken).ConfigureAwait(false);
        return page with { Items = enriched };
    }

    /// <summary>
    /// Projects a load pattern onto its auto-lateral answer. Pure and static so the
    /// leftover-detection semantics are unit-testable without a snapshot or a live ETABS.
    ///
    /// The distinction that matters: a Dead pattern and an empty Quake pattern both have no
    /// auto-lateral definition, but only the second one is suspicious.
    /// <see cref="AutoLateralDefinitionInfo.AutoLateralCapableType"/> separates them, so
    /// "capable type AND no definition" identifies a leftover with no further inference.
    /// </summary>
    public static AutoLateralDefinitionInfo ProjectAutoLateral(LoadPatternInfo pattern) => new(
        pattern.Name,
        pattern.Type,
        AutoLateralCapableTypes.Contains(pattern.Type),
        pattern.AutoLateral is not null,
        pattern.AutoLateral?.Kind,
        pattern.AutoLateral?.Code);

    /// <summary>
    /// The ETABS load-pattern types that can carry an auto-lateral definition. Mirrors the
    /// gateway's probe dispatch; any type outside this set is never probed and can never
    /// report a definition.
    /// </summary>
    private static readonly HashSet<string> AutoLateralCapableTypes =
        new(["Quake", "QuakeDrift", "QuakeVerticalOnly", "Wind"], StringComparer.Ordinal);

    public async Task<PageResult<NamedTypeInfo>> GetMaterialsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var materials = definitionsReader is not null
            ? await GetOrReadSliceAsync("materials", definitionsReader.ReadMaterialsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Materials ?? [];
        return PageByName(materials, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetLoadCasesPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var cases = definitionsReader is not null
            ? await GetOrReadSliceAsync("load_cases", definitionsReader.ReadLoadCasesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).LoadCases ?? [];
        return PageByName(cases, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetLoadCombinationsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var combinations = definitionsReader is not null
            ? await GetOrReadSliceAsync("load_combinations", definitionsReader.ReadLoadCombinationsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).LoadCombinations ?? [];
        return PageByName(combinations, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetGroupsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var groups = definitionsReader is not null
            ? await GetOrReadSliceAsync("groups", definitionsReader.ReadGroupsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Groups ?? [];
        return PageByName(groups, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<DiaphragmInfo>> GetDiaphragmsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var diaphragms = definitionsReader is not null
            ? await GetOrReadSliceAsync("diaphragms", definitionsReader.ReadDiaphragmsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Diaphragms ?? [];
        return PageByName(diaphragms, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetPierLabelsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var piers = definitionsReader is not null
            ? await GetOrReadSliceAsync("pier_labels", definitionsReader.ReadPierLabelsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).PierLabels ?? [];
        return PageByName(piers, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetSpandrelLabelsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var spandrels = definitionsReader is not null
            ? await GetOrReadSliceAsync("spandrel_labels", definitionsReader.ReadSpandrelLabelsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).SpandrelLabels ?? [];
        return PageByName(spandrels, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<IReadOnlyList<GridSystemInfo>> GetGridSystemsFilteredAsync(
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var grids = geometryReader is not null
            ? await GetOrReadSliceAsync("grid_systems", geometryReader.ReadGridSystemsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).GridSystems ?? [];
        return ModelNameFilter.Apply(grids, namePattern, item => item.Name);
    }

    public async Task<PageResult<GridSystemInfo>> GetGridSystemsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var grids = geometryReader is not null
            ? await GetOrReadSliceAsync("grid_systems", geometryReader.ReadGridSystemsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).GridSystems ?? [];
        return PageByName(grids, item => item.Name, cursor, limit, namePattern);
    }

    public string CurrentModelRevision => session.Snapshot.ModelRevision;

    public async Task<IReadOnlyList<AreaInfo>> GetAreasFilteredAsync(
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var areas = geometryReader is not null
            ? await GetOrReadSliceAsync("areas", geometryReader.ReadAreasAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Areas ?? [];
        var filtered = ModelNameFilter.Apply(areas, namePattern, item => item.Name);
        return await EnrichAreasAsync(filtered, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<AreaInfo>> GetAreasPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var areas = geometryReader is not null
            ? await GetOrReadSliceAsync("areas", geometryReader.ReadAreasAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Areas ?? [];
        var page = PageByName(areas, item => item.Name, cursor, limit, namePattern);
        var enriched = await EnrichAreasAsync(page.Items, cancellationToken).ConfigureAwait(false);
        return page with { Items = enriched };
    }

    public async Task<PageResult<LinkInfo>> GetLinksPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var links = geometryReader is not null
            ? await GetOrReadSliceAsync("links", geometryReader.ReadLinksAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).Links ?? [];
        return PageByName(links, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetSlabSectionsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var areaSections = definitionsReader is not null
            ? await GetOrReadSliceAsync("area_sections", definitionsReader.ReadAreaSectionsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).AreaSections ?? [];
        var items = areaSections.Where(item => item.Type == "Floor").ToArray();
        return PageByName(items, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetWallSectionsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var areaSections = definitionsReader is not null
            ? await GetOrReadSliceAsync("area_sections", definitionsReader.ReadAreaSectionsAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).AreaSections ?? [];
        var items = areaSections.Where(item => item.Type == "Wall").ToArray();
        return PageByName(items, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<NamedTypeInfo>> GetLinkPropertiesPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var props = definitionsReader is not null
            ? await GetOrReadSliceAsync("link_properties", definitionsReader.ReadLinkPropertiesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).LinkProperties ?? [];
        return PageByName(props, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<MassSourceInfo> GetMassSourceAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("mass_source", metadataReader.ReadMassSourceAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).MassSource
              ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Mass source was unavailable in the inspection snapshot.");

    public async Task<DesignPreferencesInfo> GetDesignPreferencesAsync(CancellationToken cancellationToken = default, bool refresh = false) =>
        metadataReader is not null
            ? await GetOrReadSliceAsync("design_preferences", metadataReader.ReadDesignPreferencesAsync, refresh, cancellationToken).ConfigureAwait(false)
            : (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).DesignPreferences
              ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Design preferences were unavailable in the inspection snapshot.");

    public async Task<ObjectDetailsInfo> GetObjectDetailsAsync(
        string objectType,
        string name,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var normalizedType = objectType.Trim().ToLowerInvariant();
        if (normalizedType is not ("point" or "frame" or "area" or "link"))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Object type must be point, frame, area, or link.");
        }

        var normalizedName = ModelNameFilter.Normalize(name);
        if (geometryReader is not null)
        {
            var sliceKey = $"object_details:{normalizedType}:{normalizedName.ToLowerInvariant()}";
            var detail = await GetOrReadSliceAsync(
                sliceKey,
                ct => geometryReader.ReadObjectDetailsAsync(normalizedType, normalizedName, ct),
                refresh,
                cancellationToken).ConfigureAwait(false);
            if (detail is null)
            {
                throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"{normalizedType} object '{name}' was not found.");
            }

            return await EnrichObjectDetailsAsync(detail, cancellationToken).ConfigureAwait(false);
        }

        var details = (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).ObjectDetails ?? [];
        var found = details.FirstOrDefault(item => item.ObjectType == normalizedType &&
            string.Equals(item.Name, normalizedName, StringComparison.OrdinalIgnoreCase))
            ?? throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"{normalizedType} object '{name}' was not found.");
        return await EnrichObjectDetailsAsync(found, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<LoadAssignmentInfo>> GetLoadAssignmentsPageAsync(
        string? cursor,
        int limit,
        string? pattern = null,
        string? objectType = null,
        string? namePattern = null,
        string? story = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var normalizedPattern = ModelNameFilter.Normalize(pattern);
        var normalizedName = ModelNameFilter.Normalize(namePattern);
        var normalizedStory = ModelNameFilter.Normalize(story);
        var normalizedType = objectType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalizedType.Length > 0 && normalizedType is not ("point" or "frame" or "area" or "link"))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Object type must be point, frame, area, or link.");
        }

        IReadOnlyList<LoadAssignmentInfo> assignments;
        IReadOnlyList<ObjectDetailsInfo>? snapshotDetails = null;
        if (loadAssignmentReader is not null)
        {
            var requestedType = normalizedType.Length > 0 ? normalizedType : null;
            var sliceKey = $"load_assignments:{normalizedType}";
            assignments = await GetOrReadSliceAsync(
                sliceKey,
                ct => loadAssignmentReader.ReadLoadAssignmentsAsync(requestedType, null, ct),
                refresh,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var snapshot = await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false);
            assignments = snapshot.LoadAssignments ?? [];
            snapshotDetails = snapshot.ObjectDetails ?? [];
        }

        // Only merge via loadingAnalysisGateway on fallback snapshot paths;
        // loadAssignmentReader.ReadLoadAssignmentsAsync already reads all FrameObj.GetLoadDistributed records.
        if (loadAssignmentReader is null && loadingAnalysisGateway is not null && (normalizedType.Length == 0 || normalizedType == "frame"))
        {
            assignments = await MergeFrameDistributedLoadsAsync(assignments, normalizedName, cancellationToken, refresh).ConfigureAwait(false);
        }

        var filtered = ModelNameFilter.Apply(assignments, pattern, item => item.Pattern);
        filtered = ModelNameFilter.Apply(filtered, namePattern, item => item.ObjectName);
        if (normalizedType.Length > 0)
        {
            filtered = filtered.Where(item => item.ObjectType == normalizedType).ToArray();
        }

        if (normalizedStory.Length > 0 && filtered.Count > 0)
        {
            var namesOnStory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (snapshotDetails is not null)
            {
                foreach (var detail in snapshotDetails)
                {
                    if (ModelNameFilter.Apply([detail], story, item => item.Story ?? string.Empty).Count == 1)
                    {
                        namesOnStory.Add($"{detail.ObjectType}\n{detail.Name}");
                    }
                }
            }
            else if (geometryReader is not null)
            {
                var distinctTypes = filtered
                    .Select(item => item.ObjectType)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(type => type, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var sliceKey = $"object_stories:{string.Join(',', distinctTypes)}";
                var storiesByObject = await GetOrReadSliceAsync(
                    sliceKey,
                    ct => geometryReader.ReadObjectStoriesAsync(distinctTypes, ct),
                    refresh,
                    cancellationToken).ConfigureAwait(false);
                foreach (var entry in storiesByObject)
                {
                    if (ModelNameFilter.Apply([entry.Value ?? string.Empty], story, value => value).Count == 1)
                    {
                        namesOnStory.Add($"{entry.Key.ObjectType}\n{entry.Key.Name}");
                    }
                }
            }
            else
            {
                var fallbackDetails = (await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false)).ObjectDetails ?? [];
                foreach (var detail in fallbackDetails)
                {
                    if (ModelNameFilter.Apply([detail], story, item => item.Story ?? string.Empty).Count == 1)
                    {
                        namesOnStory.Add($"{detail.ObjectType}\n{detail.Name}");
                    }
                }
            }

            filtered = filtered.Where(item => namesOnStory.Contains($"{item.ObjectType}\n{item.ObjectName}")).ToArray();
        }

        var contentDigest = ComputeSliceDigest(filtered);
        var queryKey = $"pattern:{normalizedPattern}|type:{normalizedType}|name:{normalizedName}|story:{normalizedStory}|digest:{contentDigest}";
        return CursorPaginator.Page(filtered, cursor, limit, session.Snapshot.ModelRevision, queryKey);
    }

    public async Task<IReadOnlyList<LoadAssignmentInfo>> GetLoadAssignmentsFilteredAsync(
        string? pattern = null,
        string? objectType = null,
        string? namePattern = null,
        string? story = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var page = await GetLoadAssignmentsPageAsync(
            cursor: null,
            limit: int.MaxValue,
            pattern: pattern,
            objectType: objectType,
            namePattern: namePattern,
            story: story,
            cancellationToken: cancellationToken,
            refresh: refresh).ConfigureAwait(false);
        return page.Items;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposedFlag, 1) != 0)
        {
            return;
        }

        session.StateInvalidated -= OnSessionStateInvalidated;
        sliceCache.Clear();
        inFlight.Clear();
    }

    private PageResult<T> PageByName<T>(IReadOnlyList<T> source, Func<T, string> selector, string? cursor, int limit, string? pattern)
    {
        var filtered = ModelNameFilter.Apply(source, pattern, selector);
        var queryKey = $"name:{ModelNameFilter.Normalize(pattern)}|digest:{ComputeSliceDigest(filtered)}";
        return CursorPaginator.Page(filtered, cursor, limit, session.Snapshot.ModelRevision, queryKey);
    }

    private static readonly JsonSerializerOptions DigestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private static string ComputeSliceDigest<T>(IReadOnlyList<T> items)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(items, DigestJsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).AsSpan(0, 16).ToString();
    }

    private Task<ModelInspectionSnapshot> ReadFallbackSnapshotAsync(CancellationToken cancellationToken, bool refresh) =>
        GetOrReadSliceAsync("full_snapshot", reader.ReadSnapshotAsync, refresh, cancellationToken);

    private async Task<T> GetOrReadSliceAsync<T>(
        string sliceKey,
        Func<CancellationToken, Task<T>> factory,
        bool refresh,
        CancellationToken cancellationToken)
    {
        var currentSession = RequireOpenSession();
        // Process ownership (StartedByServer) does NOT guarantee exclusive control of ETABS
        // model state because ETABS runs an interactive desktop GUI where an engineer can edit
        // frame sections, materials, loads, restraints, diaphragms, model locks, analysis
        // settings, or design preferences without changing object counts or MCP revisions.
        // Always read fresh targeted slices from ETABS across calls while preserving concurrent
        // in-flight coalescing.
        const bool canCache = false;
        var epoch = Volatile.Read(ref invalidationEpoch);
        var fullKey = BuildCacheKey(currentSession, epoch, sliceKey);

        if (canCache && !refresh && sliceCache.TryGetValue(fullKey, out var cached))
        {
            TelemetryContext.Current?.RecordCacheHit(true);
            return (T)cached;
        }

        TelemetryContext.Current?.RecordCacheHit(false);

        if (refresh)
        {
            var fresh = await factory(cancellationToken).ConfigureAwait(false);
            if (canCache && fresh is not null && Volatile.Read(ref invalidationEpoch) == epoch && IsSameSessionVersion(currentSession))
            {
                sliceCache[fullKey] = fresh;
            }

            return fresh;
        }

        return await inFlight.ExecuteAsync(
            fullKey,
            sharedToken => ExecuteCoalescedAsync(fullKey, currentSession, epoch, canCache, factory, sharedToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> ExecuteCoalescedAsync<T>(
        string fullKey,
        SessionSnapshot expectedSession,
        long expectedEpoch,
        bool canCache,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken sharedToken)
    {
        var value = await factory(sharedToken).ConfigureAwait(false);
        if (canCache
            && value is not null
            && Volatile.Read(ref invalidationEpoch) == expectedEpoch
            && IsSameSessionVersion(expectedSession))
        {
            sliceCache[fullKey] = value;
        }

        return value;
    }

    private SessionSnapshot RequireOpenSession()
    {
        var current = session.Snapshot;
        if (current.State != SessionConnectionState.ModelOpen)
        {
            throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS model is open for inspection.");
        }

        return current;
    }

    private void OnSessionStateInvalidated(SessionInvalidationReason reason, SessionSnapshot snapshot)
    {
        Interlocked.Increment(ref invalidationEpoch);
        sliceCache.Clear();
        inFlight.Clear();
    }

    private bool IsSameSessionVersion(SessionSnapshot expected)
    {
        var current = session.Snapshot;
        return current.State == SessionConnectionState.ModelOpen
            && current.Ownership == expected.Ownership
            && string.Equals(current.ModelInstanceId, expected.ModelInstanceId, StringComparison.Ordinal)
            && string.Equals(current.ModelRevision, expected.ModelRevision, StringComparison.Ordinal)
            && string.Equals(current.ModelPath, expected.ModelPath, StringComparison.Ordinal);
    }

    private static string BuildCacheKey(SessionSnapshot snapshot, long epoch, string sliceKey) =>
        $"{snapshot.ModelInstanceId}\n{snapshot.ModelRevision}\n{snapshot.ModelPath}\n{epoch}\n{sliceKey}";
}
