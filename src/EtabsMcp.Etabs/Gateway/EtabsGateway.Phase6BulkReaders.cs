using ETABSv1;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

/// <summary>
/// Phase VI single-STA-dispatch bulk native readers with strictly request-scoped
/// memoization (zero cross-call caching) and safe fallback.
/// </summary>
public sealed partial class EtabsGateway
{
    public Task<IReadOnlyList<ObjectDetailsInfo>> ReadBulkObjectDetailsAsync(
        string objectType,
        IReadOnlyList<string>? names = null,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<ObjectDetailsInfo>>(model =>
        {
            var normalizedType = objectType.Trim().ToLowerInvariant();
            return normalizedType switch
            {
                "frame" => ReadBulkFrameDetailsCore(model, names),
                "area" => ReadBulkAreaDetailsCore(model, names),
                "point" => ReadBulkPointDetailsCore(model, names),
                "link" => ReadBulkLinkDetailsCore(model, names),
                _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, "Object type must be point, frame, area, or link.")
            };
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<ConcreteDesignFrameOverwritesReport>> ReadConcreteDesignFrameOverwritesBatchAsync(
        IReadOnlyList<string> frameNames,
        IReadOnlyList<int>? items = null,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ConcreteDesignFrameOverwritesReport>>(() =>
        {
            if (frameNames is null || frameNames.Count == 0)
            {
                return [];
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);

            var targetItems = items is { Count: > 0 }
                ? items.Distinct().ToArray()
                : ConcreteDesignCodeSchema.GetOverwriteSpecs(normalizedKey).Select(s => s.Item).ToArray();

            if (targetItems.Length == 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidFilter,
                    $"No overwrite item indices were specified and no built-in schema exists for concrete code '{sanitizedCode}'.");
            }

            foreach (var item in targetItems)
            {
                if (item <= 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
                }
            }

            var reports = new List<ConcreteDesignFrameOverwritesReport>(frameNames.Count);
            foreach (var frameName in frameNames)
            {
                RequireNonEmptyParameter(frameName, nameof(frameNames));
                var results = new List<ConcreteDesignOverwriteItemInfo>(targetItems.Length);
                foreach (var item in targetItems)
                {
                    results.Add(ReadConcreteOverwriteItemCore(model, sanitizedCode, normalizedKey, frameName, item));
                }

                reports.Add(new ConcreteDesignFrameOverwritesReport(
                    ModelTextSanitizer.PreserveIdentifier(frameName),
                    sanitizedCode,
                    normalizedKey,
                    results));
            }

            return reports;
        }, FastCallTimeout, cancellationToken);

    public Task<IReadOnlyDictionary<string, AreaBulkEnrichment>> ReadAreaEnrichmentsBatchAsync(
        IReadOnlyList<string> areaNames,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyDictionary<string, AreaBulkEnrichment>>(model =>
        {
            var result = new Dictionary<string, AreaBulkEnrichment>(areaNames.Count, StringComparer.OrdinalIgnoreCase);
            if (areaNames.Count == 0)
            {
                return result;
            }

            ReadPresentUnits(model, out _, out var length);
            foreach (var areaName in areaNames)
            {
                bool? isOpening = null;
                string? spring = null;
                AreaStiffnessModifiers? mods = null;

                try
                {
                    isOpening = ReadAreaOpeningCore(model, areaName, length).IsOpening;
                }
                catch (EtabsMcpException)
                {
                }

                try
                {
                    spring = ReadAreaSpringAssignmentCore(model, areaName).SpringPropertyName;
                }
                catch (EtabsMcpException)
                {
                }

                try
                {
                    mods = ReadAreaObjectModifiersCore(model, areaName);
                }
                catch (EtabsMcpException)
                {
                }

                result[areaName] = new AreaBulkEnrichment(isOpening, spring, mods);
            }

            return result;
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyDictionary<string, MaterialEngineeringProperties>> ReadMaterialEngineeringPropertiesBatchAsync(
        IReadOnlyList<string> materialNames,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyDictionary<string, MaterialEngineeringProperties>>(model =>
        {
            var result = new Dictionary<string, MaterialEngineeringProperties>(materialNames.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var name in materialNames)
            {
                try
                {
                    result[name] = ReadMaterialEngineeringPropertiesCore(model, name);
                }
                catch (EtabsMcpException)
                {
                }
            }

            return result;
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyDictionary<string, LoadCaseDetails>> ReadLoadCaseDetailsBatchAsync(
        IReadOnlyList<string> caseNames,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyDictionary<string, LoadCaseDetails>>(model =>
        {
            var result = new Dictionary<string, LoadCaseDetails>(caseNames.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var rawName in caseNames)
            {
                try
                {
                    var validatedName = RequireLoadingIdentifier(rawName, nameof(caseNames));
                    result[rawName] = ReadLoadCaseDetailsCore(model, validatedName);
                }
                catch (EtabsMcpException)
                {
                }
            }

            return result;
        }, isFullSnapshot: false, cancellationToken);

    private static LoadCaseDetails ReadLoadCaseDetailsCore(cSapModel model, string validatedName)
    {
        eLoadCaseType caseType = default;
        var subType = 0;
        eLoadPatternType designType = default;
        var designTypeOption = 0;
        var autoCreated = 0;
        RequireSuccess(
            "LoadCases.GetTypeOAPI_1",
            model.LoadCases.GetTypeOAPI_1(
                validatedName,
                ref caseType,
                ref subType,
                ref designType,
                ref designTypeOption,
                ref autoCreated));

        StaticLinearLoadCaseDefinition? staticLinear = null;
        ModalEigenCaseDefinition? modalEigen = null;
        ModalRitzCaseDefinition? modalRitz = null;
        ResponseSpectrumLoadCaseDefinition? responseSpectrum = null;
        StaticNonlinearGeometricNonlinearity? staticNonlinear = null;

        switch (caseType)
        {
            case eLoadCaseType.LinearStatic:
                staticLinear = ReadStaticLinearLoadCaseCore(model, validatedName);
                break;
            case eLoadCaseType.Modal:
                if (subType == 2)
                {
                    modalRitz = ReadModalRitzCaseCore(model, validatedName);
                }
                else
                {
                    modalEigen = ReadModalEigenCaseCore(model, validatedName);
                }
                break;
            case eLoadCaseType.ResponseSpectrum:
                responseSpectrum = ReadResponseSpectrumLoadCaseCore(model, validatedName);
                break;
            case eLoadCaseType.NonlinearStatic:
                staticNonlinear = ReadStaticNonlinearGeometricNonlinearityCore(model, validatedName);
                break;
        }

        return new LoadCaseDetails(
            ModelTextSanitizer.PreserveIdentifier(validatedName),
            caseType.ToString(),
            subType,
            designType.ToString(),
            designTypeOption,
            autoCreated,
            staticLinear,
            modalEigen,
            modalRitz,
            responseSpectrum,
            staticNonlinear);
    }

    private static List<ObjectDetailsInfo> ReadBulkFrameDetailsCore(cSapModel model, IReadOnlyList<string>? requestedNames)
    {
        var targetNames = ResolveTargetNames(ReadNames(model.FrameObj.GetNameList, "FrameObj.GetNameList"), requestedNames);
        if (targetNames.Length == 0)
        {
            return [];
        }

        ReadPresentUnitsAll(model, out var force, out var length, out _);
        var lengthUnit = MapLength(length);

        // Request-scoped memoization only (disposed on return): section modifiers read ONCE per unique section.
        var sectionModifiersMemo = new Dictionary<string, FrameStiffnessModifiers?>(StringComparer.OrdinalIgnoreCase);

        // Request-scoped bulk distributed loads map via Group("All") — 1 OAPI call instead of N.
        var distLoadsByFrame = TryReadAllFrameDistributedLoadsByGroupAll(model, force, length);

        var results = new List<ObjectDetailsInfo>(targetNames.Length);
        foreach (var frameName in targetNames)
        {
            var baseDetail = ReadFrameDetailsCore(model, frameName, lengthUnit);

            EffectiveFrameStiffnessModifiers? effMods = null;
            try
            {
                var sectionName = string.Empty;
                var sAuto = string.Empty;
                RequireSuccess("FrameObj.GetSection", model.FrameObj.GetSection(frameName, ref sectionName, ref sAuto));
                var safeSection = ModelTextSanitizer.PreserveIdentifier(sectionName);
                FrameStiffnessModifiers? secMods = null;
                if (!string.IsNullOrWhiteSpace(sectionName))
                {
                    if (!sectionModifiersMemo.TryGetValue(sectionName, out secMods))
                    {
                        try { secMods = ReadFrameSectionModifiersCore(model, sectionName); }
                        catch (EtabsMcpException) { secMods = null; }
                        sectionModifiersMemo[sectionName] = secMods;
                    }
                }

                var objMods = baseDetail.Modifiers is { Count: >= 8 }
                    ? FrameStiffnessModifiers.FromOapiArray([.. baseDetail.Modifiers])
                    : ReadFrameObjectModifiersCore(model, frameName);
                var resolvedSecMods = secMods ?? FrameStiffnessModifiers.FromOapiArray([1, 1, 1, 1, 1, 1, 1, 1]);
                effMods = ComputeEffectiveFrameModifiers(
                    baseDetail.Name,
                    safeSection,
                    resolvedSecMods,
                    objMods);
            }
            catch (EtabsMcpException)
            {
            }

            FrameLocalAxesInfo? localAxes = null;
            try
            {
                localAxes = ReadFrameLocalAxesCore(model, frameName);
            }
            catch (EtabsMcpException)
            {
            }

            FrameDesignClassificationInfo? designClass = null;
            try
            {
                designClass = ReadFrameDesignClassificationCore(model, frameName);
            }
            catch (EtabsMcpException)
            {
            }

            IReadOnlyList<FrameDistributedLoadItem>? distLoads = null;
            if (distLoadsByFrame is not null)
            {
                distLoads = distLoadsByFrame.TryGetValue(frameName, out var foundLoads) ? foundLoads : [];
            }
            else
            {
                try { distLoads = ReadFrameDistributedLoadsCore(model, frameName); }
                catch (EtabsMcpException) { }
            }

            results.Add(baseDetail with
            {
                FrameEffectiveModifiers = effMods,
                FrameLocalAxes = localAxes,
                FrameDesignClassification = designClass,
                FrameDistributedLoads = distLoads
            });
        }

        return results;
    }

    private static List<ObjectDetailsInfo> ReadBulkAreaDetailsCore(cSapModel model, IReadOnlyList<string>? requestedNames)
    {
        var targetNames = ResolveTargetNames(ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList"), requestedNames);
        if (targetNames.Length == 0)
        {
            return [];
        }

        ReadPresentUnits(model, out _, out var length);

        // Request-scoped memoization only: read section modifiers once per unique section,
        // and read floor/wall auto-mesh DatabaseTables ONCE for the entire batch instead of N times.
        var sectionModifiersMemo = new Dictionary<string, AreaStiffnessModifiers?>(StringComparer.OrdinalIgnoreCase);
        var floorMeshByArea = new Dictionary<string, FloorAutoMeshOption>(StringComparer.OrdinalIgnoreCase);
        var wallMeshByArea = new Dictionary<string, WallAutoMeshOption>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var (fields, numRecords, data) = ReadDatabaseTableForDisplay(model, FloorAutoMeshTableKey);
            foreach (var opt in ParseFloorAutoMeshTable(fields, numRecords, data, length))
            {
                floorMeshByArea[opt.UniqueName] = opt;
            }
        }
        catch (EtabsMcpException)
        {
        }

        try
        {
            var (fields, numRecords, data) = ReadDatabaseTableForDisplay(model, WallAutoMeshTableKey);
            foreach (var opt in ParseWallAutoMeshTable(fields, numRecords, data))
            {
                wallMeshByArea[opt.UniqueName] = opt;
            }
        }
        catch (EtabsMcpException)
        {
        }

        var results = new List<ObjectDetailsInfo>(targetNames.Length);
        foreach (var areaName in targetNames)
        {
            var baseDetail = ReadAreaDetailsCore(model, areaName);

            EffectiveAreaStiffnessModifiers? effMods = null;
            try
            {
                var propName = string.Empty;
                RequireSuccess("AreaObj.GetProperty", model.AreaObj.GetProperty(areaName, ref propName));
                var safeProp = ModelTextSanitizer.PreserveIdentifier(propName);
                AreaStiffnessModifiers? secMods = null;
                if (!string.IsNullOrWhiteSpace(propName))
                {
                    if (!sectionModifiersMemo.TryGetValue(propName, out secMods))
                    {
                        try { secMods = ReadAreaSectionModifiersCore(model, propName); }
                        catch (EtabsMcpException) { secMods = null; }
                        sectionModifiersMemo[propName] = secMods;
                    }
                }

                var objMods = baseDetail.Modifiers is { Count: >= 10 }
                    ? AreaStiffnessModifiers.FromOapiArray([.. baseDetail.Modifiers])
                    : ReadAreaObjectModifiersCore(model, areaName);
                var resolvedSecMods = secMods ?? AreaStiffnessModifiers.FromOapiArray([1, 1, 1, 1, 1, 1, 1, 1, 1, 1]);
                effMods = ComputeEffectiveAreaModifiers(
                    baseDetail.Name,
                    safeProp,
                    resolvedSecMods,
                    objMods);
            }
            catch (EtabsMcpException)
            {
            }

            bool? isOpening = null;
            try { isOpening = ReadAreaOpeningCore(model, areaName, length).IsOpening; }
            catch (EtabsMcpException) { }

            string? spring = null;
            try { spring = ReadAreaSpringAssignmentCore(model, areaName).SpringPropertyName; }
            catch (EtabsMcpException) { }

            floorMeshByArea.TryGetValue(areaName, out var floorMesh);
            wallMeshByArea.TryGetValue(areaName, out var wallMesh);

            results.Add(baseDetail with
            {
                AreaEffectiveModifiers = effMods,
                IsOpening = isOpening,
                AreaSpringAssignment = spring,
                FloorAutoMesh = floorMesh,
                WallAutoMesh = wallMesh
            });
        }

        return results;
    }

    private static List<ObjectDetailsInfo> ReadBulkPointDetailsCore(cSapModel model, IReadOnlyList<string>? requestedNames)
    {
        var targetNames = ResolveTargetNames(ReadNames(model.PointObj.GetNameList, "PointObj.GetNameList"), requestedNames);
        if (targetNames.Length == 0)
        {
            return [];
        }

        ReadPresentUnits(model, out var force, out var length);
        var results = new List<ObjectDetailsInfo>(targetNames.Length);
        foreach (var pointName in targetNames)
        {
            var baseDetail = ReadPointDetailsCore(model, pointName);
            PointSpringAssignmentInfo? spring = null;
            try { spring = ReadPointSpringAssignmentCore(model, pointName, force, length); }
            catch (EtabsMcpException) { }

            results.Add(baseDetail with { PointSpringAssignment = spring });
        }

        return results;
    }

    private static List<ObjectDetailsInfo> ReadBulkLinkDetailsCore(cSapModel model, IReadOnlyList<string>? requestedNames)
    {
        var targetNames = ResolveTargetNames(ReadNames(model.LinkObj.GetNameList, "LinkObj.GetNameList"), requestedNames);
        var results = new List<ObjectDetailsInfo>(targetNames.Length);
        foreach (var linkName in targetNames)
        {
            results.Add(ReadLinkDetailsCore(model, linkName));
        }

        return results;
    }

    private static string[] ResolveTargetNames(string[] allNames, IReadOnlyList<string>? requestedNames)
    {
        if (requestedNames is null || requestedNames.Count == 0)
        {
            return allNames;
        }

        var byName = new Dictionary<string, string>(allNames.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var n in allNames)
        {
            byName.TryAdd(n, n);
        }

        var matched = new List<string>(requestedNames.Count);
        foreach (var req in requestedNames)
        {
            if (!string.IsNullOrWhiteSpace(req) && byName.TryGetValue(req.Trim(), out var actual))
            {
                matched.Add(actual);
            }
        }

        return matched.ToArray();
    }

    private static Dictionary<string, List<FrameDistributedLoadItem>>? TryReadAllFrameDistributedLoadsByGroupAll(
        cSapModel model,
        eForce force,
        eLength length)
    {
        var itemCount = 0;
        string[] objectNames = [], patterns = [], coordinateSystems = [];
        int[] loadTypes = [], directions = [];
        double[] relativeStart = [], relativeEnd = [], absoluteStart = [], absoluteEnd = [], valueStart = [], valueEnd = [];
        TelemetryContext.Current?.RecordNativeOapiCall();
        var ret = model.FrameObj.GetLoadDistributed(
            "All",
            ref itemCount,
            ref objectNames,
            ref patterns,
            ref loadTypes,
            ref coordinateSystems,
            ref directions,
            ref relativeStart,
            ref relativeEnd,
            ref absoluteStart,
            ref absoluteEnd,
            ref valueStart,
            ref valueEnd,
            eItemType.Group);
        if (ret != 0)
        {
            return null;
        }

        var mapped = MapFrameDistributedLoads(
            itemCount, force, length, objectNames, patterns, loadTypes, coordinateSystems, directions,
            relativeStart, relativeEnd, absoluteStart, absoluteEnd, valueStart, valueEnd);
        var map = new Dictionary<string, List<FrameDistributedLoadItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in mapped)
        {
            if (!map.TryGetValue(item.FrameName, out var list))
            {
                list = [];
                map[item.FrameName] = list;
            }

            list.Add(item);
        }

        return map;
    }
}
