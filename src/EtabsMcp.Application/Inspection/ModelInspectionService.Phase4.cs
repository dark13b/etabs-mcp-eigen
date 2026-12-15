using EtabsMcp.Application.Gateway;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Pagination;

namespace EtabsMcp.Application.Inspection;

public sealed partial class ModelInspectionService
{
    public async Task<PageResult<MaterialInspectionInfo>> GetMaterialsDetailedPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var page = await GetMaterialsPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        var items = new List<MaterialInspectionInfo>(page.Items.Count);
        IReadOnlyDictionary<string, MaterialEngineeringProperties>? batchProps = null;
        if (stiffnessGateway is not null && page.Items.Count > 0)
        {
            try
            {
                batchProps = await stiffnessGateway.ReadMaterialEngineeringPropertiesBatchAsync(
                    page.Items.Select(m => m.Name).ToArray(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcpException)
            {
                batchProps = null;
            }
        }

        foreach (var mat in page.Items)
        {
            if (stiffnessGateway is null)
            {
                items.Add(new MaterialInspectionInfo(mat.Name, mat.Type, mat.Subtype));
                continue;
            }

            if (batchProps is not null && batchProps.TryGetValue(mat.Name, out var props))
            {
                items.Add(new MaterialInspectionInfo(
                    mat.Name,
                    string.IsNullOrWhiteSpace(props.MaterialType) ? mat.Type : props.MaterialType,
                    props.Subtype,
                    ElasticModulus: props.ElasticModulus,
                    PoissonRatio: props.PoissonRatio,
                    ThermalCoeff: props.ThermalCoeff,
                    UnitWeight: props.UnitWeight,
                    MassDensity: props.MassDensity,
                    Fc: props.ConcreteFc,
                    IsLightweight: props.IsLightweight,
                    FcsFactor: props.FcsFactor,
                    Fy: props.SteelFy ?? props.RebarFy,
                    Fu: props.SteelFu ?? props.RebarFu,
                    EFy: props.SteelEFy ?? props.RebarEFy,
                    EFu: props.SteelEFu ?? props.RebarEFu));
                continue;
            }

            try
            {
                var fallbackProps = await stiffnessGateway.ReadMaterialEngineeringPropertiesAsync(mat.Name, cancellationToken).ConfigureAwait(false);
                items.Add(new MaterialInspectionInfo(
                    mat.Name,
                    string.IsNullOrWhiteSpace(fallbackProps.MaterialType) ? mat.Type : fallbackProps.MaterialType,
                    fallbackProps.Subtype,
                    ElasticModulus: fallbackProps.ElasticModulus,
                    PoissonRatio: fallbackProps.PoissonRatio,
                    ThermalCoeff: fallbackProps.ThermalCoeff,
                    UnitWeight: fallbackProps.UnitWeight,
                    MassDensity: fallbackProps.MassDensity,
                    Fc: fallbackProps.ConcreteFc,
                    IsLightweight: fallbackProps.IsLightweight,
                    FcsFactor: fallbackProps.FcsFactor,
                    Fy: fallbackProps.SteelFy ?? fallbackProps.RebarFy,
                    Fu: fallbackProps.SteelFu ?? fallbackProps.RebarFu,
                    EFy: fallbackProps.SteelEFy ?? fallbackProps.RebarEFy,
                    EFu: fallbackProps.SteelEFu ?? fallbackProps.RebarEFu));
            }
            catch (EtabsMcpException ex)
            {
                items.Add(new MaterialInspectionInfo(
                    mat.Name,
                    mat.Type,
                    mat.Subtype,
                    DetailedInspectionWarning: $"Detailed material inspection unavailable ({ex.Code}); returned basic metadata."));
            }
        }

        return new PageResult<MaterialInspectionInfo>(items, page.NextCursor, page.Total);
    }

    public async Task<PageResult<AreaSectionInspectionInfo>> GetSlabSectionsDetailedPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        string? fallbackWarning = null;
        if (foundationGateway is not null)
        {
            try
            {
                var details = await GetOrReadSliceAsync(
                    "slab_sections_detailed",
                    foundationGateway.ReadSlabSectionDetailsAsync,
                    refresh,
                    cancellationToken).ConfigureAwait(false);
                var mapped = details.Select(d => new AreaSectionInspectionInfo(
                    d.Name,
                    d.AreaSectionKind.ToString(),
                    Material: d.MaterialName,
                    Thickness: d.Thickness,
                    ShellType: d.ShellType,
                    SlabOrWallType: d.SlabType,
                    Modifiers: d.StiffnessModifiers)).ToArray();
                return PageByName(mapped, item => item.Name, cursor, limit, namePattern);
            }
            catch (EtabsMcpException ex)
            {
                fallbackWarning = $"Detailed slab section inspection unavailable ({ex.Code}); returned basic metadata.";
            }
        }

        var basic = await GetSlabSectionsPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        return new PageResult<AreaSectionInspectionInfo>(
            basic.Items.Select(x => new AreaSectionInspectionInfo(x.Name, x.Type, x.Subtype, DetailedInspectionWarning: fallbackWarning)).ToArray(),
            basic.NextCursor,
            basic.Total);
    }

