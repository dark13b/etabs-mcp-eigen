using System.Text.Json;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Editing;

public sealed partial class ModelEditingService
{
    private static readonly JsonSerializerOptions Phase4SnakeCaseOptions = CreatePhase4SnakeCaseOptions();
    private static readonly JsonSerializerOptions Phase4CamelCaseOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static JsonSerializerOptions CreatePhase4SnakeCaseOptions()
    {
        var options = ToolJson.CreateOptions();
        options.PropertyNameCaseInsensitive = true;
        return options;
    }

    private static T? DeserializePhase4<T>(string rawJson)
    {
        var useSnake = HasSnakeCasePropertyName(rawJson);
        return JsonSerializer.Deserialize<T>(rawJson, useSnake ? Phase4SnakeCaseOptions : Phase4CamelCaseOptions);
    }

    private static bool HasSnakeCasePropertyName(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return HasSnakeCasePropertyName(doc.RootElement);
    }

    private static bool HasSnakeCasePropertyName(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (prop.Name.Contains('_', StringComparison.Ordinal))
                {
                    return true;
                }

                if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array && HasSnakeCasePropertyName(prop.Value))
                {
                    return true;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (HasSnakeCasePropertyName(item))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private IEtabsStiffnessGateway RequireStiffnessGateway(string operation) =>
        stiffness ?? throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Operation '{operation}' requires IEtabsStiffnessGateway, which is not configured in this host.");

    private IEtabsFoundationGateway RequireFoundationGateway(string operation) =>
        foundation ?? throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Operation '{operation}' requires IEtabsFoundationGateway, which is not configured in this host.");

    private IEtabsLoadingAnalysisGateway RequireLoadingAnalysisGateway(string operation) =>
        loadingAnalysis ?? throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Operation '{operation}' requires IEtabsLoadingAnalysisGateway, which is not configured in this host.");

    private IEtabsConcreteDesignGateway RequireConcreteDesignGateway(string operation) =>
        concreteDesign ?? throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Operation '{operation}' requires IEtabsConcreteDesignGateway, which is not configured in this host.");

    private static bool HasExtendedMaterialProperties(BatchModelOperation item) =>
        item.UnitWeight.HasValue
        || item.MassDensity.HasValue
        || item.Fc.HasValue
        || item.IsLightweight.HasValue
        || item.FcsFactor.HasValue
        || item.Fy.HasValue
        || item.Fu.HasValue
        || item.EFy.HasValue
        || item.EFu.HasValue;

    private static void ValidateExtendedMaterialProperties(BatchModelOperation item)
    {
        if (item.UnitWeight.HasValue)
        {
            NonNegative(item.UnitWeight.Value, "unitWeight");
        }

        if (item.MassDensity.HasValue)
        {
            NonNegative(item.MassDensity.Value, "massDensity");
        }

        if (item.Fc.HasValue)
        {
            Positive(item.Fc.Value, "fc");
        }

        if (item.FcsFactor.HasValue)
        {
            Positive(item.FcsFactor.Value, "fcsFactor");
        }

        if (item.Fy.HasValue)
        {
            Positive(item.Fy.Value, "fy");
        }

        if (item.Fu.HasValue)
        {
            Positive(item.Fu.Value, "fu");
        }

        if (item.EFy.HasValue)
        {
            Positive(item.EFy.Value, "eFy");
        }

        if (item.EFu.HasValue)
        {
            Positive(item.EFu.Value, "eFu");
        }
    }

    private static MaterialEngineeringWriteRequest BuildMaterialEngineeringRequest(
        string validName,
        string validType,
        BatchModelOperation item)
    {
        var v = item.Values!;
        var isRebar = string.Equals(validType, "Rebar", StringComparison.OrdinalIgnoreCase);
        return new MaterialEngineeringWriteRequest(
            Name: validName,
            MaterialType: validType,
            ElasticModulusKnPerM2: v[0],
            PoissonRatio: v[1],
            ThermalCoeffPerC: v[2],
            UnitWeightKnPerM3: item.UnitWeight,
            MassDensityKnS2PerM4: item.MassDensity,
            ConcreteFcKnPerM2: item.Fc,
            IsLightweight: item.IsLightweight,
            FcsFactor: item.FcsFactor,
            SteelFyKnPerM2: isRebar ? null : item.Fy,
            SteelFuKnPerM2: isRebar ? null : item.Fu,
            SteelEFyKnPerM2: isRebar ? null : item.EFy,
            SteelEFuKnPerM2: isRebar ? null : item.EFu,
            RebarFyKnPerM2: isRebar ? item.Fy : null,
            RebarFuKnPerM2: isRebar ? item.Fu : null,
            RebarEFyKnPerM2: isRebar ? item.EFy : null,
            RebarEFuKnPerM2: isRebar ? item.EFu : null);
    }

    private static FrameStiffnessModifiers ParseFrameModifiers(IReadOnlyList<double>? values)
    {
        if (values is null || values.Count != FrameStiffnessModifiers.OapiArrayLength)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Frame stiffness modifiers require exactly {FrameStiffnessModifiers.OapiArrayLength} values [Area, As2, As3, Torsion, I22, I33, Mass, Weight].");
        }

        var modifiers = new FrameStiffnessModifiers(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7]);
        modifiers.ValidateForWrite();
        return modifiers;
    }

    private static AreaStiffnessModifiers ParseAreaModifiers(IReadOnlyList<double>? values)
    {
        if (values is null || values.Count != AreaStiffnessModifiers.OapiArrayLength)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Area stiffness modifiers require exactly {AreaStiffnessModifiers.OapiArrayLength} values [F11, F22, F12, M11, M22, M12, V13, V23, Mass, Weight].");
        }

        var modifiers = new AreaStiffnessModifiers(
            values[0], values[1], values[2], values[3], values[4],
            values[5], values[6], values[7], values[8], values[9]);
        modifiers.ValidateForWrite();
        return modifiers;
    }

    private static void ValidateFrameSectionRebarOption(string sectionName, BatchModelOperation item)
    {
        if (item.RebarBeam.HasValue && item.RebarColumn.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_section cannot specify both rebarBeam and rebarColumn.");
        }

        if (!string.IsNullOrWhiteSpace(item.ConcreteDesignType))
        {
            var dt = item.ConcreteDesignType.Trim();
            if (string.Equals(dt, "Beam", StringComparison.OrdinalIgnoreCase))
            {
                if (!item.RebarBeam.HasValue)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_section with concreteDesignType='Beam' requires explicit rebarBeam parameters.");
                }
            }
            else if (string.Equals(dt, "Column", StringComparison.OrdinalIgnoreCase))
            {
                if (!item.RebarColumn.HasValue)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_section with concreteDesignType='Column' requires explicit rebarColumn parameters.");
                }
            }
            else
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"concreteDesignType must be 'Beam' or 'Column', got '{dt}'.");
            }
        }

        if (item.RebarBeam.HasValue)
        {
            _ = ParseConcreteBeamRebar(sectionName, item.RebarBeam.Value);
        }

        if (item.RebarColumn.HasValue)
        {
            _ = ParseConcreteColumnRebar(sectionName, item.RebarColumn.Value);
        }
    }

    private async Task ApplyFrameSectionRebarIfSpecifiedAsync(string sectionName, BatchModelOperation item, CancellationToken token)
    {
        if (item.RebarBeam.HasValue)
        {
            var def = ParseConcreteBeamRebar(sectionName, item.RebarBeam.Value);
            await RequireConcreteDesignGateway("add_frame_section with rebarBeam")
                .SetConcreteBeamRebarAsync(def, token)
                .ConfigureAwait(false);
        }
        else if (item.RebarColumn.HasValue)
        {
            var def = ParseConcreteColumnRebar(sectionName, item.RebarColumn.Value);
            await RequireConcreteDesignGateway("add_frame_section with rebarColumn")
                .SetConcreteColumnRebarAsync(def, token)
                .ConfigureAwait(false);
        }
    }

    private static IReadOnlyList<StaticLinearLoadEntry> ParseStaticLinearLoads(JsonElement loadsElement)
    {
        var parsed = DeserializePhase4<List<StaticLinearLoadEntry>>(loadsElement.GetRawText());
        if (parsed is null || parsed.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_load_case loads must be a non-empty array of {loadType, loadName, scaleFactor}.");
        }

        return parsed;
    }

    private static bool IsModalLoadCaseOperation(BatchModelOperation item) =>
        item.MaxModes.HasValue
        || item.MinModes.HasValue
        || string.Equals(item.Type?.Trim(), "ModalEigen", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.Type?.Trim(), "ModalRitz", StringComparison.OrdinalIgnoreCase);

    private static string ValidateModalCaseOp(BatchModelOperation item)
    {
        var validName = Name(item.Name ?? string.Empty);
        var maxModes = item.MaxModes ?? TryGetInt(item.Config, "maxModes", "max_modes") ?? 0;
        var minModes = item.MinModes ?? TryGetInt(item.Config, "minModes", "min_modes") ?? 1;
        if (maxModes < 1 || minModes < 1 || minModes > maxModes)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Modal load case '{validName}' requires 1 <= minModes <= maxModes.");
        }

        var modalType = item.Type?.Trim();
        if (!string.IsNullOrWhiteSpace(modalType)
            && !string.Equals(modalType, "Eigen", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(modalType, "Ritz", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(modalType, "ModalEigen", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(modalType, "ModalRitz", StringComparison.OrdinalIgnoreCase))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Modal case type must be 'Eigen', 'Ritz', 'ModalEigen', or 'ModalRitz', got '{modalType}'.");
        }

        return validName;
    }

    private async Task ExecuteModalCaseAsync(string validName, BatchModelOperation item, CancellationToken token)
    {
        var gw = RequireLoadingAnalysisGateway("set_modal_case");
        var maxModes = item.MaxModes ?? TryGetInt(item.Config, "maxModes", "max_modes") ?? 0;
        var minModes = item.MinModes ?? TryGetInt(item.Config, "minModes", "min_modes") ?? 1;
        var isRitz = string.Equals(item.Type?.Trim(), "Ritz", StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Type?.Trim(), "ModalRitz", StringComparison.OrdinalIgnoreCase);

        if (isRitz)
        {
            var ritzLoads = DeserializeOptional<IReadOnlyList<ModalRitzLoadEntry>>(item.Config, "loads");
            await gw.SetModalRitzCaseAsync(new ModalRitzCaseDefinition(validName, maxModes, minModes, ritzLoads), token)
                .ConfigureAwait(false);
        }
        else
        {
            var eigenLoads = DeserializeOptional<IReadOnlyList<ModalEigenLoadEntry>>(item.Config, "loads");
            await gw.SetModalEigenCaseAsync(
                new ModalEigenCaseDefinition(
                    validName,
                    maxModes,
                    minModes,
                    ShiftFrequency: TryGetDouble(item.Config, "shiftFrequency", "shift_frequency"),
                    CutoffFrequency: TryGetDouble(item.Config, "cutoffFrequency", "cutoff_frequency"),
                    ConvergenceTolerance: TryGetDouble(item.Config, "convergenceTolerance", "convergence_tolerance"),
                    AllowAutoFrequencyShift: TryGetBool(item.Config, "allowAutoFrequencyShift", "allow_auto_frequency_shift"),
                    Loads: eigenLoads),
                token).ConfigureAwait(false);
        }
    }

    private void ValidatePhase4BatchStepPass1(
        int i,
        string op,
        BatchModelOperation item,
        List<BatchValidationError> errors,
        HashSet<string> batchMaterials,
        HashSet<string> batchAreas,
        HashSet<string> batchLoadCases,
        HashSet<string> batchAreaSprings,
        HashSet<string> batchPointSprings,
        HashSet<string> batchRsFunctions)
    {
        switch (op)
        {
            case "set_material_properties":
            {
                if (item.Values is null || item.Values.Count != 3)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_material_properties requires values=[elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC].");
                }

                var (validName, _) = ValidateMaterial(item.Name ?? string.Empty, item.Type ?? string.Empty, item.Values[0], item.Values[1], item.Values[2]);
                ValidateExtendedMaterialProperties(item);
                batchMaterials.Add(validName);
                break;
            }
            case "assign_frame_modifiers":
            {
                Name(item.Target ?? item.Name ?? string.Empty);
                var scope = (item.Type ?? "object").Trim();
                if (!scope.Equals("object", StringComparison.OrdinalIgnoreCase) && !scope.Equals("section", StringComparison.OrdinalIgnoreCase))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_frame_modifiers type must be 'object' or 'section'.");
                }

                ParseFrameModifiers(item.Modifiers ?? item.Values);
                break;
            }
            case "assign_area_modifiers":
            {
                Name(item.Target ?? item.Name ?? string.Empty);
                var scope = (item.Type ?? "object").Trim();
                if (!scope.Equals("object", StringComparison.OrdinalIgnoreCase) && !scope.Equals("section", StringComparison.OrdinalIgnoreCase))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_area_modifiers type must be 'object' or 'section'.");
                }

                ParseAreaModifiers(item.Modifiers ?? item.Values);
                break;
            }
            case "assign_frame_local_axes":
            {
                Name(item.Target ?? item.Name ?? string.Empty);
                var angle = item.LocalAxisDegrees ?? (item.Values is { Count: 1 } ? item.Values[0] : (double?)null);
                if (!angle.HasValue)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_frame_local_axes requires localAxisDegrees or values=[angleDegrees].");
                }

                Finite(angle.Value, "localAxisDegrees");
                break;
            }
            case "add_area_spring":
            {
                var validName = Name(item.Name ?? string.Empty);
                if (item.Values is null || item.Values.Count != 3)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_area_spring requires values=[u1KnPerM3, u2KnPerM3, u3KnPerM3].");
                }

                NonNegative(item.Values[0], "u1");
                NonNegative(item.Values[1], "u2");
                NonNegative(item.Values[2], "u3");
                _ = ParseAreaSpringNonlinearOption(item.Type);
                if (!batchAreaSprings.Add(validName))
                {
                    errors.Add(new BatchValidationError(i, op, $"Duplicate area spring '{validName}' in batch."));
                }

                break;
            }
            case "assign_area_spring":
                Name(item.Target ?? string.Empty);
                Name(item.Ref ?? string.Empty);
                break;
            case "add_point_spring":
            {
                var validName = Name(item.Name ?? string.Empty);
                if (item.Values is null || (item.Values.Count != 3 && item.Values.Count != 6))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_point_spring requires values with 3 [ux, uy, uz] or 6 [ux, uy, uz, rx, ry, rz] entries.");
                }

                for (var idx = 0; idx < item.Values.Count; idx++)
                {
                    NonNegative(item.Values[idx], $"k[{idx}]");
                }

                if (!batchPointSprings.Add(validName))
                {
                    errors.Add(new BatchValidationError(i, op, $"Duplicate point spring '{validName}' in batch."));
                }

                break;
            }
            case "assign_point_spring":
            {
                Name(item.Target ?? string.Empty);
                var hasRef = !string.IsNullOrWhiteSpace(item.Ref);
                var hasDirect = item.Values is { Count: 3 or 6 };
                if (hasRef == hasDirect)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_point_spring requires either ref=springPropertyName OR values=[u1, u2, u3(, r1, r2, r3)].");
                }

                if (hasDirect)
                {
                    for (var idx = 0; idx < item.Values!.Count; idx++)
                    {
                        NonNegative(item.Values[idx], $"k[{idx}]");
                    }
                }

                break;
            }
            case "set_area_auto_mesh":
            {
                var kind = (item.Type ?? "floor").Trim().ToLowerInvariant();
                if (kind is not ("floor" or "wall" or "global"))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_area_auto_mesh type must be 'floor', 'wall', or 'global'.");
                }

                if (kind is "floor" or "wall")
                {
                    Name(item.Target ?? string.Empty);
                }

                if (string.IsNullOrWhiteSpace(item.Ref) && !TryHasString(item.Config, "meshOption", "mesh_option"))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_area_auto_mesh requires meshOption via ref or config.meshOption.");
                }

                break;
            }
            case "add_area_opening":
            {
                var hasPoints = item.Names is { Count: >= 3 };
                var hasCoords = item.Xs is { Count: >= 3 } && item.Ys is { Count: >= 3 } && item.Zs is { Count: >= 3 }
                    && item.Xs.Count == item.Ys.Count && item.Xs.Count == item.Zs.Count;
                if (hasPoints == hasCoords)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_area_opening requires either names=[p1,p2,p3,...] OR equal-length xs, ys, zs (>=3 vertices).");
                }

                if (hasCoords)
                {
                    for (var idx = 0; idx < item.Xs!.Count; idx++)
                    {
                        Finite(item.Xs[idx], "xs");
                        Finite(item.Ys![idx], "ys");
                        Finite(item.Zs![idx], "zs");
                    }
                }

                if (!string.IsNullOrWhiteSpace(item.Name))
                {
                    batchAreas.Add(Name(item.Name));
                }

                break;
            }
            case "set_area_opening":
            case "remove_area_opening":
                Name(item.Target ?? string.Empty);
                break;
            case "set_auto_seismic":
            {
                var patternName = Name(item.Target ?? item.Name ?? string.Empty);
                var code = (item.Type ?? "ASCE7-16").Trim();
                if (code.Equals("ASCE7-16", StringComparison.OrdinalIgnoreCase) || code.Equals("ASCE 7-16", StringComparison.OrdinalIgnoreCase))
                {
                    _ = ParseAutoSeismicAsce716(patternName, item.Config);
                }
                else if (code.Equals("ASCE7-22", StringComparison.OrdinalIgnoreCase) || code.Equals("ASCE 7-22", StringComparison.OrdinalIgnoreCase))
                {
                    _ = ParseAutoSeismicAsce722(patternName, item.Config);
                }
                else
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"set_auto_seismic type must be 'ASCE7-16' or 'ASCE7-22', got '{code}'.");
                }

                break;
            }
            case "add_response_spectrum_function":
            {
                var validName = Name(item.Name ?? string.Empty);
                var funcType = (item.Type ?? string.Empty).Trim();
                if (funcType.Equals("User", StringComparison.OrdinalIgnoreCase))
                {
                    _ = ParseUserRsFunction(validName, item.Config);
                }
                else if (funcType.Equals("ASCE7-16", StringComparison.OrdinalIgnoreCase) || funcType.Equals("ASCE 7-16", StringComparison.OrdinalIgnoreCase))
                {
                    _ = ParseAsce716RsFunction(validName, item.Config);
                }
                else if (funcType.Equals("ASCE7-22", StringComparison.OrdinalIgnoreCase) || funcType.Equals("ASCE 7-22", StringComparison.OrdinalIgnoreCase))
                {
                    _ = ParseAsce722RsFunction(validName, item.Config);
                }
                else
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"add_response_spectrum_function type must be 'User', 'ASCE7-16', or 'ASCE7-22', got '{funcType}'.");
                }

                if (!batchRsFunctions.Add(validName))
                {
                    errors.Add(new BatchValidationError(i, op, $"Duplicate response spectrum function '{validName}' in batch."));
                }

                break;
            }
            case "add_response_spectrum_case":
            {
                var validName = Name(item.Name ?? string.Empty);
                _ = ParseResponseSpectrumCase(validName, item.Ref, item.Config);
                if (!batchLoadCases.Add(validName))
                {
                    errors.Add(new BatchValidationError(i, op, $"Duplicate load case '{validName}' in batch."));
                }

                break;
            }
            case "set_modal_case":
            {
                var validName = ValidateModalCaseOp(item);
                batchLoadCases.Add(validName);
                break;
            }
            case "assign_frame_distributed_load":
            {
                var frameName = Name(item.Target ?? string.Empty);
                var patternName = Name(item.Ref ?? string.Empty);
                _ = ParseFrameDistributedLoad(frameName, patternName, item);
                break;
            }
            case "set_pdelta_options":
                _ = ParseGlobalPDeltaOptions(item);
                break;
            case "set_concrete_rebar_beam":
            {
                var sectionName = Name(item.Target ?? item.Name ?? string.Empty);
                var payload = item.RebarBeam ?? item.Config
                    ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_concrete_rebar_beam requires rebarBeam or config JSON payload.");
                _ = ParseConcreteBeamRebar(sectionName, payload);
                break;
            }
            case "set_concrete_rebar_column":
            {
                var sectionName = Name(item.Target ?? item.Name ?? string.Empty);
                var payload = item.RebarColumn ?? item.Config
                    ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_concrete_rebar_column requires rebarColumn or config JSON payload.");
                _ = ParseConcreteColumnRebar(sectionName, payload);
                break;
            }
            case "set_design_code":
                _ = ParseDesignDomain(item.Type);
                Name(item.Ref ?? item.Name ?? string.Empty);
                break;
            case "set_design_combos":
                _ = ParseDesignDomain(item.Type);
                if (item.Names is null || item.Names.Count == 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_design_combos requires non-empty names=[combo1, ...].");
                }

                if (item.Flags is not null && item.Flags.Count != item.Names.Count)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_design_combos flags length must match names length when supplied.");
                }

                foreach (var combo in item.Names)
                {
                    Name(combo);
                }

                break;
            case "set_concrete_design_overwrite":
            {
                var isGroup = string.Equals(item.Type?.Trim(), "group", StringComparison.OrdinalIgnoreCase);
                if (isGroup)
                {
                    Name(item.Target ?? item.Name ?? string.Empty);
                }
                else if (item.Names is { Count: > 0 })
                {
                    foreach (var frame in item.Names)
                    {
                        Name(frame);
                    }
                }
                else
                {
                    Name(item.Target ?? string.Empty);
                }

                _ = ParseConcreteOverwritePhase5(item);
                break;
            }
            default:
                ValidatePhase5BatchStepPass1(i, op, item, errors);
                break;
        }
    }

    private static void ValidatePhase4BatchStepPass2(
        int i,
        string op,
        BatchModelOperation item,
        List<BatchValidationError> errors,
        HashSet<string> allFrameSections,
        HashSet<string> allAreaSections,
        HashSet<string> allPoints,
        HashSet<string> allFrames,
        HashSet<string> allAreas,
        HashSet<string> allLoadPatterns,
        HashSet<string> allLoadCases,
        HashSet<string> allLoadCombos,
        HashSet<string> allAreaSprings,
        HashSet<string> allPointSprings,
        HashSet<string> allRsFunctions)
    {
        switch (op)
        {
            case "assign_frame_modifiers":
            {
                var target = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                var isSection = string.Equals(item.Type?.Trim(), "section", StringComparison.OrdinalIgnoreCase);
                if (target.Length > 0)
                {
                    if (isSection && !allFrameSections.Contains(target))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced frame section '{target}' is not defined in this session or batch."));
                    }
                    else if (!isSection && !allFrames.Contains(target))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced frame '{target}' is not defined in this session or batch."));
                    }
                }

                break;
            }
            case "assign_area_modifiers":
            {
                var target = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                var isSection = string.Equals(item.Type?.Trim(), "section", StringComparison.OrdinalIgnoreCase);
                if (target.Length > 0)
                {
                    if (isSection && !allAreaSections.Contains(target))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area section '{target}' is not defined in this session or batch."));
                    }
                    else if (!isSection && !allAreas.Contains(target))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area '{target}' is not defined in this session or batch."));
                    }
                }

                break;
            }
            case "assign_frame_local_axes":
            {
                var target = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                if (target.Length > 0 && !allFrames.Contains(target))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced frame '{target}' is not defined in this session or batch."));
                }

                break;
            }
            case "set_concrete_design_overwrite":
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
                    else
                    {
                        var target = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                        if (target.Length > 0 && !allFrames.Contains(target))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced frame '{target}' is not defined in this session or batch."));
                        }
                    }
                }

                break;
            }
            case "assign_area_spring":
            {
                var target = item.Target?.Trim() ?? string.Empty;
                var spring = item.Ref?.Trim() ?? string.Empty;
                if (target.Length > 0 && !allAreas.Contains(target))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced area '{target}' is not defined in this session or batch."));
                }

                if (spring.Length > 0 && !allAreaSprings.Contains(spring))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced area spring '{spring}' is not defined in this session or batch."));
                }

                break;
            }
            case "assign_point_spring":
            {
                var target = item.Target?.Trim() ?? string.Empty;
                if (target.Length > 0 && !allPoints.Contains(target))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced point '{target}' is not defined in this session or batch."));
                }

                if (!string.IsNullOrWhiteSpace(item.Ref) && !allPointSprings.Contains(item.Ref.Trim()))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced point spring '{item.Ref.Trim()}' is not defined in this session or batch."));
                }

                break;
            }
            case "add_area_opening":
                if (item.Names is not null)
                {
                    foreach (var pt in item.Names)
                    {
                        if (!string.IsNullOrWhiteSpace(pt) && !allPoints.Contains(pt.Trim()))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced point '{pt.Trim()}' is not defined in this session or batch."));
                        }
                    }
                }

                break;
            case "set_area_opening":
            case "remove_area_opening":
                if (!string.IsNullOrWhiteSpace(item.Target) && !allAreas.Contains(item.Target.Trim()))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced area '{item.Target.Trim()}' is not defined in this session or batch."));
                }

                break;
            case "set_auto_seismic":
            {
                var pat = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                if (pat.Length > 0 && !allLoadPatterns.Contains(pat))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{pat}' is not defined in this session or batch."));
                }

                break;
            }
            case "add_response_spectrum_case":
            {
                var modal = item.Ref?.Trim() ?? TryGetString(item.Config, "modalCase", "modal_case")?.Trim() ?? string.Empty;
                if (modal.Length > 0 && !allLoadCases.Contains(modal))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced modal load case '{modal}' is not defined in this session or batch."));
                }

                if (item.Config.HasValue)
                {
                    var loads = DeserializeOptional<IReadOnlyList<ResponseSpectrumLoadEntry>>(item.Config, "loads");
                    if (loads is not null)
                    {
                        foreach (var l in loads)
                        {
                            if (!string.IsNullOrWhiteSpace(l.FunctionName) && !allRsFunctions.Contains(l.FunctionName.Trim()))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Referenced response spectrum function '{l.FunctionName.Trim()}' is not defined in this session or batch."));
                            }
                        }
                    }
                }

                break;
            }
            case "assign_frame_distributed_load":
                if (!string.IsNullOrWhiteSpace(item.Target) && !allFrames.Contains(item.Target.Trim()))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced frame '{item.Target.Trim()}' is not defined in this session or batch."));
                }

                if (!string.IsNullOrWhiteSpace(item.Ref) && !allLoadPatterns.Contains(item.Ref.Trim()))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{item.Ref.Trim()}' is not defined in this session or batch."));
                }

                break;
            case "set_concrete_rebar_beam":
            case "set_concrete_rebar_column":
            {
                var sec = (item.Target ?? item.Name)?.Trim() ?? string.Empty;
                if (sec.Length > 0 && !allFrameSections.Contains(sec))
                {
                    errors.Add(new BatchValidationError(i, op, $"Referenced frame section '{sec}' is not defined in this session or batch."));
                }

                break;
            }
            case "set_design_combos":
                if (item.Names is not null)
                {
                    foreach (var combo in item.Names)
                    {
                        if (!string.IsNullOrWhiteSpace(combo) && !allLoadCombos.Contains(combo.Trim()))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced load combination '{combo.Trim()}' is not defined in this session or batch."));
                        }
                    }
                }

                break;
            default:
                ValidatePhase5BatchStepPass2(i, op, item, errors, allPoints, allFrames, allAreas);
                break;
        }
    }

    private async Task<(string? CreatedName, bool ReusedExistingDefault, bool UpdatedExistingDefault)> ExecutePhase4BatchStepAsync(
        string op,
        BatchModelOperation item,
        Dictionary<string, string> pointNameMap,
        Dictionary<string, string> frameNameMap,
        Dictionary<string, string> areaNameMap,
        Dictionary<string, string> remappedNames,
        CancellationToken token)
    {
        switch (op)
        {
            case "set_material_properties":
            {
                var v = item.Values!;
                var (validName, validType) = ValidateMaterial(item.Name!, item.Type!, v[0], v[1], v[2]);
                await RequireStiffnessGateway(op)
                    .WriteMaterialEngineeringPropertiesAsync(BuildMaterialEngineeringRequest(validName, validType, item), token)
                    .ConfigureAwait(false);
                knownMaterials.Add(validName);
                return (validName, false, false);
            }
            case "assign_frame_modifiers":
            {
                var mods = ParseFrameModifiers(item.Modifiers ?? item.Values);
                var isSection = string.Equals(item.Type?.Trim(), "section", StringComparison.OrdinalIgnoreCase);
                var rawTarget = Name(item.Target ?? item.Name!);
                var target = isSection ? rawTarget : ResolveMapped(frameNameMap, rawTarget);
                var gw = RequireStiffnessGateway(op);
                if (isSection)
                {
                    await gw.SetFrameSectionModifiersAsync(target, mods, token).ConfigureAwait(false);
                }
                else
                {
                    await gw.SetFrameObjectModifiersAsync(target, mods, token).ConfigureAwait(false);
                }

                return (target, false, false);
            }
            case "assign_area_modifiers":
            {
                var mods = ParseAreaModifiers(item.Modifiers ?? item.Values);
                var isSection = string.Equals(item.Type?.Trim(), "section", StringComparison.OrdinalIgnoreCase);
                var rawTarget = Name(item.Target ?? item.Name!);
                var target = isSection ? rawTarget : ResolveMapped(areaNameMap, rawTarget);
                var gw = RequireStiffnessGateway(op);
                if (isSection)
                {
                    await gw.SetAreaSectionModifiersAsync(target, mods, token).ConfigureAwait(false);
                }
                else
                {
                    await gw.SetAreaObjectModifiersAsync(target, mods, token).ConfigureAwait(false);
                }

                return (target, false, false);
            }
            case "assign_frame_local_axes":
            {
                var target = ResolveMapped(frameNameMap, item.Target ?? item.Name!);
                var angle = item.LocalAxisDegrees ?? item.Values![0];
                string? expI = item.Names is { Count: >= 1 } ? ResolveMapped(pointNameMap, item.Names[0]) : null;
                string? expJ = item.Names is { Count: >= 2 } ? ResolveMapped(pointNameMap, item.Names[1]) : null;
                await RequireStiffnessGateway(op)
                    .SetFrameLocalAxesAsync(target, angle, expI, expJ, token)
                    .ConfigureAwait(false);
                return (target, false, false);
            }
            case "add_area_spring":
            {
                var validName = Name(item.Name!);
                var v = item.Values!;
                var nonlin = ParseAreaSpringNonlinearOption(item.Type);
                var req = new AreaSpringPropertyRequest(
                    validName,
                    v[0],
                    v[1],
                    v[2],
                    NonlinearOption3: nonlin,
                    Notes: TryGetString(item.Config, "notes") ?? string.Empty);
                await RequireFoundationGateway(op).SetAreaSpringPropertyAsync(req, token).ConfigureAwait(false);
                knownAreaSprings.Add(validName);
                return (validName, false, false);
            }
            case "assign_area_spring":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                await RequireFoundationGateway(op).SetAreaSpringAssignmentAsync(area, Name(item.Ref!), token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "add_point_spring":
            {
                var validName = Name(item.Name!);
                var v = item.Values!;
                var req = new PointSpringPropertyRequest(
                    validName,
                    v[0],
                    v[1],
                    v[2],
                    v.Count >= 6 ? v[3] : 0,
                    v.Count >= 6 ? v[4] : 0,
                    v.Count >= 6 ? v[5] : 0,
                    CoordinateSystem: string.IsNullOrWhiteSpace(item.Type) ? "Global" : item.Type.Trim());
                await RequireFoundationGateway(op).SetPointSpringPropertyAsync(req, token).ConfigureAwait(false);
                knownPointSprings.Add(validName);
                return (validName, false, false);
            }
            case "assign_point_spring":
            {
                var pt = ResolveMapped(pointNameMap, item.Target!);
                var gw = RequireFoundationGateway(op);
                if (!string.IsNullOrWhiteSpace(item.Ref))
                {
                    await gw.SetPointSpringAssignmentAsync(pt, Name(item.Ref), token).ConfigureAwait(false);
                }
                else
                {
                    var v = item.Values!;
                    var isLocal = item.Flags is not { Count: > 0 } || item.Flags[0];
                    var replace = item.Flags is not { Count: > 1 } || item.Flags[1];
                    await gw.SetDirectPointSpringAsync(
                        new DirectPointSpringRequest(
                            pt,
                            v[0], v[1], v[2],
                            v.Count >= 6 ? v[3] : 0,
                            v.Count >= 6 ? v[4] : 0,
                            v.Count >= 6 ? v[5] : 0,
                            IsLocalCoordinateSystem: isLocal,
                            Replace: replace),
                        token).ConfigureAwait(false);
                }

                return (pt, false, false);
            }
            case "set_area_auto_mesh":
            {
                var gw = RequireFoundationGateway(op);
                var kind = (item.Type ?? "floor").Trim().ToLowerInvariant();
                var meshOption = !string.IsNullOrWhiteSpace(item.Ref)
                    ? item.Ref.Trim()
                    : TryGetString(item.Config, "meshOption", "mesh_option")!;
                if (kind == "global")
                {
                    var localized = TryGetBool(item.Config, "localized") ?? (item.Flags is { Count: >= 1 } && item.Flags[0]);
                    var mergeJoints = TryGetBool(item.Config, "mergeJoints", "merge_joints") ?? (item.Flags is { Count: >= 2 } ? item.Flags[1] : true);
                    var maxSize = TryGetDouble(item.Config, "maxMeshSizeMeters", "max_mesh_size_meters", "maxMeshSize")
                        ?? (item.Values is { Count: >= 1 } ? item.Values[0] : 1.25);
                    await gw.SetGlobalFloorAutoMeshSettingsAsync(
                        new GlobalFloorAutoMeshSettings(meshOption, localized, mergeJoints, maxSize),
                        token).ConfigureAwait(false);
                    return ("global", false, false);
                }

                var area = ResolveMapped(areaNameMap, item.Target!);
                if (kind == "wall")
                {
                    var wallOpt = new WallAutoMeshOption(
                        area,
                        meshOption,
                        Nv: TryGetInt(item.Config, "nv") ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : null),
                        Nh: TryGetInt(item.Config, "nh") ?? (item.Grid is { Count: >= 2 } ? item.Grid[1] : null),
                        Restraints: TryGetBool(item.Config, "restraints") ?? (item.Flags is { Count: >= 1 } ? item.Flags[0] : null));
                    await gw.SetWallAutoMeshOptionsAsync([wallOpt], token).ConfigureAwait(false);
                    return (area, false, false);
                }
                else
                {
                    var floorOpt = new FloorAutoMeshOption(
                        area,
                        meshOption,
                        N1: TryGetInt(item.Config, "n1") ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : null),
                        N2: TryGetInt(item.Config, "n2") ?? (item.Grid is { Count: >= 2 } ? item.Grid[1] : null),
                        AtBeams: TryGetBool(item.Config, "atBeams", "at_beams") ?? (item.Flags is { Count: >= 1 } ? item.Flags[0] : null),
                        AtWalls: TryGetBool(item.Config, "atWalls", "at_walls") ?? (item.Flags is { Count: >= 2 } ? item.Flags[1] : null),
                        AtGrids: TryGetBool(item.Config, "atGrids", "at_grids") ?? (item.Flags is { Count: >= 3 } ? item.Flags[2] : null),
                        Submesh: TryGetBool(item.Config, "submesh") ?? (item.Flags is { Count: >= 4 } ? item.Flags[3] : null),
                        SubmeshSizeMeters: TryGetDouble(item.Config, "submeshSizeMeters", "submesh_size_meters", "submeshSize")
                            ?? (item.Values is { Count: >= 1 } ? item.Values[0] : null),
                        Restraints: TryGetBool(item.Config, "restraints") ?? (item.Flags is { Count: >= 5 } ? item.Flags[4] : null));
                    await gw.SetFloorAutoMeshOptionsAsync([floorOpt], token).ConfigureAwait(false);
                    return (area, false, false);
                }
            }
            case "add_area_opening":
            {
                var gw = RequireFoundationGateway(op);
                var requestedName = item.Name?.Trim() ?? string.Empty;
                AreaOpeningInfo created;
                if (item.Names is { Count: >= 3 })
                {
                    var mappedPoints = item.Names.Select(p => ResolveMapped(pointNameMap, p)).ToArray();
                    created = await gw.CreateAreaOpeningByPointsAsync(new CreateOpeningByPointsRequest(mappedPoints, requestedName), token)
                        .ConfigureAwait(false);
                }
                else
                {
                    var vertices = new List<Point3D>(item.Xs!.Count);
                    for (var idx = 0; idx < item.Xs.Count; idx++)
                    {
                        vertices.Add(new Point3D(item.Xs[idx], item.Ys![idx], item.Zs![idx]));
                    }

                    var enforceCcw = item.Flags is not { Count: > 0 } || item.Flags[0];
                    created = await gw.CreateAreaOpeningByCoordsAsync(
                        new CreateOpeningByCoordsRequest(vertices, requestedName, EnforceCounterClockwise: enforceCcw),
                        token).ConfigureAwait(false);
                }

                knownAreas.Add(created.AreaName);
                if (!string.IsNullOrWhiteSpace(requestedName))
                {
                    knownAreas.Add(requestedName);
                    areaNameMap[requestedName] = created.AreaName;
                    if (!string.Equals(requestedName, created.AreaName, StringComparison.Ordinal))
                    {
                        remappedNames[requestedName] = created.AreaName;
                    }
                }

                return (created.AreaName, false, false);
            }
            case "set_area_opening":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                var isOpening = item.Flags is not { Count: > 0 } || item.Flags[0];
                await RequireFoundationGateway(op).SetAreaOpeningAsync(area, isOpening, token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "remove_area_opening":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                var allowNonOpening = item.Flags is { Count: > 0 } && item.Flags[0];
                await RequireFoundationGateway(op).DeleteAreaOpeningAsync(area, allowNonOpening, token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "set_auto_seismic":
            {
                var gw = RequireLoadingAnalysisGateway(op);
                var patternName = Name(item.Target ?? item.Name!);
                var code = (item.Type ?? "ASCE7-16").Trim();
                if (code.Equals("ASCE7-22", StringComparison.OrdinalIgnoreCase) || code.Equals("ASCE 7-22", StringComparison.OrdinalIgnoreCase))
                {
                    var def = ParseAutoSeismicAsce722(patternName, item.Config);
                    await gw.SetAutoSeismicAsce722Async(def, token).ConfigureAwait(false);
                }
                else
                {
                    var def = ParseAutoSeismicAsce716(patternName, item.Config);
                    await gw.SetAutoSeismicAsce716Async(def, useV1Overload: true, token).ConfigureAwait(false);
                }

                return (patternName, false, false);
            }
            case "add_response_spectrum_function":
            {
                var gw = RequireLoadingAnalysisGateway(op);
                var validName = Name(item.Name!);
                var funcType = item.Type!.Trim();
                if (funcType.Equals("User", StringComparison.OrdinalIgnoreCase))
                {
                    await gw.SetUserResponseSpectrumFunctionAsync(ParseUserRsFunction(validName, item.Config), token).ConfigureAwait(false);
                }
                else if (funcType.Equals("ASCE7-22", StringComparison.OrdinalIgnoreCase) || funcType.Equals("ASCE 7-22", StringComparison.OrdinalIgnoreCase))
                {
                    await gw.SetAsce722ResponseSpectrumFunctionAsync(ParseAsce722RsFunction(validName, item.Config), token).ConfigureAwait(false);
                }
                else
                {
                    await gw.SetAsce716ResponseSpectrumFunctionAsync(ParseAsce716RsFunction(validName, item.Config), token).ConfigureAwait(false);
                }

                knownRsFunctions.Add(validName);
                return (validName, false, false);
            }
            case "add_response_spectrum_case":
            {
                var validName = Name(item.Name!);
                var def = ParseResponseSpectrumCase(validName, item.Ref, item.Config);
                await RequireLoadingAnalysisGateway(op).SetResponseSpectrumLoadCaseAsync(def, token).ConfigureAwait(false);
                knownLoadCases.Add(validName);
                return (validName, false, false);
            }
            case "set_modal_case":
            {
                var validName = Name(item.Name!);
                await ExecuteModalCaseAsync(validName, item, token).ConfigureAwait(false);
                knownLoadCases.Add(validName);
                return (validName, false, false);
            }
            case "assign_frame_distributed_load":
            {
                var frame = ResolveMapped(frameNameMap, item.Target!);
                var def = ParseFrameDistributedLoad(frame, Name(item.Ref!), item);
                await RequireLoadingAnalysisGateway(op).SetFrameDistributedLoadAsync(def, token).ConfigureAwait(false);
                return (frame, false, false);
            }
            case "set_pdelta_options":
            {
                var opts = ParseGlobalPDeltaOptions(item);
                await RequireLoadingAnalysisGateway(op).SetGlobalPDeltaOptionsAsync(opts, token).ConfigureAwait(false);
                return (opts.Method, false, false);
            }
            case "set_concrete_rebar_beam":
            {
                var sectionName = Name(item.Target ?? item.Name!);
                var def = ParseConcreteBeamRebar(sectionName, (item.RebarBeam ?? item.Config)!.Value);
                await RequireConcreteDesignGateway(op).SetConcreteBeamRebarAsync(def, token).ConfigureAwait(false);
                return (sectionName, false, false);
            }
            case "set_concrete_rebar_column":
            {
                var sectionName = Name(item.Target ?? item.Name!);
                var def = ParseConcreteColumnRebar(sectionName, (item.RebarColumn ?? item.Config)!.Value);
                await RequireConcreteDesignGateway(op).SetConcreteColumnRebarAsync(def, token).ConfigureAwait(false);
                return (sectionName, false, false);
            }
            case "set_design_code":
            {
                var domain = ParseDesignDomain(item.Type);
                var codeName = Name(item.Ref ?? item.Name!);
                await RequireConcreteDesignGateway(op).SetDesignCodeAsync(domain, codeName, token).ConfigureAwait(false);
                return ($"{domain}:{codeName}", false, false);
            }
            case "set_design_combos":
            {
                var domain = ParseDesignDomain(item.Type);
                var gw = RequireConcreteDesignGateway(op);
                for (var idx = 0; idx < item.Names!.Count; idx++)
                {
                    var selected = item.Flags is null || item.Flags[idx];
                    await gw.SetDesignStrengthComboAsync(domain, Name(item.Names[idx]), selected, token).ConfigureAwait(false);
                }

                return ($"{domain}:{item.Names.Count}", false, false);
            }
            case "set_concrete_design_overwrite":
            {
                var (overwriteItem, overwriteValue) = ParseConcreteOverwritePhase5(item);
                var gw = RequireConcreteDesignGateway(op);
                var isGroup = string.Equals(item.Type?.Trim(), "group", StringComparison.OrdinalIgnoreCase);
                if (isGroup)
                {
                    var groupName = Name(item.Target ?? item.Name!);
                    await gw.SetConcreteDesignOverwriteByGroupAsync(groupName, overwriteItem, overwriteValue, token).ConfigureAwait(false);
                    return ($"group:{groupName}", false, false);
                }

                if (item.Names is { Count: > 0 })
                {
                    var mappedFrames = item.Names.Select(f => ResolveMapped(frameNameMap, f)).ToArray();
                    await gw.SetConcreteDesignOverwritesBulkAsync(mappedFrames, overwriteItem, overwriteValue, token).ConfigureAwait(false);
                    return ($"frames:{mappedFrames.Length}", false, false);
                }

                var frame = ResolveMapped(frameNameMap, item.Target!);
                await gw.SetConcreteDesignOverwriteAsync(frame, overwriteItem, overwriteValue, token).ConfigureAwait(false);
                return (frame, false, false);
            }
            default:
                return await ExecutePhase5BatchStepAsync(op, item, pointNameMap, frameNameMap, areaNameMap, token).ConfigureAwait(false);
        }
    }

    private static AreaSpringNonlinearOption ParseAreaSpringNonlinearOption(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return AreaSpringNonlinearOption.None;
        }

        var normalized = raw.Trim().Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal);
        return normalized.ToLowerInvariant() switch
        {
            "none" or "linear" or "0" => AreaSpringNonlinearOption.None,
            "compressiononly" or "1" => AreaSpringNonlinearOption.CompressionOnly,
            "tensiononly" or "2" => AreaSpringNonlinearOption.TensionOnly,
            _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown area spring nonlinear option '{raw}'. Use None, CompressionOnly, or TensionOnly.")
        };
    }

    private static ConcreteDesignDomain ParseDesignDomain(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Design domain type is required (Concrete, Steel, ShearWall, ConcreteSlab).");
        }

        var normalized = raw.Trim().Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return normalized.ToLowerInvariant() switch
        {
            "concrete" => ConcreteDesignDomain.Concrete,
            "steel" => ConcreteDesignDomain.Steel,
            "shearwall" => ConcreteDesignDomain.ShearWall,
            "concreteslab" or "slab" => ConcreteDesignDomain.ConcreteSlab,
            _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown design domain '{raw}'. Use Concrete, Steel, ShearWall, or ConcreteSlab.")
        };
    }

    private static ConcreteBeamRebarDefinition ParseConcreteBeamRebar(string sectionName, JsonElement element)
    {
        var longMat = TryGetString(element, "longitudinalRebarMaterial", "longitudinal_rebar_material")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarBeam requires longitudinalRebarMaterial.");
        var confMat = TryGetString(element, "confinementRebarMaterial", "confinement_rebar_material")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarBeam requires confinementRebarMaterial.");
        var coverTop = TryGetDouble(element, "coverTopMeters", "cover_top_meters", "coverTop")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarBeam requires coverTopMeters.");
        var coverBot = TryGetDouble(element, "coverBottomMeters", "cover_bottom_meters", "coverBottom")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarBeam requires coverBottomMeters.");
        Positive(coverTop, "coverTopMeters");
        Positive(coverBot, "coverBottomMeters");

        return new ConcreteBeamRebarDefinition(
            sectionName,
            Name(longMat),
            Name(confMat),
            coverTop,
            coverBot,
            TryGetDouble(element, "topLeftAreaSquareMeters", "top_left_area_square_meters") ?? 0,
            TryGetDouble(element, "topRightAreaSquareMeters", "top_right_area_square_meters") ?? 0,
            TryGetDouble(element, "bottomLeftAreaSquareMeters", "bottom_left_area_square_meters") ?? 0,
            TryGetDouble(element, "bottomRightAreaSquareMeters", "bottom_right_area_square_meters") ?? 0);
    }

    private static ConcreteColumnRebarDefinition ParseConcreteColumnRebar(string sectionName, JsonElement element)
    {
        var longMat = TryGetString(element, "longitudinalRebarMaterial", "longitudinal_rebar_material")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarColumn requires longitudinalRebarMaterial.");
        var confMat = TryGetString(element, "confinementRebarMaterial", "confinement_rebar_material")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarColumn requires confinementRebarMaterial.");
        var cover = TryGetDouble(element, "coverMeters", "cover_meters", "cover")
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "rebarColumn requires coverMeters.");
        Positive(cover, "coverMeters");

        var patternStr = TryGetString(element, "pattern") ?? "Rectangular";
        var pattern = patternStr.Trim().Equals("Circular", StringComparison.OrdinalIgnoreCase)
            ? ColumnRebarPattern.Circular
            : ColumnRebarPattern.Rectangular;

        var confStr = TryGetString(element, "confinementType", "confinement_type") ?? "Ties";
        var confinement = confStr.Trim().Equals("Spiral", StringComparison.OrdinalIgnoreCase)
            ? ColumnConfinementType.Spiral
            : ColumnConfinementType.Ties;

        return new ConcreteColumnRebarDefinition(
            sectionName,
            Name(longMat),
            Name(confMat),
            pattern,
            confinement,
            cover,
            TryGetInt(element, "numberCircularBars", "number_circular_bars") ?? 0,
            TryGetInt(element, "numberBarsAlong3Axis", "number_bars_along_3_axis") ?? 3,
            TryGetInt(element, "numberBarsAlong2Axis", "number_bars_along_2_axis") ?? 3,
            RebarSize: TryGetString(element, "rebarSize", "rebar_size"),
            TieSize: TryGetString(element, "tieSize", "tie_size"),
            TieSpacingMeters: TryGetDouble(element, "tieSpacingMeters", "tie_spacing_meters") ?? 0.15,
            Number2DirTieBars: TryGetInt(element, "number2DirTieBars", "number_2_dir_tie_bars") ?? 2,
            Number3DirTieBars: TryGetInt(element, "number3DirTieBars", "number_3_dir_tie_bars") ?? 2,
            ToBeDesigned: TryGetBool(element, "toBeDesigned", "to_be_designed") ?? true);
    }

    private static AutoSeismicAsce716Definition ParseAutoSeismicAsce716(string patternName, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_auto_seismic (ASCE7-16) requires a config object.");
        }

        var def = DeserializePhase4<AutoSeismicAsce716Definition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid ASCE7-16 auto-seismic config.");
        return def with { PatternName = patternName };
    }

    private static AutoSeismicAsce722Definition ParseAutoSeismicAsce722(string patternName, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_auto_seismic (ASCE7-22) requires a config object.");
        }

        var def = DeserializePhase4<AutoSeismicAsce722Definition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid ASCE7-22 auto-seismic config.");
        return def with { PatternName = patternName };
    }

    private static UserResponseSpectrumFunctionDefinition ParseUserRsFunction(string name, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_function (User) requires a config object.");
        }

        var def = DeserializePhase4<UserResponseSpectrumFunctionDefinition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid User response spectrum function config.");
        return def with { Name = name };
    }

    private static Asce716ResponseSpectrumFunctionDefinition ParseAsce716RsFunction(string name, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_function (ASCE7-16) requires a config object.");
        }

        var def = DeserializePhase4<Asce716ResponseSpectrumFunctionDefinition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid ASCE7-16 response spectrum function config.");
        return def with { Name = name };
    }

    private static Asce722ResponseSpectrumFunctionDefinition ParseAsce722RsFunction(string name, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_function (ASCE7-22) requires a config object.");
        }

        var def = DeserializePhase4<Asce722ResponseSpectrumFunctionDefinition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid ASCE7-22 response spectrum function config.");
        return def with { Name = name };
    }

    private static ResponseSpectrumLoadCaseDefinition ParseResponseSpectrumCase(string name, string? modalCaseRef, JsonElement? config)
    {
        if (!config.HasValue || config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_case requires a config object with loads and modalCase.");
        }

        var def = DeserializePhase4<ResponseSpectrumLoadCaseDefinition>(config.Value.GetRawText())
            ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid response spectrum case config.");
        var modalCase = !string.IsNullOrWhiteSpace(modalCaseRef) ? modalCaseRef.Trim() : def.ModalCase;
        if (string.IsNullOrWhiteSpace(modalCase))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_case requires modalCase (via ref or config.modalCase).");
        }

        if (def.Loads is null || def.Loads.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_response_spectrum_case requires at least one directional load entry in config.loads.");
        }

        return def with { Name = name, ModalCase = modalCase };
    }

    private static FrameDistributedLoadAssignment ParseFrameDistributedLoad(string frameName, string patternName, BatchModelOperation item)
    {
        if (item.Values is { Count: 6 })
        {
            var loadType = (int)Math.Round(item.Values[0]);
            var direction = (int)Math.Round(item.Values[1]);
            var startDist = item.Values[2];
            var endDist = item.Values[3];
            var startVal = item.Values[4];
            var endVal = item.Values[5];
            Finite(startDist, "startDistance");
            Finite(endDist, "endDistance");
            Finite(startVal, "startValue");
            Finite(endVal, "endValue");
            var csys = string.IsNullOrWhiteSpace(item.Type) ? "Global" : item.Type.Trim();
            var rel = item.Flags is not { Count: > 0 } || item.Flags[0];
            var replace = item.Flags is not { Count: > 1 } || item.Flags[1];
            return new FrameDistributedLoadAssignment(frameName, patternName, loadType, direction, startDist, endDist, startVal, endVal, csys, rel, replace);
        }

        if (item.Config.HasValue && item.Config.Value.ValueKind == JsonValueKind.Object)
        {
            var def = DeserializePhase4<FrameDistributedLoadAssignment>(item.Config.Value.GetRawText())
                ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid frame distributed load config.");
            return def with { FrameName = frameName, LoadPattern = patternName };
        }

        throw new EtabsMcpException(
            ErrorCode.InvalidFilter,
            "assign_frame_distributed_load requires values=[loadType, direction, startDist, endDist, startVal, endVal] or config object.");
    }

    private static GlobalPDeltaOptions ParseGlobalPDeltaOptions(BatchModelOperation item)
    {
        if (item.Config.HasValue && item.Config.Value.ValueKind == JsonValueKind.Object)
        {
            return DeserializePhase4<GlobalPDeltaOptions>(item.Config.Value.GetRawText())
                ?? throw new EtabsMcpException(ErrorCode.InvalidFilter, "Invalid P-Delta options config.");
        }

        var method = item.Type?.Trim();
        if (string.IsNullOrWhiteSpace(method))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_pdelta_options requires type=method (e.g. 'None', 'IterativeBasedOnLoads', 'NonIterativeBasedOnMass') or config object.");
        }

        var loads = new List<PDeltaLoadEntry>();
        if (item.Names is { Count: > 0 })
        {
            if (item.Values is null || item.Values.Count != item.Names.Count)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_pdelta_options names and values must have equal length.");
            }

            for (var idx = 0; idx < item.Names.Count; idx++)
            {
                Finite(item.Values[idx], "scaleFactor");
                loads.Add(new PDeltaLoadEntry(Name(item.Names[idx]), item.Values[idx]));
            }
        }

        return new GlobalPDeltaOptions(method, loads);
    }

    private static (int Item, double Value) ParseConcreteOverwrite(BatchModelOperation item)
    {
        var overwriteItem = item.ComboType
            ?? (item.Grid is { Count: >= 1 } ? item.Grid[0] : (int?)null)
            ?? TryGetInt(item.Config, "item");
        var overwriteValue = (item.Values is { Count: >= 1 } ? item.Values[0] : (double?)null)
            ?? TryGetDouble(item.Config, "value");
        if (!overwriteItem.HasValue || overwriteItem.Value <= 0 || !overwriteValue.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_concrete_design_overwrite requires positive integer item (comboType/grid[0]/config.item) and finite value (values[0]/config.value).");
        }

        Finite(overwriteValue.Value, "value");
        return (overwriteItem.Value, overwriteValue.Value);
    }

    private static void NonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{name} must be finite and non-negative.");
        }
    }

    private static bool TryGetProperty(JsonElement? root, out JsonElement value, params string[] names)
    {
        if (root.HasValue && root.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                foreach (var prop in root.Value.EnumerateObject())
                {
                    if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = prop.Value;
                        return true;
                    }
                }
            }
        }

        value = default;
        return false;
    }

    private static bool TryHasString(JsonElement? root, params string[] names) =>
        !string.IsNullOrWhiteSpace(TryGetString(root, names));

    private static string? TryGetString(JsonElement? root, params string[] names) =>
        TryGetProperty(root, out var el, names) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static double? TryGetDouble(JsonElement? root, params string[] names) =>
        TryGetProperty(root, out var el, names) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) ? v : null;

    private static int? TryGetInt(JsonElement? root, params string[] names) =>
        TryGetProperty(root, out var el, names) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var v) ? v : null;

    private static bool? TryGetBool(JsonElement? root, params string[] names) =>
        TryGetProperty(root, out var el, names) && el.ValueKind is JsonValueKind.True or JsonValueKind.False ? el.GetBoolean() : null;

    private static T? DeserializeOptional<T>(JsonElement? root, params string[] names)
    {
        if (!TryGetProperty(root, out var el, names) || el.ValueKind == JsonValueKind.Null)
        {
            return default;
        }

        return DeserializePhase4<T>(el.GetRawText());
    }
}
