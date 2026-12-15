using System.Text.Json;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Editing;

public sealed partial class ModelEditingService
{
    private static readonly HashSet<string> ValidSlabTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Slab", "Drop", "Ribbed", "Waffle", "Mat", "Footing"
    };

    private IEtabsPhase5ModelingGateway RequirePhase5ModelingGateway(string operation) =>
        phase5Modeling ?? throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Operation '{operation}' requires IEtabsPhase5ModelingGateway, which is not configured in this host.");

    public async Task AddSlabSectionAsync(
        string name,
        string material,
        double thicknessMeters,
        string shellType,
        string slabType,
        CancellationToken token = default)
    {
        DemandCreationModel();
        (name, material, shellType) = ValidateAreaSection(name, material, thicknessMeters, shellType);
        var validSlabType = ValidateSlabType(slabType);
        await editor.AddSlabSectionAsync(name, material, thicknessMeters, shellType, validSlabType, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownAreaSections.Add(name);
    }

    public async Task AddLoadPatternAsync(
        string name,
        string type,
        double selfWeightMultiplier,
        bool reuseOrUpdateExisting,
        bool addAnalysisCase,
        CancellationToken token = default)
    {
        DemandCreationModel();
        (name, type) = ValidateLoadPattern(name, type, selfWeightMultiplier);
        if (defaultLoadPatterns.TryGetValue(name, out var existing))
        {
            if (IsLoadPatternCompatible(existing, type, selfWeightMultiplier))
            {
                knownLoadPatterns.Add(name);
                return;
            }

            if (!reuseOrUpdateExisting)
            {
                throw new EtabsMcpException(
                    ErrorCode.NameConflict,
                    $"{ConflictingExistingDefinitionErrorCode}: Load pattern '{name}' already exists as a blank-model default with type='{existing.Type}', selfWeightMultiplier={existing.SelfWeightMultiplier}, conflicting with requested type='{type}', selfWeightMultiplier={selfWeightMultiplier}.");
            }

            await editor.UpdateLoadPatternAsync(name, type, selfWeightMultiplier, token).ConfigureAwait(false);
            session.MarkModelMutated();
            knownLoadPatterns.Add(name);
            defaultLoadPatterns[name] = new ExistingLoadPatternSymbol(name, type, selfWeightMultiplier);
            return;
        }

        await editor.AddLoadPatternAsync(name, type, selfWeightMultiplier, addAnalysisCase, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownLoadPatterns.Add(name);
        if (addAnalysisCase)
        {
            knownLoadCases.Add(name);
        }
    }

    private static string ValidateSlabType(string? slabType)
    {
        var raw = string.IsNullOrWhiteSpace(slabType) ? "Slab" : slabType.Trim();
        if (!ValidSlabTypes.Contains(raw))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Unsupported slabType '{slabType}'. Allowed values: Slab, Drop, Ribbed, Waffle, Mat, Footing.");
        }

        return raw;
    }

    private static string ResolveSlabTypeFromBatchItem(BatchModelOperation item)
    {
        var configured = TryGetString(item.Config, "slabType", "slab_type");
        return ValidateSlabType(configured);
    }

    private static bool ResolveAddAnalysisCaseFromBatchItem(BatchModelOperation item)
    {
        if (item.Flags is { Count: > 0 })
        {
            if (item.Flags.Count > 1)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_load_pattern accepts at most one optional flag ([addAnalysisCase]).");
            }

            return item.Flags[0];
        }

        return TryGetBool(item.Config, "addAnalysisCase", "add_analysis_case") ?? true;
    }

    private static (int Item, double Value) ParseConcretePreferenceBatchItem(BatchModelOperation item)
    {
        var rawItem = item.ComboType
            ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : (int?)null)
            ?? TryGetInt(item.Config, "item");
        var rawKey = item.Ref ?? item.Name ?? TryGetString(item.Config, "key", "preference");
        var resolvedItem = ConcreteDesignCodeSchema.ResolvePreferenceItem(rawKey, rawItem);

        var prefValue = (item.Values is { Count: >= 1 } ? item.Values[0] : (double?)null)
            ?? TryGetDouble(item.Config, "value");
        if (!prefValue.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_concrete_design_preference requires a finite numeric value (values[0] or config.value).");
        }

        Finite(prefValue.Value, "value");
        return (resolvedItem, prefValue.Value);
    }

    private static (int Item, double Value) ParseConcreteOverwritePhase5(BatchModelOperation item)
    {
        var rawItem = item.ComboType
            ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : (int?)null)
            ?? TryGetInt(item.Config, "item");
        var rawKey = item.Ref ?? TryGetString(item.Config, "key", "overwrite");
        var resolvedItem = ConcreteDesignCodeSchema.ResolveOverwriteItem(rawKey, rawItem);

        var overwriteValue = (item.Values is { Count: >= 1 } ? item.Values[0] : (double?)null)
            ?? TryGetDouble(item.Config, "value");
        if (!overwriteValue.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_concrete_design_overwrite requires a finite numeric value (values[0] or config.value).");
        }

        Finite(overwriteValue.Value, "value");
        return (resolvedItem, overwriteValue.Value);
    }

    private static int ParseConcreteOverwriteItemOnly(BatchModelOperation item)
    {
        var rawItem = item.ComboType
            ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : (int?)null)
            ?? TryGetInt(item.Config, "item");
        var rawKey = item.Ref ?? TryGetString(item.Config, "key", "overwrite");
        return ConcreteDesignCodeSchema.ResolveOverwriteItem(rawKey, rawItem);
    }

    private static SetGridLinesRequest ParseSetGridLinesBatchItem(BatchModelOperation item)
    {
        var gridName = Name(item.Target ?? item.Name ?? string.Empty);
        if (!item.Config.HasValue || item.Config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_grid_lines requires a config object with lines=[...].");
        }

        var lines = DeserializeOptional<IReadOnlyList<GridLineAuthoringEntry>>(item.Config, "lines");
        if (lines is null || lines.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_grid_lines requires a non-empty config.lines array.");
        }

        var replace = TryGetBool(item.Config, "replaceExistingForSystem", "replace_existing_for_system", "replace") ?? true;
        return new SetGridLinesRequest(gridName, lines, replace);
    }

    private static GroupMembershipRequest ParseGroupMembershipBatchItem(BatchModelOperation item)
    {
        var groupName = Name(item.Ref ?? item.Name ?? string.Empty);
        var objType = item.Type?.Trim() ?? TryGetString(item.Config, "objectType", "object_type") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(objType))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_group requires type=objectType (Point, Frame, Area, Link).");
        }

        var names = item.Names is { Count: > 0 }
            ? item.Names.Select(Name).ToArray()
            : (!string.IsNullOrWhiteSpace(item.Target) ? [Name(item.Target)] : []);

        if (names.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_group requires target=objectName or non-empty names=[...].");
        }

        var remove = (item.Flags is { Count: > 0 } && item.Flags[0])
            || (TryGetBool(item.Config, "remove") ?? false);
        return new GroupMembershipRequest(groupName, objType, names, remove);
    }

    private static UnusedDefinitionCleanupRequest ParseCleanupUnusedDefinitionsBatchItem(BatchModelOperation item)
    {
        var cleanFrames = TryGetBool(item.Config, "cleanFrameSections", "clean_frame_sections") ?? true;
        var cleanAreas = TryGetBool(item.Config, "cleanAreaSections", "clean_area_sections") ?? true;
        var cleanMaterials = TryGetBool(item.Config, "cleanMaterials", "clean_materials") ?? true;
        var dryRun = (item.Flags is { Count: > 0 } && item.Flags[0])
            || (TryGetBool(item.Config, "dryRun", "dry_run") ?? false);
        var excludes = item.Names ?? DeserializeOptional<IReadOnlyList<string>>(item.Config, "excludeNames", "exclude_names");
        return new UnusedDefinitionCleanupRequest(cleanFrames, cleanAreas, cleanMaterials, excludes, dryRun);
    }

    private void ValidatePhase5BatchStepPass1(int i, string op, BatchModelOperation item, List<BatchValidationError> errors)
    {
        switch (op)
        {
            case "set_concrete_design_preference":
                _ = ParseConcretePreferenceBatchItem(item);
                break;
            case "reset_concrete_design_overwrite":
            {
                var isGroup = string.Equals(item.Type?.Trim(), "group", StringComparison.OrdinalIgnoreCase);
                if (isGroup)
                {
                    Name(item.Target ?? item.Name ?? string.Empty);
                }
                else if (item.Names is { Count: > 0 })
                {
                    foreach (var frame in item.Names) Name(frame);
                }
                else
                {
                    Name(item.Target ?? string.Empty);
                }

                _ = ParseConcreteOverwriteItemOnly(item);
                break;
            }
            case "delete_load_case":
            {
                var caseName = Name(item.Target ?? item.Name ?? string.Empty);
                if (caseName.StartsWith('~'))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidIdentifier, $"Cannot delete ETABS system auto-generated load case '{caseName}'.");
                }

                break;
            }
            case "set_grid_lines":
            {
                var req = ParseSetGridLinesBatchItem(item);
                foreach (var line in req.Lines)
                {
                    Name(line.Id);
                    if (line.OrdinateMeters.HasValue) Finite(line.OrdinateMeters.Value, "ordinateMeters");
                    if (line.X1Meters.HasValue) Finite(line.X1Meters.Value, "x1Meters");
                    if (line.Y1Meters.HasValue) Finite(line.Y1Meters.Value, "y1Meters");
                    if (line.X2Meters.HasValue) Finite(line.X2Meters.Value, "x2Meters");
                    if (line.Y2Meters.HasValue) Finite(line.Y2Meters.Value, "y2Meters");
                }

                break;
            }
            case "add_group":
                Name(item.Name ?? string.Empty);
                break;
            case "delete_group":
            {
                var grp = Name(item.Target ?? item.Name ?? string.Empty);
                if (string.Equals(grp, "All", StringComparison.OrdinalIgnoreCase))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidIdentifier, "Cannot delete ETABS built-in group 'All'.");
                }

                break;
            }
            case "assign_group":
                _ = ParseGroupMembershipBatchItem(item);
                break;
            case "cleanup_unused_definitions":
                _ = ParseCleanupUnusedDefinitionsBatchItem(item);
                break;
        }
    }

    private static void ValidatePhase5BatchStepPass2(
        int i,
        string op,
        BatchModelOperation item,
        List<BatchValidationError> errors,
        HashSet<string> allPoints,
        HashSet<string> allFrames,
        HashSet<string> allAreas)
    {
        switch (op)
        {
            case "reset_concrete_design_overwrite":
            {
                var isGroup = string.Equals(item.Type?.Trim(), "group", StringComparison.OrdinalIgnoreCase);
                if (!isGroup)
                {
                    if (item.Names is { Count: > 0 })
                    {
                        foreach (var frame in item.Names)
                        {
                            if (!string.IsNullOrWhiteSpace(frame) && !allFrames.Contains(frame.Trim()))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Referenced frame '{frame.Trim()}' is not defined in this session or batch."));
                            }
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(item.Target) && !allFrames.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced frame '{item.Target.Trim()}' is not defined in this session or batch."));
                    }
                }

                break;
            }
            case "assign_group":
            {
                var req = ParseGroupMembershipBatchItem(item);
                var kind = req.ObjectType.Trim().ToLowerInvariant();
                var lookup = kind switch
                {
                    "point" or "joint" => allPoints,
                    "frame" => allFrames,
                    "area" or "shell" => allAreas,
                    _ => null
                };
                if (lookup is not null)
                {
                    foreach (var obj in req.ObjectNames)
                    {
                        if (!lookup.Contains(obj))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced {kind} '{obj}' is not defined in this session or batch."));
                        }
                    }
                }

                break;
            }
        }
    }

    private async Task<(string? CreatedName, bool ReusedExistingDefault, bool UpdatedExistingDefault)> ExecutePhase5BatchStepAsync(
        string op,
        BatchModelOperation item,
        Dictionary<string, string> pointNameMap,
        Dictionary<string, string> frameNameMap,
        Dictionary<string, string> areaNameMap,
        CancellationToken token)
    {
        switch (op)
        {
            case "set_concrete_design_preference":
            {
                var (prefItem, prefValue) = ParseConcretePreferenceBatchItem(item);
                var res = await RequireConcreteDesignGateway(op)
                    .SetConcreteDesignPreferenceAsync(prefItem, prefValue, token)
                    .ConfigureAwait(false);
                return ($"{res.CodeName}:item{res.Item}={res.Value}", false, false);
            }
            case "reset_concrete_design_overwrite":
            {
                var overwriteItem = ParseConcreteOverwriteItemOnly(item);
                var gw = RequireConcreteDesignGateway(op);
                var isGroup = string.Equals(item.Type?.Trim(), "group", StringComparison.OrdinalIgnoreCase);
                if (isGroup)
                {
                    var groupName = Name(item.Target ?? item.Name!);
                    await gw.ResetConcreteDesignOverwriteByGroupAsync(groupName, overwriteItem, token).ConfigureAwait(false);
                    return ($"group:{groupName}", false, false);
                }

                if (item.Names is { Count: > 0 })
                {
                    foreach (var rawFrame in item.Names)
                    {
                        var frame = ResolveMapped(frameNameMap, rawFrame);
                        await gw.ResetConcreteDesignOverwriteAsync(frame, overwriteItem, token).ConfigureAwait(false);
                    }

                    return ($"frames:{item.Names.Count}", false, false);
                }

                var singleFrame = ResolveMapped(frameNameMap, item.Target!);
                await gw.ResetConcreteDesignOverwriteAsync(singleFrame, overwriteItem, token).ConfigureAwait(false);
                return (singleFrame, false, false);
            }
            case "delete_load_case":
            {
                var caseName = Name(item.Target ?? item.Name!);
                await RequireLoadingAnalysisGateway(op).DeleteLoadCaseSafeAsync(caseName, token).ConfigureAwait(false);
                knownLoadCases.Remove(caseName);
                return (caseName, false, false);
            }
            case "set_grid_lines":
            {
                var req = ParseSetGridLinesBatchItem(item);
                var res = await RequirePhase5ModelingGateway(op).SetGridLinesAsync(req, token).ConfigureAwait(false);
                return ($"{res.GridSystemName}(X={res.XLineCount},Y={res.YLineCount},Gen={res.GeneralLineCount})", false, false);
            }
            case "add_group":
            {
                var groupName = Name(item.Name!);
                var color = TryGetInt(item.Config, "color") ?? -1;
                await RequirePhase5ModelingGateway(op).SetGroupAsync(groupName, color, token).ConfigureAwait(false);
                return (groupName, false, false);
            }
            case "delete_group":
            {
                var groupName = Name(item.Target ?? item.Name!);
                await RequirePhase5ModelingGateway(op).DeleteGroupAsync(groupName, token).ConfigureAwait(false);
                return (groupName, false, false);
            }
            case "assign_group":
            {
                var req = ParseGroupMembershipBatchItem(item);
                var map = req.ObjectType.Trim().ToLowerInvariant() switch
                {
                    "point" or "joint" => pointNameMap,
                    "frame" => frameNameMap,
                    "area" or "shell" => areaNameMap,
                    _ => null
                };
                var resolvedNames = map is not null
                    ? req.ObjectNames.Select(n => ResolveMapped(map, n)).ToArray()
                    : req.ObjectNames;
                var res = await RequirePhase5ModelingGateway(op)
                    .SetGroupMembershipAsync(req with { ObjectNames = resolvedNames }, token)
                    .ConfigureAwait(false);
                return ($"{res.GroupName}:{res.ObjectType}({res.UpdatedCount})", false, false);
            }
            case "cleanup_unused_definitions":
            {
                var req = ParseCleanupUnusedDefinitionsBatchItem(item);
                var res = await RequirePhase5ModelingGateway(op).CleanupUnusedDefinitionsAsync(req, token).ConfigureAwait(false);
                return ($"deleted(frames={res.DeletedFrameSections.Count},areas={res.DeletedAreaSections.Count},mats={res.DeletedMaterials.Count})", false, false);
            }
            default:
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported batch operation '{op}'.");
        }
    }
}