    public async Task<PageResult<AreaSectionInspectionInfo>> GetWallSectionsDetailedPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        string? fallbackWarning = null;
        if (foundationGateway is not null)
        {
            try
            {
                var details = await GetOrReadSliceAsync(
                    "wall_sections_detailed",
                    foundationGateway.ReadWallSectionDetailsAsync,
                    refresh,
                    cancellationToken).ConfigureAwait(false);
                var mapped = details.Select(d => new AreaSectionInspectionInfo(
                    d.Name,
                    d.AreaSectionKind.ToString(),
                    Material: d.MaterialName,
                    Thickness: d.Thickness,
                    ShellType: d.ShellType,
                    SlabOrWallType: d.WallType,
                    Modifiers: d.StiffnessModifiers)).ToArray();
                return PageByName(mapped, item => item.Name, cursor, limit, namePattern);
            }
            catch (EtabsMcpException ex)
            {
                fallbackWarning = $"Detailed wall section inspection unavailable ({ex.Code}); returned basic metadata.";
            }
        }

        var basic = await GetWallSectionsPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        return new PageResult<AreaSectionInspectionInfo>(
            basic.Items.Select(x => new AreaSectionInspectionInfo(x.Name, x.Type, x.Subtype, DetailedInspectionWarning: fallbackWarning)).ToArray(),
            basic.NextCursor,
            basic.Total);
    }

    public async Task<PageResult<LoadCaseInspectionInfo>> GetLoadCasesDetailedPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var basic = await GetLoadCasesPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        var items = new List<LoadCaseInspectionInfo>(basic.Items.Count);
        IReadOnlyDictionary<string, LoadCaseDetails>? batchDetails = null;
        if (loadingAnalysisGateway is not null && basic.Items.Count > 0)
        {
            try
            {
                batchDetails = await loadingAnalysisGateway.ReadLoadCaseDetailsBatchAsync(
                    basic.Items.Select(lc => lc.Name).ToArray(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcpException)
            {
                batchDetails = null;
            }
        }

        foreach (var lc in basic.Items)
        {
            if (loadingAnalysisGateway is null)
            {
                items.Add(new LoadCaseInspectionInfo(lc.Name, lc.Type, lc.Subtype));
                continue;
            }

            if (batchDetails is not null && batchDetails.TryGetValue(lc.Name, out var details))
            {
                items.Add(new LoadCaseInspectionInfo(
                    lc.Name,
                    string.IsNullOrWhiteSpace(details.CaseType) ? lc.Type : details.CaseType,
                    details.SubType,
                    DesignType: details.DesignType,
                    Loads: details.StaticLinear?.Loads,
                    MaxModes: details.ModalEigen?.MaxModes ?? details.ModalRitz?.MaxModes,
                    MinModes: details.ModalEigen?.MinModes ?? details.ModalRitz?.MinModes,
                    RsSettings: details.ResponseSpectrum));
                continue;
            }

            try
            {
                var fallbackDetails = await loadingAnalysisGateway.ReadLoadCaseDetailsAsync(lc.Name, cancellationToken).ConfigureAwait(false);
                items.Add(new LoadCaseInspectionInfo(
                    lc.Name,
                    string.IsNullOrWhiteSpace(fallbackDetails.CaseType) ? lc.Type : fallbackDetails.CaseType,
                    fallbackDetails.SubType,
                    DesignType: fallbackDetails.DesignType,
                    Loads: fallbackDetails.StaticLinear?.Loads,
                    MaxModes: fallbackDetails.ModalEigen?.MaxModes ?? fallbackDetails.ModalRitz?.MaxModes,
                    MinModes: fallbackDetails.ModalEigen?.MinModes ?? fallbackDetails.ModalRitz?.MinModes,
                    RsSettings: fallbackDetails.ResponseSpectrum));
            }
            catch (EtabsMcpException ex)
            {
                items.Add(new LoadCaseInspectionInfo(
                    lc.Name,
                    lc.Type,
                    lc.Subtype,
                    DetailedInspectionWarning: $"Detailed load case inspection unavailable ({ex.Code}); returned basic metadata."));
            }
        }

        return new PageResult<LoadCaseInspectionInfo>(items, basic.NextCursor, basic.Total);
    }

    public async Task<PageResult<LoadCombinationInspectionInfo>> GetLoadCombinationsDetailedPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        string? fallbackWarning = null;
        if (loadingAnalysisGateway is not null)
        {
            try
            {
                var all = await GetOrReadSliceAsync(
                    "load_combos_detailed",
                    loadingAnalysisGateway.ReadAllLoadCombinationDetailsAsync,
                    refresh,
                    cancellationToken).ConfigureAwait(false);
                var mapped = all.Select(c => new LoadCombinationInspectionInfo(
                    c.Name,
                    c.CombinationType,
                    c.CombinationTypeCode,
                    ComboType: c.CombinationType,
                    Terms: c.Terms)).ToArray();
                return PageByName(mapped, item => item.Name, cursor, limit, namePattern);
            }
            catch (EtabsMcpException ex)
            {
                fallbackWarning = $"Detailed load combination inspection unavailable ({ex.Code}); returned basic metadata.";
            }
        }

        var basic = await GetLoadCombinationsPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        return new PageResult<LoadCombinationInspectionInfo>(
            basic.Items.Select(x => new LoadCombinationInspectionInfo(x.Name, x.Type, x.Subtype, DetailedInspectionWarning: fallbackWarning)).ToArray(),
            basic.NextCursor,
            basic.Total);
    }

    public async Task<PageResult<AreaSpringPropertyInfo>> GetAreaSpringsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = foundationGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Area springs inspection requires IEtabsFoundationGateway.");
        var items = await GetOrReadSliceAsync("area_springs", gw.ReadAreaSpringPropertiesAsync, refresh, cancellationToken).ConfigureAwait(false);
        return PageByName(items, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<PageResult<PointSpringPropertyInfo>> GetPointSpringsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = foundationGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Point springs inspection requires IEtabsFoundationGateway.");
        var items = await GetOrReadSliceAsync("point_springs", gw.ReadPointSpringPropertiesAsync, refresh, cancellationToken).ConfigureAwait(false);
        return PageByName(items, item => item.Name, cursor, limit, namePattern);
    }

    public async Task<AreaAutoMeshInspectionSummary> GetAreaAutoMeshAsync(
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = foundationGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Area auto-mesh inspection requires IEtabsFoundationGateway.");
        var global = await GetOrReadSliceAsync("global_floor_auto_mesh", gw.ReadGlobalFloorAutoMeshSettingsAsync, refresh, cancellationToken).ConfigureAwait(false);
        var floors = await GetOrReadSliceAsync("floor_auto_mesh", gw.ReadFloorAutoMeshOptionsAsync, refresh, cancellationToken).ConfigureAwait(false);
        var walls = await GetOrReadSliceAsync("wall_auto_mesh", gw.ReadWallAutoMeshOptionsAsync, refresh, cancellationToken).ConfigureAwait(false);
        return new AreaAutoMeshInspectionSummary(global, floors, walls);
    }

    public async Task<PageResult<AreaOpeningInfo>> GetOpeningsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = foundationGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Openings inspection requires IEtabsFoundationGateway.");
        var items = await GetOrReadSliceAsync("area_openings", gw.ReadAreaOpeningsAsync, refresh, cancellationToken).ConfigureAwait(false);
        return PageByName(items, item => item.AreaName, cursor, limit, namePattern);
    }

    public async Task<GlobalPDeltaOptions> GetPDeltaOptionsAsync(
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = loadingAnalysisGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "P-Delta options inspection requires IEtabsLoadingAnalysisGateway.");
        return await GetOrReadSliceAsync("pdelta_options", gw.ReadGlobalPDeltaOptionsAsync, refresh, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<ResponseSpectrumFunctionSummary>> GetResponseSpectrumFunctionsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = loadingAnalysisGateway ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Response spectrum functions inspection requires IEtabsLoadingAnalysisGateway.");
        var names = await GetOrReadSliceAsync("rs_function_names", gw.ListResponseSpectrumFunctionsAsync, refresh, cancellationToken).ConfigureAwait(false);
        var page = PageByName(names, n => n, cursor, limit, namePattern);
        var summaries = new List<ResponseSpectrumFunctionSummary>(page.Items.Count);
        foreach (var fnName in page.Items)
        {
            ResponseSpectrumFunctionCurve? curve = null;
            try
            {
                curve = await gw.ReadResponseSpectrumFunctionCurveAsync(fnName, cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcpException)
            {
                // Keep function name even if curve evaluation is unavailable.
            }

            summaries.Add(new ResponseSpectrumFunctionSummary(fnName, curve));
        }

        return new PageResult<ResponseSpectrumFunctionSummary>(summaries, page.NextCursor, page.Total);
    }

    private async Task<IReadOnlyList<FrameSectionInfo>> EnrichFrameSectionsAsync(
        IReadOnlyList<FrameSectionInfo> items,
        CancellationToken cancellationToken)
    {
        if (concreteDesignGateway is null || items.Count == 0)
        {
            return items;
        }

        Dictionary<string, DetailedFrameSectionInfo>? bulkByName = null;
        try
        {
            var allDetailed = await concreteDesignGateway.ReadDetailedFrameSectionsAsync(null, cancellationToken).ConfigureAwait(false);
            if (allDetailed is { Count: > 0 })
            {
                bulkByName = new Dictionary<string, DetailedFrameSectionInfo>(allDetailed.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var d in allDetailed)
                {
                    bulkByName.TryAdd(d.Name, d);
                }
            }
        }
        catch (EtabsMcpException)
        {
            bulkByName = null;
        }

        var enriched = new List<FrameSectionInfo>(items.Count);
        foreach (var item in items)
        {
            DetailedFrameSectionInfo? detail = null;
            if (bulkByName is not null)
            {
                bulkByName.TryGetValue(item.Name, out detail);
            }
            else
            {
                try
                {
                    detail = await concreteDesignGateway.ReadDetailedFrameSectionAsync(item.Name, cancellationToken).ConfigureAwait(false);
                }
                catch (EtabsMcpException)
                {
                }
            }

            if (detail is not null)
            {
                enriched.Add(item with
                {
                    Type = string.IsNullOrWhiteSpace(detail.SectionType) ? item.Type : detail.SectionType,
                    Material = detail.MaterialName,
                    DepthT3 = detail.DepthT3,
                    WidthT2 = detail.WidthT2,
                    Tf = detail.FlangeThicknessTf,
                    Tw = detail.WebThicknessTw,
                    Area = detail.Area,
                    I22 = detail.I22,
                    I33 = detail.I33,
                    TorsionJ = detail.TorsionJ,
                    ConcreteDesignType = detail.ConcreteDesignType,
                    RebarSummary = detail.RebarSummary,
                    Modifiers = detail.StiffnessModifiers
                });
            }
            else
            {
                enriched.Add(item);
            }
        }

        return enriched;
    }

    private async Task<IReadOnlyList<AreaInfo>> EnrichAreasAsync(
        IReadOnlyList<AreaInfo> items,
        CancellationToken cancellationToken)
    {
        if ((foundationGateway is null && stiffnessGateway is null) || items.Count == 0)
        {
            return items;
        }

        IReadOnlyDictionary<string, AreaBulkEnrichment>? bulk = null;
        if (foundationGateway is not null)
        {
            try
            {
                bulk = await foundationGateway.ReadAreaEnrichmentsBatchAsync(
                    items.Select(a => a.Name).ToArray(),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcpException)
            {
                bulk = null;
            }
        }

        var enriched = new List<AreaInfo>(items.Count);
        foreach (var area in items)
        {
            bool? isOpening = area.IsOpening;
            string? spring = area.SpringAssignment;
            AreaStiffnessModifiers? mods = area.Modifiers;

            if (bulk is not null && bulk.TryGetValue(area.Name, out var entry))
            {
                isOpening = entry.IsOpening ?? isOpening;
                spring = entry.SpringAssignment ?? spring;
                mods = entry.Modifiers ?? mods;
            }
            else if (foundationGateway is not null)
            {
                try { isOpening = (await foundationGateway.ReadAreaOpeningAsync(area.Name, cancellationToken).ConfigureAwait(false)).IsOpening; }
                catch (EtabsMcpException) { }
                try { spring = (await foundationGateway.ReadAreaSpringAssignmentAsync(area.Name, cancellationToken).ConfigureAwait(false)).SpringPropertyName; }
                catch (EtabsMcpException) { }
            }

            if (mods is null && stiffnessGateway is not null)
            {
                try { mods = await stiffnessGateway.ReadAreaObjectModifiersAsync(area.Name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }
            }

            enriched.Add(area with
            {
                IsOpening = isOpening,
                SpringAssignment = spring,
                Modifiers = mods
            });
        }

        return enriched;
    }

    private async Task<IReadOnlyList<AutoLateralDefinitionInfo>> EnrichAutoLateralDefinitionsAsync(
        IReadOnlyList<AutoLateralDefinitionInfo> items,
        CancellationToken cancellationToken)
    {
        if (loadingAnalysisGateway is null || items.Count == 0)
        {
            return items;
        }

        var enriched = new List<AutoLateralDefinitionInfo>(items.Count);
        foreach (var def in items)
        {
            if (!def.HasAutoLateral || !string.Equals(def.Kind, "Seismic", StringComparison.OrdinalIgnoreCase))
            {
                enriched.Add(def);
                continue;
            }

            AutoSeismicAsce716Definition? asce716 = null;
            AutoSeismicAsce722Definition? asce722 = null;
            var code = def.Code ?? string.Empty;
            if (code.Contains("7-22", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    asce722 = await loadingAnalysisGateway.ReadAutoSeismicAsce722Async(def.Name, cancellationToken).ConfigureAwait(false);
                }
                catch (EtabsMcpException)
                {
                }
            }
            else if (code.Contains("7-16", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    asce716 = await loadingAnalysisGateway.ReadAutoSeismicAsce716Async(def.Name, cancellationToken).ConfigureAwait(false);
                }
                catch (EtabsMcpException)
                {
                }
            }

            enriched.Add(def with { Asce716 = asce716, Asce722 = asce722 });
        }

        return enriched;
    }

    private async Task<ObjectDetailsInfo> EnrichObjectDetailsAsync(
        ObjectDetailsInfo detail,
        CancellationToken cancellationToken)
    {
        var type = detail.ObjectType;
        var name = detail.Name;

        if (string.Equals(type, "frame", StringComparison.OrdinalIgnoreCase))
        {
            EffectiveFrameStiffnessModifiers? effMods = null;
            FrameLocalAxesInfo? localAxes = null;
            FrameDesignClassificationInfo? designClass = null;
            IReadOnlyList<FrameDistributedLoadItem>? distLoads = null;

            if (stiffnessGateway is not null)
            {
                try { effMods = await stiffnessGateway.ReadEffectiveFrameModifiersAsync(name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }

                try { localAxes = await stiffnessGateway.ReadFrameLocalAxesAsync(name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }
            }

            if (concreteDesignGateway is not null)
            {
                try { designClass = await concreteDesignGateway.ReadFrameDesignClassificationAsync(name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }
            }

            if (loadingAnalysisGateway is not null)
            {
                try { distLoads = await loadingAnalysisGateway.ReadFrameDistributedLoadsAsync(name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }
            }

            return detail with
            {
                FrameEffectiveModifiers = effMods,
                FrameLocalAxes = localAxes,
                FrameDesignClassification = designClass,
                FrameDistributedLoads = distLoads
            };
        }

        if (string.Equals(type, "area", StringComparison.OrdinalIgnoreCase))
        {
            EffectiveAreaStiffnessModifiers? effMods = null;
            bool? isOpening = null;
            string? spring = null;
            FloorAutoMeshOption? floorMesh = null;
            WallAutoMeshOption? wallMesh = null;

            if (stiffnessGateway is not null)
            {
                try { effMods = await stiffnessGateway.ReadEffectiveAreaModifiersAsync(name, cancellationToken).ConfigureAwait(false); }
                catch (EtabsMcpException) { }
            }

            if (foundationGateway is not null)
            {
                try { isOpening = (await foundationGateway.ReadAreaOpeningAsync(name, cancellationToken).ConfigureAwait(false)).IsOpening; }
                catch (EtabsMcpException) { }

                try { spring = (await foundationGateway.ReadAreaSpringAssignmentAsync(name, cancellationToken).ConfigureAwait(false)).SpringPropertyName; }
                catch (EtabsMcpException) { }

                try
                {
                    var floors = await foundationGateway.ReadFloorAutoMeshOptionsAsync(cancellationToken).ConfigureAwait(false);
                    floorMesh = floors.FirstOrDefault(f => string.Equals(f.UniqueName, name, StringComparison.OrdinalIgnoreCase));
                }
                catch (EtabsMcpException) { }

                try
                {
                    var walls = await foundationGateway.ReadWallAutoMeshOptionsAsync(cancellationToken).ConfigureAwait(false);
                    wallMesh = walls.FirstOrDefault(w => string.Equals(w.UniqueName, name, StringComparison.OrdinalIgnoreCase));
                }
                catch (EtabsMcpException) { }
            }

            return detail with
            {
                AreaEffectiveModifiers = effMods,
                IsOpening = isOpening,
                AreaSpringAssignment = spring,
                FloorAutoMesh = floorMesh,
                WallAutoMesh = wallMesh
            };
        }

        if (string.Equals(type, "point", StringComparison.OrdinalIgnoreCase) && foundationGateway is not null)
        {
            PointSpringAssignmentInfo? ptSpring = null;
            try { ptSpring = await foundationGateway.ReadPointSpringAssignmentAsync(name, cancellationToken).ConfigureAwait(false); }
            catch (EtabsMcpException) { }

            return detail with { PointSpringAssignment = ptSpring };
        }

        return detail;
    }

    private async Task<IReadOnlyList<LoadAssignmentInfo>> MergeFrameDistributedLoadsAsync(
        IReadOnlyList<LoadAssignmentInfo> existing,
        string normalizedNamePattern,
        CancellationToken cancellationToken,
        bool refresh)
    {
        if (loadingAnalysisGateway is null)
        {
            return existing;
        }

        // If existing assignments already contain frame distributed loads, avoid duplicating them.
        var existingFrameKeys = new HashSet<string>(
            existing
                .Where(a => string.Equals(a.ObjectType, "frame", StringComparison.OrdinalIgnoreCase))
                .Select(a => $"{a.ObjectName}|{a.Pattern}|{a.Direction}|{a.RelativeStart}|{a.RelativeEnd}"),
            StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<FrameInfo> frames;
        try
        {
            frames = await GetFramesFilteredAsync(
                string.IsNullOrWhiteSpace(normalizedNamePattern) ? null : normalizedNamePattern,
                cancellationToken,
                refresh).ConfigureAwait(false);
        }
        catch (EtabsMcpException)
        {
            return existing;
        }

        if (frames.Count == 0)
        {
            return existing;
        }

        var merged = new List<LoadAssignmentInfo>(existing);
        foreach (var frame in frames)
        {
            IReadOnlyList<FrameDistributedLoadItem> items;
            try
            {
                items = await loadingAnalysisGateway.ReadFrameDistributedLoadsAsync(frame.Name, cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcpException)
            {
                continue;
            }

            foreach (var item in items)
            {
                var key = $"{item.FrameName}|{item.LoadPattern}|{item.Direction}|{item.RelativeStart}|{item.RelativeEnd}";
                if (!existingFrameKeys.Add(key))
                {
                    continue;
                }

                merged.Add(new LoadAssignmentInfo(
                    ObjectType: "frame",
                    ObjectName: item.FrameName,
                    Pattern: item.LoadPattern,
                    LoadType: item.LoadTypeName,
                    CoordinateSystem: item.CoordinateSystem,
                    Direction: item.Direction,
                    Components: new Dictionary<string, CanonicalValue>(StringComparer.Ordinal)
                    {
                        ["start_value"] = new CanonicalValue(item.StartValue, item.ValueUnit),
                        ["end_value"] = new CanonicalValue(item.EndValue, item.ValueUnit)
                    },
                    RelativeStart: item.RelativeStart,
                    RelativeEnd: item.RelativeEnd,
                    AbsoluteStart: new CanonicalValue(item.AbsoluteStartMeters, "m"),
                    AbsoluteEnd: new CanonicalValue(item.AbsoluteEndMeters, "m")));
            }
        }

        return merged;
    }

    // =========================================================================
    // Phase V: Concrete Design Preferences/Overwrites, Strength Combos, Groups
    // =========================================================================

    public async Task<ConcreteDesignPreferencesReport> GetConcreteDesignPreferencesReportAsync(
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = concreteDesignGateway
            ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Concrete design preferences inspection requires IEtabsConcreteDesignGateway.");
        return await GetOrReadSliceAsync(
            "concrete_design_preferences",
            gw.ReadAllConcreteDesignPreferencesAsync,
            refresh,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<ConcreteDesignFrameOverwritesReport>> GetConcreteDesignOverwritesPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = concreteDesignGateway
            ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Concrete design overwrites inspection requires IEtabsConcreteDesignGateway.");
        var framePage = await GetFramesPageAsync(cursor, limit, namePattern, cancellationToken, refresh).ConfigureAwait(false);
        var reports = framePage.Items.Count == 0
            ? []
            : await gw.ReadConcreteDesignFrameOverwritesBatchAsync(
                framePage.Items.Select(f => f.Name).ToArray(),
                items: null,
                cancellationToken).ConfigureAwait(false);

        return new PageResult<ConcreteDesignFrameOverwritesReport>(reports, framePage.NextCursor, framePage.Total);
    }

    public async Task<PageResult<ObjectDetailsInfo>> GetBulkObjectDetailsPageAsync(
        string objectType,
        string? cursor,
        int limit,
        string? namePattern = null,
        string? story = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var normalizedType = objectType.Trim().ToLowerInvariant();
        if (normalizedType is not ("point" or "frame" or "area" or "link"))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Object type must be point, frame, area, or link.");
        }

        IReadOnlyList<ObjectDetailsInfo> allDetails;
        if (geometryReader is not null)
        {
            if (string.IsNullOrWhiteSpace(story))
            {
                // Page object names first, then read ONLY the current page in ONE STA dispatch!
                IReadOnlyList<string> allNames = normalizedType switch
                {
                    "frame" => (await GetFramesFilteredAsync(namePattern, cancellationToken, refresh).ConfigureAwait(false)).Select(x => x.Name).ToArray(),
                    "area" => (await GetOrReadSliceAsync("areas", geometryReader.ReadAreasAsync, refresh, cancellationToken).ConfigureAwait(false))
                        .Where(a => ModelNameFilter.Apply([a], namePattern, x => x.Name).Count == 1)
                        .Select(x => x.Name).ToArray(),
                    "point" => (await GetPointsFilteredAsync(namePattern, cancellationToken, refresh).ConfigureAwait(false)).Select(x => x.Name).ToArray(),
                    "link" => (await GetOrReadSliceAsync("links", geometryReader.ReadLinksAsync, refresh, cancellationToken).ConfigureAwait(false))
                        .Where(l => ModelNameFilter.Apply([l], namePattern, x => x.Name).Count == 1)
                        .Select(x => x.Name).ToArray(),
                    _ => []
                };

                var namePage = PageByName(allNames, n => n, cursor, limit, pattern: null);
                if (namePage.Items.Count == 0)
                {
                    return new PageResult<ObjectDetailsInfo>([], namePage.NextCursor, namePage.Total);
                }

                var pageDetails = await geometryReader.ReadBulkObjectDetailsAsync(normalizedType, namePage.Items, cancellationToken).ConfigureAwait(false);
                return new PageResult<ObjectDetailsInfo>(pageDetails, namePage.NextCursor, namePage.Total);
            }

            allDetails = await geometryReader.ReadBulkObjectDetailsAsync(normalizedType, names: null, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var snapshot = await ReadFallbackSnapshotAsync(cancellationToken, refresh).ConfigureAwait(false);
            allDetails = (snapshot.ObjectDetails ?? [])
                .Where(d => string.Equals(d.ObjectType, normalizedType, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        var filtered = ModelNameFilter.Apply(allDetails, namePattern, d => d.Name);
        if (!string.IsNullOrWhiteSpace(story))
        {
            filtered = ModelNameFilter.Apply(filtered, story, d => d.Story ?? string.Empty);
        }

        return PageByName(filtered, d => d.Name, cursor, limit, pattern: null);
    }

    public async Task<IReadOnlyList<DesignStrengthComboSelection>> GetDesignStrengthCombosAsync(
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = concreteDesignGateway
            ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Design strength combination inspection requires IEtabsConcreteDesignGateway.");
        return await GetOrReadSliceAsync(
            "design_strength_combos",
            async token => (IReadOnlyList<DesignStrengthComboSelection>)
            [
                await gw.ReadDesignStrengthCombosAsync(ConcreteDesignDomain.Concrete, token).ConfigureAwait(false),
                await gw.ReadDesignStrengthCombosAsync(ConcreteDesignDomain.Steel, token).ConfigureAwait(false),
                await gw.ReadDesignStrengthCombosAsync(ConcreteDesignDomain.ShearWall, token).ConfigureAwait(false)
            ],
            refresh,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<GroupDetailsInfo>> GetGroupMembershipsPageAsync(
        string? cursor,
        int limit,
        string? namePattern = null,
        CancellationToken cancellationToken = default,
        bool refresh = false)
    {
        var gw = phase5ModelingGateway
            ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Group membership inspection requires IEtabsPhase5ModelingGateway.");
        var items = await GetOrReadSliceAsync(
            "group_memberships",
            gw.ReadGroupsWithMembersAsync,
            refresh,
            cancellationToken).ConfigureAwait(false);
        return PageByName(items, item => item.Name, cursor, limit, namePattern);
    }
}
