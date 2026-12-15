using System.Globalization;
using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway : IEtabsLoadingAnalysisGateway
{
    internal const string Asce722AutoSeismicTableKey = "Load Pattern Definitions - Auto Seismic - ASCE 7-22";
    internal const string UserResponseSpectrumTableKey = "Functions - Response Spectrum - User Defined";
    internal const string Asce716ResponseSpectrumTableKey = "Functions - Response Spectrum - ASCE7-16";
    internal const string Asce722ResponseSpectrumTableKey = "Functions - Response Spectrum - ASCE7-22";
    internal const string ResponseSpectrumLoadCaseTableKey = "Load Case Definitions - Response Spectrum";
    internal const string PDeltaOptionTableKey = "P-Delta Option Definition";

    private static readonly HashSet<string> ValidAsce722PeriodTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Program Calculated",
        "Approximate",
        "User Defined"
    };

    private static readonly HashSet<string> ValidAsce716SiteClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "A", "B", "C", "D", "E", "F"
    };

    private static readonly HashSet<string> ValidAsce722SiteClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "A", "B", "BC", "C", "CD", "D", "DE", "E", "F", "Default"
    };

    private static readonly HashSet<string> ValidResponseSpectrumLoadNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "U1", "U2", "U3", "R1", "R2", "R3"
    };

    private static readonly HashSet<string> ValidModalCombinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "CQC", "SRSS", "ABS", "GMC", "NRC 10 Percent", "Double Sum"
    };

    private static readonly HashSet<string> ValidDirectionalCombinations = new(StringComparer.OrdinalIgnoreCase)
    {
        "SRSS", "ABS", "CQC3"
    };

    private static readonly HashSet<string> ValidStaticLoadTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Load", "Accel"
    };

    private static readonly HashSet<string> ValidPDeltaMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "None",
        "Non-Iterative - Based on Mass",
        "Iterative - Based on Loads"
    };

    // =========================================================================
    // P0-06: Auto-Seismic (ASCE 7-16 Native OAPI & ASCE 7-22 DatabaseTables)
    // =========================================================================

    public Task<AutoSeismicAsce716Definition> ReadAutoSeismicAsce716Async(
        string patternName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(patternName, nameof(patternName));
        return ExecuteModelReadAsync(
            model => ReadAutoSeismicAsce716Core(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<AutoSeismicAsce716Definition> SetAutoSeismicAsce716Async(
        AutoSeismicAsce716Definition definition,
        bool useV1Overload = true,
        CancellationToken cancellationToken = default)
    {
        ValidateAutoSeismicAsce716(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            var nDir = ToDirectionArray(definition.Directions);
            var topZ = definition.UserZRange ? FromCanonicalLength(definition.TopZMeters, length) : 0d;
            var bottomZ = definition.UserZRange ? FromCanonicalLength(definition.BottomZMeters, length) : 0d;

            if (useV1Overload)
            {
                RequireSuccess(
                    "LoadPatterns.AutoSeismic.SetASCE716_1",
                    model.LoadPatterns.AutoSeismic.SetASCE716_1(
                        definition.PatternName,
                        ref nDir,
                        definition.EccentricityRatio,
                        definition.PeriodFlag,
                        definition.CtType,
                        definition.UserPeriodSeconds,
                        definition.UserZRange,
                        topZ,
                        bottomZ,
                        definition.R,
                        definition.Omega0,
                        definition.Cd,
                        definition.ImportanceFactor,
                        definition.Ss,
                        definition.S1,
                        definition.TlSeconds,
                        definition.SiteClass,
                        definition.Fa,
                        definition.Fv));
            }
            else
            {
                RequireSuccess(
                    "LoadPatterns.AutoSeismic.SetASCE716",
                    model.LoadPatterns.AutoSeismic.SetASCE716(
                        definition.PatternName,
                        ref nDir,
                        definition.EccentricityRatio,
                        definition.PeriodFlag,
                        definition.CtType,
                        definition.UserPeriodSeconds,
                        definition.UserZRange,
                        topZ,
                        bottomZ,
                        definition.R,
                        definition.Omega0,
                        definition.Cd,
                        definition.ImportanceFactor,
                        definition.Ss,
                        definition.S1,
                        definition.TlSeconds,
                        definition.SiteClass,
                        definition.Fa,
                        definition.Fv));
            }

            return ReadAutoSeismicAsce716Core(model, definition.PatternName);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AutoSeismicAsce722Definition> ReadAutoSeismicAsce722Async(
        string patternName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(patternName, nameof(patternName));
        return ExecuteModelReadAsync(
            model => ReadAutoSeismicAsce722Core(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<AutoSeismicAsce722Definition> SetAutoSeismicAsce722Async(
        AutoSeismicAsce722Definition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateAutoSeismicAsce722(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var (tableVersion, fieldKeys, existingRows) = ReadEditableTable(model, Asce722AutoSeismicTableKey);
            var updatedRows = UpsertAutoSeismicAsce722Rows(fieldKeys, existingRows, definition);
            ApplyEditableTableRows(model, Asce722AutoSeismicTableKey, tableVersion, fieldKeys, updatedRows);

            var readback = ReadAutoSeismicAsce722Core(model, definition.PatternName);
            if (string.IsNullOrWhiteSpace(readback.CodeName)
                || !readback.CodeName.Contains("7-22", StringComparison.OrdinalIgnoreCase))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"ASCE 7-22 auto-seismic verification failed for pattern '{definition.PatternName}': GetAutoSeismicCode returned '{readback.CodeName ?? "<none>"}'.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // P0-06: Response Spectrum Functions
    // =========================================================================

    public Task<IReadOnlyList<string>> ListResponseSpectrumFunctionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<string>>(model =>
        {
            var count = 0;
            string[] names = [];
            RequireSuccess("Func.GetNameList", model.Func.GetNameList(ref count, ref names, 1));
            return names.Take(count).Select(ModelTextSanitizer.PreserveIdentifier).ToArray();
        }, isFullSnapshot: false, cancellationToken);

    public Task<ResponseSpectrumFunctionCurve> ReadResponseSpectrumFunctionCurveAsync(
        string functionName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(functionName, nameof(functionName));
        return ExecuteModelReadAsync(model =>
        {
            var funcType = 0;
            var addType = 0;
            RequireSuccess("Func.GetTypeOAPI", model.Func.GetTypeOAPI(validatedName, ref funcType, ref addType));

            var count = 0;
            double[] periods = [];
            double[] values = [];
            RequireSuccess("Func.GetValues", model.Func.GetValues(validatedName, ref count, ref periods, ref values));
            if (count < 0 || periods.Length < count || values.Length < count)
            {
                throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Func.GetValues returned non-aligned arrays.");
            }

            var points = Enumerable.Range(0, count)
                .Select(i => new ResponseSpectrumPoint(periods[i], values[i]))
                .ToArray();
            return new ResponseSpectrumFunctionCurve(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                funcType,
                addType,
                points);
        }, isFullSnapshot: false, cancellationToken);
    }

    public Task<UserResponseSpectrumFunctionDefinition> ReadUserResponseSpectrumFunctionAsync(
        string functionName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(functionName, nameof(functionName));
        return ExecuteModelReadAsync(
            model => ReadUserResponseSpectrumFunctionCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<UserResponseSpectrumFunctionDefinition> SetUserResponseSpectrumFunctionAsync(
        UserResponseSpectrumFunctionDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateUserResponseSpectrumFunction(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var (tableVersion, fieldKeys, existingRows) = ReadEditableTable(model, UserResponseSpectrumTableKey);
            var updatedRows = UpsertUserResponseSpectrumRows(fieldKeys, existingRows, definition);
            ApplyEditableTableRows(model, UserResponseSpectrumTableKey, tableVersion, fieldKeys, updatedRows);
            return ReadUserResponseSpectrumFunctionCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<Asce716ResponseSpectrumFunctionDefinition> ReadAsce716ResponseSpectrumFunctionAsync(
        string functionName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(functionName, nameof(functionName));
        return ExecuteModelReadAsync(
            model => ReadAsce716ResponseSpectrumFunctionCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<Asce716ResponseSpectrumFunctionDefinition> SetAsce716ResponseSpectrumFunctionAsync(
        Asce716ResponseSpectrumFunctionDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateAsce716ResponseSpectrumFunction(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var (tableVersion, fieldKeys, existingRows) = ReadEditableTable(model, Asce716ResponseSpectrumTableKey);
            var updatedRows = UpsertAsce716ResponseSpectrumRows(fieldKeys, existingRows, definition);
            ApplyEditableTableRows(model, Asce716ResponseSpectrumTableKey, tableVersion, fieldKeys, updatedRows);
            return ReadAsce716ResponseSpectrumFunctionCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<Asce722ResponseSpectrumFunctionDefinition> ReadAsce722ResponseSpectrumFunctionAsync(
        string functionName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(functionName, nameof(functionName));
        return ExecuteModelReadAsync(
            model => ReadAsce722ResponseSpectrumFunctionCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<Asce722ResponseSpectrumFunctionDefinition> SetAsce722ResponseSpectrumFunctionAsync(
        Asce722ResponseSpectrumFunctionDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateAsce722ResponseSpectrumFunction(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var (tableVersion, fieldKeys, existingRows) = ReadEditableTable(model, Asce722ResponseSpectrumTableKey);
            var updatedRows = UpsertAsce722ResponseSpectrumRows(fieldKeys, existingRows, definition);
            ApplyEditableTableRows(model, Asce722ResponseSpectrumTableKey, tableVersion, fieldKeys, updatedRows);
            return ReadAsce722ResponseSpectrumFunctionCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // P0-06: Response Spectrum Load Cases
    // =========================================================================

    public Task<ResponseSpectrumLoadCaseDefinition> ReadResponseSpectrumLoadCaseAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(
            model => ReadResponseSpectrumLoadCaseCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<ResponseSpectrumLoadCaseDefinition> SetResponseSpectrumLoadCaseAsync(
        ResponseSpectrumLoadCaseDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateResponseSpectrumLoadCase(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            RequireSuccess("LoadCases.ResponseSpectrum.SetCase", model.LoadCases.ResponseSpectrum.SetCase(definition.Name));
            RequireSuccess("LoadCases.ResponseSpectrum.SetModalCase", model.LoadCases.ResponseSpectrum.SetModalCase(definition.Name, definition.ModalCase));

            var loadNames = definition.Loads.Select(l => NormalizeResponseSpectrumLoadName(l.LoadName)).ToArray();
            var funcs = definition.Loads.Select(l => l.FunctionName).ToArray();
            var scaleFactors = definition.Loads
                .Select(l => FromCanonicalResponseSpectrumScaleFactor(l.LoadName, l.ScaleFactor, length))
                .ToArray();
            var csys = definition.Loads.Select(l => l.CoordinateSystem).ToArray();
            var angles = definition.Loads.Select(l => l.AngleDegrees).ToArray();

            RequireSuccess(
                "LoadCases.ResponseSpectrum.SetLoads",
                model.LoadCases.ResponseSpectrum.SetLoads(
                    definition.Name,
                    loadNames.Length,
                    ref loadNames,
                    ref funcs,
                    ref scaleFactors,
                    ref csys,
                    ref angles));

            RequireSuccess(
                "LoadCases.ResponseSpectrum.SetEccentricity",
                model.LoadCases.ResponseSpectrum.SetEccentricity(definition.Name, definition.EccentricityRatio));

            // Apply modal combination, directional combination, rigid response, and damping via DatabaseTables
            // (native OAPI has no SetModalComb, SetDirComb, or SetDampConstant).
            var (tableVersion, fieldKeys, existingRows) = ReadEditableTable(model, ResponseSpectrumLoadCaseTableKey);
            var updatedRows = UpsertResponseSpectrumLoadCaseRows(fieldKeys, existingRows, definition, length);
            ApplyEditableTableRows(model, ResponseSpectrumLoadCaseTableKey, tableVersion, fieldKeys, updatedRows);

            return ReadResponseSpectrumLoadCaseCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // GAP-05: Multi-Pattern Static Linear & Modal Eigen/Ritz + LoadCaseDetails
    // =========================================================================

    public Task<StaticLinearLoadCaseDefinition> ReadStaticLinearLoadCaseAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(
            model => ReadStaticLinearLoadCaseCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<StaticLinearLoadCaseDefinition> SetStaticLinearLoadCaseAsync(
        StaticLinearLoadCaseDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateStaticLinearLoadCase(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("LoadCases.StaticLinear.SetCase", model.LoadCases.StaticLinear.SetCase(definition.Name));

            var loadTypes = definition.Loads.Select(l => NormalizeStaticLoadType(l.LoadType)).ToArray();
            var loadNames = definition.Loads.Select(l => l.LoadName).ToArray();
            var scaleFactors = definition.Loads.Select(l => l.ScaleFactor).ToArray();

            RequireSuccess(
                "LoadCases.StaticLinear.SetLoads",
                model.LoadCases.StaticLinear.SetLoads(
                    definition.Name,
                    loadTypes.Length,
                    ref loadTypes,
                    ref loadNames,
                    ref scaleFactors));

            if (!string.IsNullOrWhiteSpace(definition.InitialCase))
            {
                RequireSuccess(
                    "LoadCases.StaticLinear.SetInitialCase",
                    model.LoadCases.StaticLinear.SetInitialCase(definition.Name, definition.InitialCase));
            }

            return ReadStaticLinearLoadCaseCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<ModalEigenCaseDefinition> ReadModalEigenCaseAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(
            model => ReadModalEigenCaseCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<ModalEigenCaseDefinition> SetModalEigenCaseAsync(
        ModalEigenCaseDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateModalEigenCase(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            if (!IsExistingModalCase(model, definition.Name, expectedSubType: 1))
            {
                RequireSuccess("LoadCases.ModalEigen.SetCase", model.LoadCases.ModalEigen.SetCase(definition.Name));
            }
            RequireSuccess(
                "LoadCases.ModalEigen.SetNumberModes",
                model.LoadCases.ModalEigen.SetNumberModes(definition.Name, definition.MaxModes, definition.MinModes));

            if (definition.ShiftFrequency.HasValue
                || definition.CutoffFrequency.HasValue
                || definition.ConvergenceTolerance.HasValue
                || definition.AllowAutoFrequencyShift.HasValue)
            {
                double currentShift = 0, currentCutoff = 0, currentTol = 1e-9;
                int currentAutoShift = 0;
                _ = model.LoadCases.ModalEigen.GetParameters(
                    definition.Name,
                    ref currentShift,
                    ref currentCutoff,
                    ref currentTol,
                    ref currentAutoShift);

                RequireSuccess(
                    "LoadCases.ModalEigen.SetParameters",
                    model.LoadCases.ModalEigen.SetParameters(
                        definition.Name,
                        definition.ShiftFrequency ?? currentShift,
                        definition.CutoffFrequency ?? currentCutoff,
                        definition.ConvergenceTolerance ?? currentTol,
                        definition.AllowAutoFrequencyShift.HasValue
                            ? (definition.AllowAutoFrequencyShift.Value ? 1 : 0)
                            : currentAutoShift));
            }

            if (definition.Loads is { Count: > 0 })
            {
                var loadTypes = definition.Loads.Select(l => l.LoadType).ToArray();
                var loadNames = definition.Loads.Select(l => l.LoadName).ToArray();
                var targetPar = definition.Loads.Select(l => l.TargetParticipationRatio).ToArray();
                var staticCorrect = definition.Loads.Select(l => l.StaticCorrection).ToArray();

                RequireSuccess(
                    "LoadCases.ModalEigen.SetLoads",
                    model.LoadCases.ModalEigen.SetLoads(
                        definition.Name,
                        loadTypes.Length,
                        ref loadTypes,
                        ref loadNames,
                        ref targetPar,
                        ref staticCorrect));
            }

            return ReadModalEigenCaseCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<ModalRitzCaseDefinition> ReadModalRitzCaseAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(
            model => ReadModalRitzCaseCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<ModalRitzCaseDefinition> SetModalRitzCaseAsync(
        ModalRitzCaseDefinition definition,
        CancellationToken cancellationToken = default)
    {
        ValidateModalRitzCase(definition);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            if (!IsExistingModalCase(model, definition.Name, expectedSubType: 2))
            {
                RequireSuccess("LoadCases.ModalRitz.SetCase", model.LoadCases.ModalRitz.SetCase(definition.Name));
            }
            RequireSuccess(
                "LoadCases.ModalRitz.SetNumberModes",
                model.LoadCases.ModalRitz.SetNumberModes(definition.Name, definition.MaxModes, definition.MinModes));

            if (definition.Loads is { Count: > 0 })
            {
                var loadTypes = definition.Loads.Select(l => l.LoadType).ToArray();
                var loadNames = definition.Loads.Select(l => l.LoadName).ToArray();
                var maxCycles = definition.Loads.Select(l => l.MaxCycles).ToArray();
                var targetPar = definition.Loads.Select(l => l.TargetParticipationRatio).ToArray();

                RequireSuccess(
                    "LoadCases.ModalRitz.SetLoads",
                    model.LoadCases.ModalRitz.SetLoads(
                        definition.Name,
                        loadTypes.Length,
                        ref loadTypes,
                        ref loadNames,
                        ref maxCycles,
                        ref targetPar));
            }

            return ReadModalRitzCaseCore(model, definition.Name);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<LoadCaseDetails> ReadLoadCaseDetailsAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(model =>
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
        }, isFullSnapshot: false, cancellationToken);
    }

    public Task<LoadCaseDeletionResult> DeleteLoadCaseSafeAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        ValidateLoadCaseDeletionCandidate(validatedName);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();

            // 1. Verify load case exists in LoadCases.GetNameList().
            var allCases = ReadAllLoadCaseNamesCore(model);
            if (!allCases.Contains(validatedName, StringComparer.OrdinalIgnoreCase))
            {
                throw new EtabsMcpException(
                    ErrorCode.ObjectNotFound,
                    $"Load case '{validatedName}' does not exist.");
            }

            // 2. Scan all load combinations to prevent dangling references.
            var referencingCombos = FindCombosReferencingLoadCaseCore(model, validatedName);
            if (referencingCombos.Count > 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.NameConflict,
                    $"Cannot delete load case '{validatedName}' because it is referenced by {referencingCombos.Count} load combination(s): [{string.Join(", ", referencingCombos)}]. Remove or update those combinations first.");
            }

            // 3. Delete load case and verify removal.
            RequireSuccess("LoadCases.Delete", model.LoadCases.Delete(validatedName));

            var remainingCases = ReadAllLoadCaseNamesCore(model);
            if (remainingCases.Contains(validatedName, StringComparer.OrdinalIgnoreCase))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"LoadCases.Delete succeeded for '{validatedName}', but the load case still appears in LoadCases.GetNameList().");
            }

            return new LoadCaseDeletionResult(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                Deleted: true,
                ReferencingCombos: [],
                Reason: "Deleted after verifying zero load combination references.");
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    internal static void ValidateLoadCaseDeletionCandidate(string caseName)
    {
        if (string.IsNullOrWhiteSpace(caseName))
        {
            throw new EtabsMcpException(ErrorCode.InvalidIdentifier, "Load case name must not be empty.");
        }

        var trimmed = caseName.Trim();
        if (trimmed.StartsWith('~'))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidIdentifier,
                $"Cannot delete ETABS system auto-generated load case '{trimmed}'.");
        }
    }

    private static string[] ReadAllLoadCaseNamesCore(cSapModel model)
    {
        var count = 0;
        string[] names = [];
        RequireSuccess("LoadCases.GetNameList", model.LoadCases.GetNameList(ref count, ref names));
        return count > 0 ? names.Take(count).ToArray() : [];
    }

    private static List<string> FindCombosReferencingLoadCaseCore(cSapModel model, string caseName)
    {
        var comboCount = 0;
        string[] comboNames = [];
        RequireSuccess("RespCombo.GetNameList", model.RespCombo.GetNameList(ref comboCount, ref comboNames));
        var refs = new List<string>();
        foreach (var comboName in comboNames.Take(comboCount))
        {
            var numItems = 0;
            eCNameType[] cNameTypes = [];
            string[] cNames = [];
            double[] sfs = [];
            RequireSuccess(
                $"RespCombo.GetCaseList({comboName})",
                model.RespCombo.GetCaseList(comboName, ref numItems, ref cNameTypes, ref cNames, ref sfs));

            for (var i = 0; i < numItems; i++)
            {
                if (cNameTypes[i] == eCNameType.LoadCase
                    && string.Equals(cNames[i]?.Trim(), caseName, StringComparison.OrdinalIgnoreCase))
                {
                    refs.Add(ModelTextSanitizer.PreserveIdentifier(comboName));
                    break;
                }
            }
        }

        return refs;
    }

    // =========================================================================
    // GAP-07: Full Load Combination Term Inspection
    // =========================================================================

    public Task<LoadCombinationDetails> ReadLoadCombinationDetailsAsync(
        string comboName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(comboName, nameof(comboName));
        return ExecuteModelReadAsync(
            model => ReadLoadCombinationDetailsCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<IReadOnlyList<LoadCombinationDetails>> ReadAllLoadCombinationDetailsAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<LoadCombinationDetails>>(model =>
        {
            var comboNames = ReadNames(model.RespCombo.GetNameList, "RespCombo.GetNameList");
            return comboNames
                .Select(name => ReadLoadCombinationDetailsCore(model, name))
                .ToArray();
        }, isFullSnapshot: false, cancellationToken);

    // =========================================================================
    // GAP-20: Frame Distributed Line Loads
    // =========================================================================

    public Task<IReadOnlyList<FrameDistributedLoadItem>> ReadFrameDistributedLoadsAsync(
        string frameName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(frameName, nameof(frameName));
        return ExecuteModelReadAsync<IReadOnlyList<FrameDistributedLoadItem>>(
            model => ReadFrameDistributedLoadsCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<IReadOnlyList<FrameDistributedLoadItem>> SetFrameDistributedLoadAsync(
        FrameDistributedLoadAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        ValidateFrameDistributedLoad(assignment);
        return queue.InvokeAsync<IReadOnlyList<FrameDistributedLoadItem>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            var dist1 = assignment.RelativeDistance
                ? assignment.StartDistance
                : FromCanonicalLength(assignment.StartDistance, length);
            var dist2 = assignment.RelativeDistance
                ? assignment.EndDistance
                : FromCanonicalLength(assignment.EndDistance, length);
            var val1 = ConvertFrameDistributedLoadToPresent(assignment.LoadType, assignment.StartValue, force, length);
            var val2 = ConvertFrameDistributedLoadToPresent(assignment.LoadType, assignment.EndValue, force, length);

            RequireSuccess(
                "FrameObj.SetLoadDistributed",
                model.FrameObj.SetLoadDistributed(
                    assignment.FrameName,
                    assignment.LoadPattern,
                    assignment.LoadType,
                    assignment.Direction,
                    dist1,
                    dist2,
                    val1,
                    val2,
                    assignment.CoordinateSystem,
                    assignment.RelativeDistance,
                    assignment.Replace,
                    eItemType.Objects));

            return ReadFrameDistributedLoadsCore(model, assignment.FrameName);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeleteFrameDistributedLoadAsync(
        string frameName,
        string loadPattern,
        CancellationToken cancellationToken = default)
    {
        var validatedFrame = RequireLoadingIdentifier(frameName, nameof(frameName));
        var validatedPattern = RequireLoadingIdentifier(loadPattern, nameof(loadPattern));
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess(
                "FrameObj.DeleteLoadDistributed",
                model.FrameObj.DeleteLoadDistributed(validatedFrame, validatedPattern, eItemType.Objects));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // GAP-22: Global P-Delta & Per-Case Static Nonlinear Geometric Nonlinearity
    // =========================================================================

    public Task<GlobalPDeltaOptions> ReadGlobalPDeltaOptionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(ReadGlobalPDeltaOptionsCore, isFullSnapshot: false, cancellationToken);

    public Task<GlobalPDeltaOptions> SetGlobalPDeltaOptionsAsync(
        GlobalPDeltaOptions options,
        CancellationToken cancellationToken = default)
    {
        ValidateGlobalPDeltaOptions(options);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var (tableVersion, fieldKeys, _) = ReadEditableTable(model, PDeltaOptionTableKey);
            var updatedRows = BuildGlobalPDeltaRows(fieldKeys, options);
            ApplyEditableTableRows(model, PDeltaOptionTableKey, tableVersion, fieldKeys, updatedRows);
            return ReadGlobalPDeltaOptionsCore(model);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<StaticNonlinearGeometricNonlinearity> ReadStaticNonlinearGeometricNonlinearityAsync(
        string caseName,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        return ExecuteModelReadAsync(
            model => ReadStaticNonlinearGeometricNonlinearityCore(model, validatedName),
            isFullSnapshot: false,
            cancellationToken);
    }

    public Task<StaticNonlinearGeometricNonlinearity> SetStaticNonlinearGeometricNonlinearityAsync(
        string caseName,
        int nonlinearGeometryTypeCode,
        CancellationToken cancellationToken = default)
    {
        var validatedName = RequireLoadingIdentifier(caseName, nameof(caseName));
        ValidateNonlinearGeometryTypeCode(nonlinearGeometryTypeCode);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess(
                "LoadCases.StaticNonlinear.SetGeometricNonlinearity",
                model.LoadCases.StaticNonlinear.SetGeometricNonlinearity(validatedName, nonlinearGeometryTypeCode));
            return ReadStaticNonlinearGeometricNonlinearityCore(model, validatedName);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // Core COM Readback Helpers
    // =========================================================================

    private static AutoSeismicAsce716Definition ReadAutoSeismicAsce716Core(cSapModel model, string patternName)
    {
        ReadPresentUnits(model, out _, out var length);
        bool[] nDir = new bool[6];
        double eccen = 0, userT = 0, topZ = 0, bottomZ = 0, r = 0, omega = 0, cd = 0, importance = 0, ss = 0, s1 = 0, tl = 0, fa = 0, fv = 0;
        int periodFlag = 0, ctType = 0, siteClass = 0;
        bool userZ = false;

        RequireSuccess(
            "LoadPatterns.AutoSeismic.GetASCE716",
            model.LoadPatterns.AutoSeismic.GetASCE716(
                patternName,
                ref nDir,
                ref eccen,
                ref periodFlag,
                ref ctType,
                ref userT,
                ref userZ,
                ref topZ,
                ref bottomZ,
                ref r,
                ref omega,
                ref cd,
                ref importance,
                ref ss,
                ref s1,
                ref tl,
                ref siteClass,
                ref fa,
                ref fv));

        var codeName = string.Empty;
        var codeResult = model.LoadPatterns.GetAutoSeismicCode(patternName, ref codeName);

        return new AutoSeismicAsce716Definition(
            ModelTextSanitizer.PreserveIdentifier(patternName),
            MapDirectionsFromArray(nDir),
            eccen,
            periodFlag,
            ctType,
            userT,
            userZ,
            CanonicalLength(topZ, length).Value,
            CanonicalLength(bottomZ, length).Value,
            r,
            omega,
            cd,
            importance,
            ss,
            s1,
            tl,
            siteClass,
            fa,
            fv,
            codeResult == 0 ? Optional(codeName) : null);
    }

    private static AutoSeismicAsce722Definition ReadAutoSeismicAsce722Core(cSapModel model, string patternName)
    {
        var (_, rows) = ReadDisplayTable(model, Asce722AutoSeismicTableKey);
        var codeName = string.Empty;
        var codeResult = model.LoadPatterns.GetAutoSeismicCode(patternName, ref codeName);
        return ParseAutoSeismicAsce722Row(patternName, rows, codeResult == 0 ? Optional(codeName) : null);
    }

    private static UserResponseSpectrumFunctionDefinition ReadUserResponseSpectrumFunctionCore(cSapModel model, string functionName)
    {
        var (_, rows) = ReadDisplayTable(model, UserResponseSpectrumTableKey);
        return ParseUserResponseSpectrumRows(functionName, rows);
    }

    private static Asce716ResponseSpectrumFunctionDefinition ReadAsce716ResponseSpectrumFunctionCore(cSapModel model, string functionName)
    {
        var (_, rows) = ReadDisplayTable(model, Asce716ResponseSpectrumTableKey);
        return ParseAsce716ResponseSpectrumRow(functionName, rows);
    }

    private static Asce722ResponseSpectrumFunctionDefinition ReadAsce722ResponseSpectrumFunctionCore(cSapModel model, string functionName)
    {
        var (_, rows) = ReadDisplayTable(model, Asce722ResponseSpectrumTableKey);
        return ParseAsce722ResponseSpectrumRow(functionName, rows);
    }

    private static ResponseSpectrumLoadCaseDefinition ReadResponseSpectrumLoadCaseCore(cSapModel model, string caseName)
    {
        ReadPresentUnits(model, out _, out var length);

        var modalCase = string.Empty;
        RequireSuccess("LoadCases.ResponseSpectrum.GetModalCase", model.LoadCases.ResponseSpectrum.GetModalCase(caseName, ref modalCase));

        var loadCount = 0;
        string[] loadNames = [], funcs = [], csys = [];
        double[] scaleFactors = [], angles = [];
        RequireSuccess(
            "LoadCases.ResponseSpectrum.GetLoads",
            model.LoadCases.ResponseSpectrum.GetLoads(caseName, ref loadCount, ref loadNames, ref funcs, ref scaleFactors, ref csys, ref angles));

        var eccen = 0d;
        RequireSuccess("LoadCases.ResponseSpectrum.GetEccentricity", model.LoadCases.ResponseSpectrum.GetEccentricity(caseName, ref eccen));

        var damp = 0.05d;
        _ = model.LoadCases.ResponseSpectrum.GetDampConstant(caseName, ref damp);

        int modalCombType = 1, periodicRigidType = 1;
        double f1 = 0, f2 = 0, td = 0;
        var modalCombRet = model.LoadCases.ResponseSpectrum.GetModalComb_1(
            caseName,
            ref modalCombType,
            ref f1,
            ref f2,
            ref periodicRigidType,
            ref td);

        var dirCombType = 1;
        var dirAbsSf = 0d;
        var dirCombRet = model.LoadCases.ResponseSpectrum.GetDirComb(caseName, ref dirCombType, ref dirAbsSf);

        var loads = Enumerable.Range(0, loadCount)
            .Select(i => new ResponseSpectrumLoadEntry(
                ModelTextSanitizer.PreserveIdentifier(loadNames[i]),
                ModelTextSanitizer.PreserveIdentifier(funcs[i]),
                ToCanonicalResponseSpectrumScaleFactor(loadNames[i], scaleFactors[i], length),
                ModelTextSanitizer.PreserveIdentifier(csys[i]),
                angles[i]))
            .ToArray();

        string? rigidResp = null;
        string? designType = null;
        string modalCombName = modalCombRet == 0 ? MapModalCombinationCode(modalCombType) : "CQC";
        string dirCombName = dirCombRet == 0 ? MapDirectionalCombinationCode(dirCombType) : "SRSS";
        double? absSf = dirCombRet == 0 && string.Equals(dirCombName, "ABS", StringComparison.OrdinalIgnoreCase) ? dirAbsSf : null;

        // Enrich with DatabaseTables metadata (RigidResp, DesignType, exact combination tokens) when available.
        // Use GetTableForDisplayArray so read paths never open a DatabaseTables edit session.
        var requestedFields = Array.Empty<string>();
        var tableVersion = 0;
        string[] fieldKeys = [], tableData = [];
        var numRecords = 0;
        if (model.DatabaseTables.GetTableForDisplayArray(
                ResponseSpectrumLoadCaseTableKey,
                ref requestedFields,
                string.Empty,
                ref tableVersion,
                ref fieldKeys,
                ref numRecords,
                ref tableData) == 0
            && fieldKeys is { Length: > 0 }
            && numRecords > 0)
        {
            var rows = ParseTableRows(ResponseSpectrumLoadCaseTableKey, fieldKeys, numRecords, tableData);
            var matchingRow = rows.FirstOrDefault(row =>
                row.TryGetValue("Name", out var rowName)
                && string.Equals(rowName?.Trim(), caseName, StringComparison.OrdinalIgnoreCase));
            if (matchingRow is not null)
            {
                if (TryGetNonEmpty(matchingRow, "ModalCombo", out var tableModalCombo))
                {
                    modalCombName = tableModalCombo;
                }
                if (TryGetNonEmpty(matchingRow, "DirCombo", out var tableDirCombo))
                {
                    dirCombName = tableDirCombo;
                }
                if (TryParseOptionalDouble(matchingRow, "AbsSF", out var tableAbsSf) && tableAbsSf.HasValue)
                {
                    absSf = tableAbsSf;
                }
                if (TryGetNonEmpty(matchingRow, "RigidResp", out var tableRigidResp))
                {
                    rigidResp = ModelTextSanitizer.Sanitize(tableRigidResp);
                }
                if (TryGetNonEmpty(matchingRow, "DesignType", out var tableDesignType))
                {
                    designType = ModelTextSanitizer.Sanitize(tableDesignType);
                }
            }
        }

        return new ResponseSpectrumLoadCaseDefinition(
            ModelTextSanitizer.PreserveIdentifier(caseName),
            ModelTextSanitizer.PreserveIdentifier(modalCase),
            loads,
            eccen,
            damp,
            modalCombName,
            dirCombName,
            absSf,
            rigidResp,
            modalCombRet == 0 && f1 > 0 ? f1 : null,
            modalCombRet == 0 && f2 > 0 ? f2 : null,
            modalCombRet == 0 && td > 0 ? td : null,
            designType);
    }

    private static StaticLinearLoadCaseDefinition ReadStaticLinearLoadCaseCore(cSapModel model, string caseName)
    {
        var count = 0;
        string[] loadTypes = [], loadNames = [];
        double[] scaleFactors = [];
        RequireSuccess(
            "LoadCases.StaticLinear.GetLoads",
            model.LoadCases.StaticLinear.GetLoads(caseName, ref count, ref loadTypes, ref loadNames, ref scaleFactors));

        var initialCase = string.Empty;
        var initialRet = model.LoadCases.StaticLinear.GetInitialCase(caseName, ref initialCase);

        var loads = Enumerable.Range(0, count)
            .Select(i => new StaticLinearLoadEntry(
                ModelTextSanitizer.PreserveIdentifier(loadTypes[i]),
                ModelTextSanitizer.PreserveIdentifier(loadNames[i]),
                scaleFactors[i]))
            .ToArray();

        return new StaticLinearLoadCaseDefinition(
            ModelTextSanitizer.PreserveIdentifier(caseName),
            loads,
            initialRet == 0 ? Optional(initialCase) : null);
    }

    private static ModalEigenCaseDefinition ReadModalEigenCaseCore(cSapModel model, string caseName)
    {
        var maxModes = 0;
        var minModes = 0;
        RequireSuccess(
            "LoadCases.ModalEigen.GetNumberModes",
            model.LoadCases.ModalEigen.GetNumberModes(caseName, ref maxModes, ref minModes));

        double shiftFreq = 0, cutoffFreq = 0, tol = 0;
        int autoShift = 0;
        var paramsRet = model.LoadCases.ModalEigen.GetParameters(caseName, ref shiftFreq, ref cutoffFreq, ref tol, ref autoShift);

        var loadCount = 0;
        string[] loadTypes = [], loadNames = [];
        double[] targetPar = [];
        bool[] staticCorrect = [];
        var loadsRet = model.LoadCases.ModalEigen.GetLoads(caseName, ref loadCount, ref loadTypes, ref loadNames, ref targetPar, ref staticCorrect);

        ModalEigenLoadEntry[]? loads = loadsRet == 0
            ? Enumerable.Range(0, loadCount)
                .Select(i => new ModalEigenLoadEntry(
                    ModelTextSanitizer.PreserveIdentifier(loadTypes[i]),
                    ModelTextSanitizer.PreserveIdentifier(loadNames[i]),
                    targetPar[i],
                    staticCorrect[i]))
                .ToArray()
            : null;

        return new ModalEigenCaseDefinition(
            ModelTextSanitizer.PreserveIdentifier(caseName),
            maxModes,
            minModes,
            paramsRet == 0 ? shiftFreq : null,
            paramsRet == 0 ? cutoffFreq : null,
            paramsRet == 0 ? tol : null,
            paramsRet == 0 ? autoShift != 0 : null,
            loads);
    }

    private static ModalRitzCaseDefinition ReadModalRitzCaseCore(cSapModel model, string caseName)
    {
        var maxModes = 0;
        var minModes = 0;
        RequireSuccess(
            "LoadCases.ModalRitz.GetNumberModes",
            model.LoadCases.ModalRitz.GetNumberModes(caseName, ref maxModes, ref minModes));

        var loadCount = 0;
        string[] loadTypes = [], loadNames = [];
        int[] maxCycles = [];
        double[] targetPar = [];
        var loadsRet = model.LoadCases.ModalRitz.GetLoads(caseName, ref loadCount, ref loadTypes, ref loadNames, ref maxCycles, ref targetPar);

        ModalRitzLoadEntry[]? loads = loadsRet == 0
            ? Enumerable.Range(0, loadCount)
                .Select(i => new ModalRitzLoadEntry(
                    ModelTextSanitizer.PreserveIdentifier(loadTypes[i]),
                    ModelTextSanitizer.PreserveIdentifier(loadNames[i]),
                    maxCycles[i],
                    targetPar[i]))
                .ToArray()
            : null;

        return new ModalRitzCaseDefinition(
            ModelTextSanitizer.PreserveIdentifier(caseName),
            maxModes,
            minModes,
            loads);
    }

    private static LoadCombinationDetails ReadLoadCombinationDetailsCore(cSapModel model, string comboName)
    {
        var comboType = 0;
        RequireSuccess("RespCombo.GetTypeOAPI", model.RespCombo.GetTypeOAPI(comboName, ref comboType));

        var count = 0;
        eCNameType[] cNameTypes = [];
        string[] cNames = [];
        double[] scaleFactors = [];
        RequireSuccess(
            "RespCombo.GetCaseList",
            model.RespCombo.GetCaseList(comboName, ref count, ref cNameTypes, ref cNames, ref scaleFactors));

        return MapLoadCombinationDetails(comboName, comboType, count, cNameTypes, cNames, scaleFactors);
    }

    private static FrameDistributedLoadItem[] ReadFrameDistributedLoadsCore(cSapModel model, string frameName)
    {
        ReadPresentUnits(model, out var force, out var length);
        var count = 0;
        string[] frameNames = [], patterns = [], csys = [];
        int[] loadTypes = [], directions = [];
        double[] rd1 = [], rd2 = [], dist1 = [], dist2 = [], val1 = [], val2 = [];

        RequireSuccess(
            "FrameObj.GetLoadDistributed",
            model.FrameObj.GetLoadDistributed(
                frameName,
                ref count,
                ref frameNames,
                ref patterns,
                ref loadTypes,
                ref csys,
                ref directions,
                ref rd1,
                ref rd2,
                ref dist1,
                ref dist2,
                ref val1,
                ref val2,
                eItemType.Objects));

        return MapFrameDistributedLoads(
            count, force, length, frameNames, patterns, loadTypes, csys, directions, rd1, rd2, dist1, dist2, val1, val2);
    }

    private static GlobalPDeltaOptions ReadGlobalPDeltaOptionsCore(cSapModel model)
    {
        var (_, rows) = ReadDisplayTable(model, PDeltaOptionTableKey);
        return ParseGlobalPDeltaRows(rows);
    }

    private static StaticNonlinearGeometricNonlinearity ReadStaticNonlinearGeometricNonlinearityCore(
        cSapModel model,
        string caseName)
    {
        var nlGeomType = 0;
        RequireSuccess(
            "LoadCases.StaticNonlinear.GetGeometricNonlinearity",
            model.LoadCases.StaticNonlinear.GetGeometricNonlinearity(caseName, ref nlGeomType));

        return new StaticNonlinearGeometricNonlinearity(
            ModelTextSanitizer.PreserveIdentifier(caseName),
            nlGeomType,
            MapNonlinearGeometryTypeName(nlGeomType));
    }

    // =========================================================================
    // DatabaseTables COM Wrapper Helpers
    // =========================================================================

    private static bool IsExistingModalCase(cSapModel model, string caseName, int expectedSubType)
    {
        try
        {
            var caseType = eLoadCaseType.LinearStatic;
            var subType = 0;
            var designType = eLoadPatternType.Other;
            var designTypeOption = 0;
            var auto = 0;
            var rc = model.LoadCases.GetTypeOAPI_1(
                caseName,
                ref caseType,
                ref subType,
                ref designType,
                ref designTypeOption,
                ref auto);
            return rc == 0 && caseType == eLoadCaseType.Modal && subType == expectedSubType;
        }
        catch
        {
            return false;
        }
    }

    private static (string[] FieldKeys, List<Dictionary<string, string>> Rows) ReadDisplayTable(
        cSapModel model,
        string tableKey)
    {
        var requestedFields = Array.Empty<string>();
        var tableVersion = 0;
        string[] fieldKeys = [];
        var numRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForDisplayArray(
            tableKey,
            ref requestedFields,
            string.Empty,
            ref tableVersion,
            ref fieldKeys,
            ref numRecords,
            ref tableData);

        if (rc == 1 && numRecords == 0)
        {
            return (fieldKeys ?? [], []);
        }

        RequireSuccess($"DatabaseTables.GetTableForDisplayArray({tableKey})", rc);
        var rows = ParseTableRows(tableKey, fieldKeys ?? [], numRecords, tableData ?? []);
        return (fieldKeys ?? [], rows);
    }

    private static (int TableVersion, string[] FieldKeys, List<Dictionary<string, string>> Rows) ReadEditableTable(
        cSapModel model,
        string tableKey)
    {
        var tableVersion = 0;
        string[] fieldKeys = [];
        var numRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForEditingArray(
            tableKey,
            string.Empty,
            ref tableVersion,
            ref fieldKeys,
            ref numRecords,
            ref tableData);

        if (rc == 1 && numRecords == 0 && fieldKeys is { Length: > 0 })
        {
            return (tableVersion > 0 ? tableVersion : 1, fieldKeys, []);
        }

        RequireSuccess($"DatabaseTables.GetTableForEditingArray({tableKey})", rc);

        try
        {
            var rows = ParseTableRows(tableKey, fieldKeys, numRecords, tableData);
            return (tableVersion > 0 ? tableVersion : 1, fieldKeys, rows);
        }
        catch
        {
            TryCancelTableEditing(model);
            throw;
        }
    }

    private static void ApplyEditableTableRows(
        cSapModel model,
        string tableKey,
        int tableVersion,
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> rows)
    {
        var flatData = FlattenTableRows(fieldKeys, rows);
        var version = tableVersion;
        var fields = fieldKeys;
        var setRet = model.DatabaseTables.SetTableForEditingArray(tableKey, ref version, ref fields, rows.Count, ref flatData);
        if (setRet != 0)
        {
            TryCancelTableEditing(model);
            RequireSuccess($"DatabaseTables.SetTableForEditingArray({tableKey})", setRet);
        }

        int numFatal = 0, numErrors = 0, numWarns = 0, numInfos = 0;
        var importLog = string.Empty;
        var applyRet = model.DatabaseTables.ApplyEditedTables(
            true,
            ref numFatal,
            ref numErrors,
            ref numWarns,
            ref numInfos,
            ref importLog);

        try
        {
            ValidateApplyEditedTablesResult(tableKey, applyRet, numFatal, numErrors, numWarns, importLog);
        }
        catch
        {
            TryCancelTableEditing(model);
            throw;
        }
    }

    private static void TryCancelTableEditing(cSapModel model)
    {
        try
        {
            _ = model.DatabaseTables.CancelTableEditing();
        }
        catch
        {
            // Best-effort cleanup so failed table edits do not leave pending edit state.
        }
    }

    // =========================================================================
    // Testable Internal Static Helpers — Validation, Mapping, Units & Tables
    // =========================================================================

    internal static double FromCanonicalMomentPerLength(double kilonewtonMetersPerMeter, eForce force, eLength length)
    {
        // (Force * Length) / Length == Force; validate length unit for consistency with CanonicalMomentPerLength.
        _ = FromCanonicalLength(1.0, length);
        return FromCanonicalForce(kilonewtonMetersPerMeter, force);
    }

    internal static double ConvertFrameDistributedLoadToPresent(int loadType, double canonicalValue, eForce force, eLength length) =>
        loadType switch
        {
            1 => FromCanonicalForcePerLength(canonicalValue, force, length),
            2 => FromCanonicalMomentPerLength(canonicalValue, force, length),
            _ => throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Frame distributed load type must be 1 (Force/Length) or 2 (Moment/Length), got {loadType}.")
        };

    internal static double FromCanonicalResponseSpectrumScaleFactor(string loadName, double canonicalScaleFactor, eLength length) =>
        IsTranslationalResponseSpectrumLoad(loadName)
            ? FromCanonicalLength(canonicalScaleFactor, length)
            : canonicalScaleFactor;

    internal static double ToCanonicalResponseSpectrumScaleFactor(string loadName, double presentScaleFactor, eLength length) =>
        IsTranslationalResponseSpectrumLoad(loadName)
            ? CanonicalLength(presentScaleFactor, length).Value
            : presentScaleFactor;

    internal static bool IsTranslationalResponseSpectrumLoad(string loadName) =>
        loadName.Trim().ToUpperInvariant() is "U1" or "U2" or "U3";

    internal static bool[] ToDirectionArray(AutoSeismicDirections directions) =>
        [directions.X, directions.XPlusEcc, directions.XMinusEcc, directions.Y, directions.YPlusEcc, directions.YMinusEcc];

    internal static AutoSeismicDirections MapDirectionsFromArray(bool[]? nDir)
    {
        if (nDir is null || nDir.Length < 6)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Auto-seismic direction array must have 6 elements, got {nDir?.Length ?? 0}.");
        }

        return new AutoSeismicDirections(nDir[0], nDir[1], nDir[2], nDir[3], nDir[4], nDir[5]);
    }

    internal static string MapLoadingCombinationType(int comboTypeCode) => comboTypeCode switch
    {
        0 => "LinearAdd",
        1 => "Envelope",
        2 => "AbsAdd",
        3 => "SRSS",
        4 => "RangeAdd",
        _ => $"Unknown({comboTypeCode})"
    };

    internal static string MapNonlinearGeometryTypeName(int code) => code switch
    {
        0 => "None",
        1 => "PDelta",
        2 => "PDeltaLargeDisplacements",
        _ => $"Unknown({code})"
    };

    internal static string MapModalCombinationCode(int code) => code switch
    {
        1 => "CQC",
        2 => "SRSS",
        3 => "ABS",
        4 => "GMC",
        5 => "NRC 10 Percent",
        6 => "Double Sum",
        _ => $"Unknown({code})"
    };

    internal static string MapDirectionalCombinationCode(int code) => code switch
    {
        1 => "SRSS",
        2 => "ABS",
        3 => "CQC3",
        _ => $"Unknown({code})"
    };

    internal static LoadCombinationDetails MapLoadCombinationDetails(
        string comboName,
        int comboTypeCode,
        int count,
        eCNameType[] cNameTypes,
        string[] cNames,
        double[] scaleFactors)
    {
        if (count < 0 || cNameTypes.Length < count || cNames.Length < count || scaleFactors.Length < count)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, "RespCombo.GetCaseList returned non-aligned arrays.");
        }

        var terms = Enumerable.Range(0, count)
            .Select(i => new LoadCombinationTerm(
                cNameTypes[i].ToString(),
                ModelTextSanitizer.PreserveIdentifier(cNames[i]),
                scaleFactors[i]))
            .ToArray();

        return new LoadCombinationDetails(
            ModelTextSanitizer.PreserveIdentifier(comboName),
            MapLoadingCombinationType(comboTypeCode),
            comboTypeCode,
            terms);
    }

    internal static FrameDistributedLoadItem[] MapFrameDistributedLoads(
        int count,
        eForce force,
        eLength length,
        string[] frameNames,
        string[] patterns,
        int[] loadTypes,
        string[] csys,
        int[] directions,
        double[] rd1,
        double[] rd2,
        double[] dist1,
        double[] dist2,
        double[] val1,
        double[] val2)
    {
        if (count < 0
            || frameNames.Length < count
            || patterns.Length < count
            || loadTypes.Length < count
            || csys.Length < count
            || directions.Length < count
            || rd1.Length < count
            || rd2.Length < count
            || dist1.Length < count
            || dist2.Length < count
            || val1.Length < count
            || val2.Length < count)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, "FrameObj.GetLoadDistributed returned non-aligned arrays.");
        }

        return Enumerable.Range(0, count).Select(i =>
        {
            var isForce = loadTypes[i] == 1;
            var startCanonical = isForce
                ? CanonicalForcePerLength(val1[i], force, length)
                : CanonicalMomentPerLength(val1[i], force, length);
            var endCanonical = isForce
                ? CanonicalForcePerLength(val2[i], force, length)
                : CanonicalMomentPerLength(val2[i], force, length);

            return new FrameDistributedLoadItem(
                ModelTextSanitizer.PreserveIdentifier(frameNames[i]),
                ModelTextSanitizer.PreserveIdentifier(patterns[i]),
                loadTypes[i],
                isForce ? "ForcePerLength" : "MomentPerLength",
                ModelTextSanitizer.PreserveIdentifier(csys[i]),
                directions[i],
                rd1[i],
                rd2[i],
                CanonicalLength(dist1[i], length).Value,
                CanonicalLength(dist2[i], length).Value,
                startCanonical.Value,
                endCanonical.Value,
                startCanonical.Unit);
        }).ToArray();
    }

    internal static List<Dictionary<string, string>> ParseTableRows(
        string tableKey,
        string[]? fieldKeys,
        int numberRecords,
        string[]? tableData)
    {
        if (fieldKeys is null || fieldKeys.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"ETABS table '{tableKey}' returned no field keys.");
        }

        if (numberRecords < 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"ETABS table '{tableKey}' returned negative record count ({numberRecords}).");
        }

        var rows = new List<Dictionary<string, string>>(numberRecords);
        if (numberRecords == 0)
        {
            return rows;
        }

        var expectedLength = numberRecords * fieldKeys.Length;
        if (tableData is null || tableData.Length < expectedLength)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"ETABS table '{tableKey}' data length {tableData?.Length ?? 0} is smaller than expected {expectedLength} ({numberRecords} rows x {fieldKeys.Length} fields).");
        }

        for (var rowIndex = 0; rowIndex < numberRecords; rowIndex++)
        {
            var row = new Dictionary<string, string>(fieldKeys.Length, StringComparer.OrdinalIgnoreCase);
            var offset = rowIndex * fieldKeys.Length;
            for (var colIndex = 0; colIndex < fieldKeys.Length; colIndex++)
            {
                row[fieldKeys[colIndex]] = tableData[offset + colIndex] ?? string.Empty;
            }
            rows.Add(row);
        }

        return rows;
    }

    internal static string[] FlattenTableRows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> rows)
    {
        var result = new string[rows.Count * fieldKeys.Length];
        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex];
            var offset = rowIndex * fieldKeys.Length;
            for (var colIndex = 0; colIndex < fieldKeys.Length; colIndex++)
            {
                result[offset + colIndex] = row.TryGetValue(fieldKeys[colIndex], out var val) ? val ?? string.Empty : string.Empty;
            }
        }
        return result;
    }

    internal static void ValidateApplyEditedTablesResult(
        string tableKey,
        int returnCode,
        int numFatalErrors,
        int numErrorMsgs,
        int numWarnMsgs,
        string? importLog)
    {
        if (returnCode != 0 || numFatalErrors > 0 || numErrorMsgs > 0)
        {
            var sanitizedLog = string.IsNullOrWhiteSpace(importLog)
                ? "No import log returned."
                : ModelTextSanitizer.SanitizeDisplayText(importLog);
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"DatabaseTables.ApplyEditedTables failed for '{tableKey}' (ret={returnCode}, fatal={numFatalErrors}, errors={numErrorMsgs}, warnings={numWarnMsgs}): {sanitizedLog}");
        }
    }

    // -------------------------------------------------------------------------
    // Table Row Builders & Parsers (Pure & Unit-Testable)
    // -------------------------------------------------------------------------

    internal static List<Dictionary<string, string>> UpsertAutoSeismicAsce722Rows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> existingRows,
        AutoSeismicAsce722Definition definition)
    {
        var result = existingRows
            .Where(row => !row.TryGetValue("Name", out var name)
                          || !string.Equals(name?.Trim(), definition.PatternName, StringComparison.OrdinalIgnoreCase))
            .Select(CloneRow)
            .ToList();

        var existingMatch = existingRows.FirstOrDefault(row =>
            row.TryGetValue("Name", out var name)
            && string.Equals(name?.Trim(), definition.PatternName, StringComparison.OrdinalIgnoreCase));
        var newRow = existingMatch is not null ? CloneRow(existingMatch) : CreateEmptyRow(fieldKeys);

        SetFieldIfPresent(newRow, fieldKeys, "Name", definition.PatternName);
        SetFieldIfPresent(newRow, fieldKeys, "IsAuto", "No");
        SetFieldIfPresent(newRow, fieldKeys, "XDir", FormatYesNo(definition.Directions.X));
        SetFieldIfPresent(newRow, fieldKeys, "XDirPlusE", FormatYesNo(definition.Directions.XPlusEcc));
        SetFieldIfPresent(newRow, fieldKeys, "XDirMinusE", FormatYesNo(definition.Directions.XMinusEcc));
        SetFieldIfPresent(newRow, fieldKeys, "YDir", FormatYesNo(definition.Directions.Y));
        SetFieldIfPresent(newRow, fieldKeys, "YDirPlusE", FormatYesNo(definition.Directions.YPlusEcc));
        SetFieldIfPresent(newRow, fieldKeys, "YDirMinusE", FormatYesNo(definition.Directions.YMinusEcc));
        SetFieldIfPresent(newRow, fieldKeys, "EccRatio", FormatDouble(definition.EccentricityRatio));
        if (!string.IsNullOrWhiteSpace(definition.TopStory))
        {
            SetFieldIfPresent(newRow, fieldKeys, "TopStory", definition.TopStory);
        }
        if (!string.IsNullOrWhiteSpace(definition.BottomStory))
        {
            SetFieldIfPresent(newRow, fieldKeys, "BotStory", definition.BottomStory);
        }
        SetFieldIfPresent(newRow, fieldKeys, "PeriodType", definition.PeriodType);
        if (!string.IsNullOrWhiteSpace(definition.CtAndX))
        {
            SetFieldIfPresent(newRow, fieldKeys, "CtAndX", definition.CtAndX);
        }
        if (definition.UserPeriodSeconds.HasValue)
        {
            SetFieldIfPresent(newRow, fieldKeys, "UserT", FormatDouble(definition.UserPeriodSeconds.Value));
        }
        if (!string.IsNullOrWhiteSpace(definition.MethodType)
            && !string.Equals(definition.MethodType.Trim(), "Parameters", StringComparison.OrdinalIgnoreCase))
        {
            SetFieldIfPresent(newRow, fieldKeys, "MethodType", definition.MethodType);
        }
        if (!string.IsNullOrWhiteSpace(definition.ResponseSpectrumFunction))
        {
            SetFieldIfPresent(newRow, fieldKeys, "RSFunc", definition.ResponseSpectrumFunction);
        }
        if (definition.Sds.HasValue)
        {
            SetFieldIfPresent(newRow, fieldKeys, "Sds", FormatDouble(definition.Sds.Value));
        }
        if (definition.Sd1.HasValue)
        {
            SetFieldIfPresent(newRow, fieldKeys, "Sd1", FormatDouble(definition.Sd1.Value));
        }
        if (definition.TlSeconds.HasValue)
        {
            SetFieldIfPresent(newRow, fieldKeys, "TL", FormatDouble(definition.TlSeconds.Value));
        }
        if (!string.IsNullOrWhiteSpace(definition.SiteClass))
        {
            SetFieldIfPresent(newRow, fieldKeys, "SiteClass", definition.SiteClass);
        }
        if (definition.S1.HasValue)
        {
            SetFieldIfPresent(newRow, fieldKeys, "S1", FormatDouble(definition.S1.Value));
        }
        SetFieldIfPresent(newRow, fieldKeys, "R", FormatDouble(definition.R));
        SetFieldIfPresent(newRow, fieldKeys, "I", FormatDouble(definition.ImportanceFactor));
        SetFieldIfPresent(newRow, fieldKeys, "Omega", FormatDouble(definition.Omega0));
        SetFieldIfPresent(newRow, fieldKeys, "Cd", FormatDouble(definition.Cd));

        result.Add(newRow);
        return result;
    }

    internal static AutoSeismicAsce722Definition ParseAutoSeismicAsce722Row(
        string patternName,
        IReadOnlyList<Dictionary<string, string>> rows,
        string? codeName)
    {
        var row = rows.FirstOrDefault(r =>
            r.TryGetValue("Name", out var name)
            && string.Equals(name?.Trim(), patternName, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            throw new EtabsMcpException(
                ErrorCode.ObjectNotFound,
                $"ASCE 7-22 auto-seismic definition for load pattern '{patternName}' was not found in '{Asce722AutoSeismicTableKey}'.");
        }

        var directions = new AutoSeismicDirections(
            ParseYesNo(row, "XDir"),
            ParseYesNo(row, "XDirPlusE"),
            ParseYesNo(row, "XDirMinusE"),
            ParseYesNo(row, "YDir"),
            ParseYesNo(row, "YDirPlusE"),
            ParseYesNo(row, "YDirMinusE"));

        return new AutoSeismicAsce722Definition(
            ModelTextSanitizer.PreserveIdentifier(patternName),
            directions,
            ParseDoubleOrDefault(row, "EccRatio", 0.05),
            GetOptionalField(row, "TopStory"),
            GetOptionalField(row, "BotStory"),
            GetOptionalField(row, "PeriodType") ?? "Program Calculated",
            GetOptionalField(row, "CtAndX"),
            ParseOptionalDouble(row, "UserT"),
            ParseOptionalDouble(row, "Sds"),
            ParseOptionalDouble(row, "Sd1"),
            ParseOptionalDouble(row, "TL"),
            GetOptionalField(row, "SiteClass"),
            ParseOptionalDouble(row, "S1"),
            ParseDoubleOrDefault(row, "R", 1.0),
            ParseDoubleOrDefault(row, "I", 1.0),
            ParseDoubleOrDefault(row, "Omega", 1.0),
            ParseDoubleOrDefault(row, "Cd", 1.0),
            GetOptionalField(row, "MethodType"),
            GetOptionalField(row, "RSFunc"),
            codeName);
    }

    internal static List<Dictionary<string, string>> UpsertUserResponseSpectrumRows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> existingRows,
        UserResponseSpectrumFunctionDefinition definition)
    {
        var result = existingRows
            .Where(row => !row.TryGetValue("Name", out var name)
                          || !string.Equals(name?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase))
            .Select(CloneRow)
            .ToList();

        for (var i = 0; i < definition.Points.Count; i++)
        {
            var point = definition.Points[i];
            var row = CreateEmptyRow(fieldKeys);
            SetFieldIfPresent(row, fieldKeys, "Name", definition.Name);
            SetFieldIfPresent(row, fieldKeys, "Period", FormatDouble(point.PeriodSeconds));
            SetFieldIfPresent(row, fieldKeys, "Value", FormatDouble(point.Value));
            if (i == 0)
            {
                SetFieldIfPresent(row, fieldKeys, "DampRatio", FormatDouble(definition.DampingRatio));
            }
            result.Add(row);
        }

        return result;
    }

    internal static UserResponseSpectrumFunctionDefinition ParseUserResponseSpectrumRows(
        string functionName,
        IReadOnlyList<Dictionary<string, string>> rows)
    {
        var matching = rows
            .Where(r => r.TryGetValue("Name", out var name)
                        && string.Equals(name?.Trim(), functionName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matching.Count == 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ObjectNotFound,
                $"User-defined response spectrum function '{functionName}' was not found in '{UserResponseSpectrumTableKey}'.");
        }

        var dampingRatio = ParseOptionalDouble(matching[0], "DampRatio") ?? 0.05;
        var points = matching
            .Select(r => new ResponseSpectrumPoint(
                ParseRequiredDouble(r, "Period", UserResponseSpectrumTableKey),
                ParseRequiredDouble(r, "Value", UserResponseSpectrumTableKey)))
            .ToArray();

        return new UserResponseSpectrumFunctionDefinition(
            ModelTextSanitizer.PreserveIdentifier(functionName),
            dampingRatio,
            points);
    }

    internal static List<Dictionary<string, string>> UpsertAsce716ResponseSpectrumRows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> existingRows,
        Asce716ResponseSpectrumFunctionDefinition definition)
    {
        var result = existingRows
            .Where(row => !row.TryGetValue("Name", out var name)
                          || !string.Equals(name?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase))
            .Select(CloneRow)
            .ToList();

        var row = CreateEmptyRow(fieldKeys);
        SetFieldIfPresent(row, fieldKeys, "Name", definition.Name);
        SetFieldIfPresent(row, fieldKeys, "Ss", FormatDouble(definition.Ss));
        SetFieldIfPresent(row, fieldKeys, "S1", FormatDouble(definition.S1));
        SetFieldIfPresent(row, fieldKeys, "TL", FormatDouble(definition.TlSeconds));
        SetFieldIfPresent(row, fieldKeys, "SiteClass", definition.SiteClass);
        if (definition.Fa.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "Fa", FormatDouble(definition.Fa.Value));
        }
        if (definition.Fv.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "Fv", FormatDouble(definition.Fv.Value));
        }
        SetFieldIfPresent(row, fieldKeys, "DampRatio", FormatDouble(definition.DampingRatio));

        result.Add(row);
        return result;
    }

    internal static Asce716ResponseSpectrumFunctionDefinition ParseAsce716ResponseSpectrumRow(
        string functionName,
        IReadOnlyList<Dictionary<string, string>> rows)
    {
        var row = rows.FirstOrDefault(r =>
            r.TryGetValue("Name", out var name)
            && string.Equals(name?.Trim(), functionName, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            throw new EtabsMcpException(
                ErrorCode.ObjectNotFound,
                $"ASCE 7-16 response spectrum function '{functionName}' was not found in '{Asce716ResponseSpectrumTableKey}'.");
        }

        return new Asce716ResponseSpectrumFunctionDefinition(
            ModelTextSanitizer.PreserveIdentifier(functionName),
            ParseRequiredDouble(row, "Ss", Asce716ResponseSpectrumTableKey),
            ParseRequiredDouble(row, "S1", Asce716ResponseSpectrumTableKey),
            ParseRequiredDouble(row, "TL", Asce716ResponseSpectrumTableKey),
            GetOptionalField(row, "SiteClass") ?? "D",
            ParseOptionalDouble(row, "Fa"),
            ParseOptionalDouble(row, "Fv"),
            ParseDoubleOrDefault(row, "DampRatio", 0.05));
    }

    internal static List<Dictionary<string, string>> UpsertAsce722ResponseSpectrumRows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> existingRows,
        Asce722ResponseSpectrumFunctionDefinition definition)
    {
        var result = existingRows
            .Where(row => !row.TryGetValue("Name", out var name)
                          || !string.Equals(name?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase))
            .Select(CloneRow)
            .ToList();

        var row = CreateEmptyRow(fieldKeys);
        SetFieldIfPresent(row, fieldKeys, "Name", definition.Name);
        if (!string.IsNullOrWhiteSpace(definition.Direction))
        {
            SetFieldIfPresent(row, fieldKeys, "Direction", definition.Direction);
        }
        if (!string.IsNullOrWhiteSpace(definition.SpectrumType))
        {
            SetFieldIfPresent(row, fieldKeys, "Type", definition.SpectrumType);
        }
        if (definition.Sds.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "SDS", FormatDouble(definition.Sds.Value));
        }
        if (definition.Sd1.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "SD1", FormatDouble(definition.Sd1.Value));
        }
        if (definition.Sms.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "SMS", FormatDouble(definition.Sms.Value));
        }
        if (definition.Sm1.HasValue)
        {
            SetFieldIfPresent(row, fieldKeys, "SM1", FormatDouble(definition.Sm1.Value));
        }
        SetFieldIfPresent(row, fieldKeys, "TL", FormatDouble(definition.TlSeconds));
        SetFieldIfPresent(row, fieldKeys, "SiteClass", definition.SiteClass);
        SetFieldIfPresent(row, fieldKeys, "DampRatio", FormatDouble(definition.DampingRatio));

        result.Add(row);
        return result;
    }

    internal static Asce722ResponseSpectrumFunctionDefinition ParseAsce722ResponseSpectrumRow(
        string functionName,
        IReadOnlyList<Dictionary<string, string>> rows)
    {
        var row = rows.FirstOrDefault(r =>
            r.TryGetValue("Name", out var name)
            && string.Equals(name?.Trim(), functionName, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            throw new EtabsMcpException(
                ErrorCode.ObjectNotFound,
                $"ASCE 7-22 response spectrum function '{functionName}' was not found in '{Asce722ResponseSpectrumTableKey}'.");
        }

        return new Asce722ResponseSpectrumFunctionDefinition(
            ModelTextSanitizer.PreserveIdentifier(functionName),
            ParseOptionalDouble(row, "SDS"),
            ParseOptionalDouble(row, "SD1"),
            ParseOptionalDouble(row, "SMS"),
            ParseOptionalDouble(row, "SM1"),
            ParseRequiredDouble(row, "TL", Asce722ResponseSpectrumTableKey),
            GetOptionalField(row, "SiteClass") ?? "Default",
            ParseDoubleOrDefault(row, "DampRatio", 0.05),
            GetOptionalField(row, "Direction"),
            GetOptionalField(row, "Type"));
    }

    internal static List<Dictionary<string, string>> UpsertResponseSpectrumLoadCaseRows(
        string[] fieldKeys,
        IReadOnlyList<Dictionary<string, string>> existingRows,
        ResponseSpectrumLoadCaseDefinition definition,
        eLength length)
    {
        var result = existingRows
            .Where(row => !row.TryGetValue("Name", out var name)
                          || !string.Equals(name?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase))
            .Select(CloneRow)
            .ToList();

        var existingForCase = existingRows
            .Where(row => row.TryGetValue("Name", out var name)
                          && string.Equals(name?.Trim(), definition.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        for (var i = 0; i < definition.Loads.Count; i++)
        {
            var load = definition.Loads[i];
            var row = i < existingForCase.Count ? CloneRow(existingForCase[i]) : CreateEmptyRow(fieldKeys);
            var normalizedLoadName = NormalizeResponseSpectrumLoadName(load.LoadName);
            var presentSf = FromCanonicalResponseSpectrumScaleFactor(normalizedLoadName, load.ScaleFactor, length);

            SetFieldIfPresent(row, fieldKeys, "Name", definition.Name);
            SetFieldIfPresent(row, fieldKeys, "LoadName", normalizedLoadName);
            SetFieldIfPresent(row, fieldKeys, "Function", load.FunctionName);
            if (IsTranslationalResponseSpectrumLoad(normalizedLoadName))
            {
                SetFieldIfPresent(row, fieldKeys, "TransAccSF", FormatDouble(presentSf));
            }
            else
            {
                SetFieldIfPresent(row, fieldKeys, "RotAccSF", FormatDouble(presentSf));
            }
            SetFieldIfPresent(row, fieldKeys, "Angle", FormatDouble(load.AngleDegrees));

            if (i == 0)
            {
                SetFieldIfPresent(row, fieldKeys, "ModalCase", definition.ModalCase);
                SetFieldIfPresent(row, fieldKeys, "ModalCombo", definition.ModalCombination);
                SetFieldIfPresent(row, fieldKeys, "DirCombo", definition.DirectionalCombination);
                SetFieldIfPresent(row, fieldKeys, "EccenRatio", FormatDouble(definition.EccentricityRatio));
                SetFieldIfPresent(row, fieldKeys, "DampRatio", FormatDouble(definition.DampingRatio));
                SetFieldIfPresent(row, fieldKeys, "ConstDamp", FormatDouble(definition.DampingRatio));
                if (definition.AbsScaleFactor.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "AbsSF", FormatDouble(definition.AbsScaleFactor.Value));
                }
                if (!string.IsNullOrWhiteSpace(definition.RigidResponseType))
                {
                    SetFieldIfPresent(row, fieldKeys, "RigidResp", definition.RigidResponseType);
                }
                if (definition.F1.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "f1", FormatDouble(definition.F1.Value));
                }
                if (definition.F2.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "f2", FormatDouble(definition.F2.Value));
                }
                if (definition.Td.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "td", FormatDouble(definition.Td.Value));
                }
                if (!string.IsNullOrWhiteSpace(definition.DesignType))
                {
                    SetFieldIfPresent(row, fieldKeys, "DesignType", definition.DesignType);
                }
            }

            result.Add(row);
        }

        return result;
    }

    internal static List<Dictionary<string, string>> BuildGlobalPDeltaRows(
        string[] fieldKeys,
        GlobalPDeltaOptions options)
    {
        var rows = new List<Dictionary<string, string>>();
        if (string.Equals(options.Method, "Iterative - Based on Loads", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < options.Loads.Count; i++)
            {
                var entry = options.Loads[i];
                var row = CreateEmptyRow(fieldKeys);
                SetFieldIfPresent(row, fieldKeys, "AutoMethod", options.Method);
                SetFieldIfPresent(row, fieldKeys, "LoadPattern", entry.LoadPattern);
                SetFieldIfPresent(row, fieldKeys, "ScaleFactor", FormatDouble(entry.ScaleFactor));
                if (i == 0 && options.RelativeConvergenceTolerance.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "RelConTol", FormatDouble(options.RelativeConvergenceTolerance.Value));
                }
                if (i == 0 && options.MaxIterations.HasValue)
                {
                    SetFieldIfPresent(row, fieldKeys, "MaxIter", options.MaxIterations.Value.ToString(CultureInfo.InvariantCulture));
                }
                rows.Add(row);
            }
        }
        else
        {
            var row = CreateEmptyRow(fieldKeys);
            SetFieldIfPresent(row, fieldKeys, "AutoMethod", options.Method);
            if (options.RelativeConvergenceTolerance.HasValue)
            {
                SetFieldIfPresent(row, fieldKeys, "RelConTol", FormatDouble(options.RelativeConvergenceTolerance.Value));
            }
            if (options.MaxIterations.HasValue)
            {
                SetFieldIfPresent(row, fieldKeys, "MaxIter", options.MaxIterations.Value.ToString(CultureInfo.InvariantCulture));
            }
            rows.Add(row);
        }

        return rows;
    }

    internal static GlobalPDeltaOptions ParseGlobalPDeltaRows(IReadOnlyList<Dictionary<string, string>> rows)
    {
        if (rows.Count == 0)
        {
            return new GlobalPDeltaOptions("None", []);
        }

        var method = GetOptionalField(rows[0], "AutoMethod") ?? "None";
        double? relConTol = null;
        int? maxIterations = null;
        var loads = new List<PDeltaLoadEntry>();

        foreach (var row in rows)
        {
            if (!relConTol.HasValue)
            {
                relConTol = ParseOptionalDouble(row, "RelConTol");
            }

            if (!maxIterations.HasValue && TryGetNonEmpty(row, "MaxIter", out var maxIterRaw)
                && int.TryParse(maxIterRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedMaxIter))
            {
                maxIterations = parsedMaxIter;
            }

            if (TryGetNonEmpty(row, "LoadPattern", out var pattern))
            {
                var scaleFactor = ParseDoubleOrDefault(row, "ScaleFactor", 1.0);
                loads.Add(new PDeltaLoadEntry(ModelTextSanitizer.PreserveIdentifier(pattern), scaleFactor));
            }
        }

        return new GlobalPDeltaOptions(method, loads, relConTol, maxIterations);
    }

    // -------------------------------------------------------------------------
    // Strict Input Validation Helpers (Pure & Unit-Testable)
    // -------------------------------------------------------------------------

    internal static void ValidateAutoSeismicAsce716(AutoSeismicAsce716Definition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.PatternName, nameof(definition.PatternName));
        ValidateAutoSeismicDirections(definition.Directions);
        RequireRange(definition.EccentricityRatio, 0.0, 1.0, nameof(definition.EccentricityRatio));
        if (definition.PeriodFlag is < 1 or > 3)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"PeriodFlag must be 1 (Approximate), 2 (Program Calculated), or 3 (User Defined), got {definition.PeriodFlag}.");
        }
        if (definition.PeriodFlag == 3)
        {
            RequirePositive(definition.UserPeriodSeconds, nameof(definition.UserPeriodSeconds));
        }
        else
        {
            RequireNonNegative(definition.UserPeriodSeconds, nameof(definition.UserPeriodSeconds));
        }

        if (definition.UserZRange)
        {
            RequireFinite(definition.TopZMeters, nameof(definition.TopZMeters));
            RequireFinite(definition.BottomZMeters, nameof(definition.BottomZMeters));
            if (definition.TopZMeters <= definition.BottomZMeters)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "TopZMeters must be strictly greater than BottomZMeters when UserZRange is enabled.");
            }
        }

        RequirePositive(definition.R, nameof(definition.R));
        RequirePositive(definition.Omega0, nameof(definition.Omega0));
        RequirePositive(definition.Cd, nameof(definition.Cd));
        RequirePositive(definition.ImportanceFactor, nameof(definition.ImportanceFactor));
        RequireNonNegative(definition.Ss, nameof(definition.Ss));
        RequireNonNegative(definition.S1, nameof(definition.S1));
        RequirePositive(definition.TlSeconds, nameof(definition.TlSeconds));
        if (definition.SiteClass is < 1 or > 6)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"SiteClass must be between 1 (A) and 6 (F), got {definition.SiteClass}.");
        }
        RequirePositive(definition.Fa, nameof(definition.Fa));
        RequirePositive(definition.Fv, nameof(definition.Fv));
    }

    internal static void ValidateAutoSeismicAsce722(AutoSeismicAsce722Definition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.PatternName, nameof(definition.PatternName));
        ValidateAutoSeismicDirections(definition.Directions);
        RequireRange(definition.EccentricityRatio, 0.0, 1.0, nameof(definition.EccentricityRatio));

        if (!ValidAsce722PeriodTypes.Contains(definition.PeriodType))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported ASCE 7-22 PeriodType '{definition.PeriodType}'. Expected 'Program Calculated', 'Approximate', or 'User Defined'.");
        }

        if (string.Equals(definition.PeriodType, "User Defined", StringComparison.OrdinalIgnoreCase))
        {
            if (!definition.UserPeriodSeconds.HasValue)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "UserPeriodSeconds is required when PeriodType is 'User Defined'.");
            }
            RequirePositive(definition.UserPeriodSeconds.Value, nameof(definition.UserPeriodSeconds));
        }
        else if (definition.UserPeriodSeconds.HasValue)
        {
            RequireNonNegative(definition.UserPeriodSeconds.Value, nameof(definition.UserPeriodSeconds));
        }

        if (definition.Sds.HasValue) RequireNonNegative(definition.Sds.Value, nameof(definition.Sds));
        if (definition.Sd1.HasValue) RequireNonNegative(definition.Sd1.Value, nameof(definition.Sd1));
        if (definition.S1.HasValue) RequireNonNegative(definition.S1.Value, nameof(definition.S1));
        if (definition.TlSeconds.HasValue) RequirePositive(definition.TlSeconds.Value, nameof(definition.TlSeconds));
        if (!string.IsNullOrWhiteSpace(definition.SiteClass) && !ValidAsce722SiteClasses.Contains(definition.SiteClass))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported ASCE 7-22 SiteClass '{definition.SiteClass}'.");
        }

        RequirePositive(definition.R, nameof(definition.R));
        RequirePositive(definition.ImportanceFactor, nameof(definition.ImportanceFactor));
        RequirePositive(definition.Omega0, nameof(definition.Omega0));
        RequirePositive(definition.Cd, nameof(definition.Cd));
    }

    internal static void ValidateUserResponseSpectrumFunction(UserResponseSpectrumFunctionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        RequireOpenUnitInterval(definition.DampingRatio, nameof(definition.DampingRatio));
        if (definition.Points is null || definition.Points.Count < 2)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "User-defined response spectrum function requires at least 2 (Period, Value) points.");
        }

        for (var i = 0; i < definition.Points.Count; i++)
        {
            var point = definition.Points[i];
            RequireNonNegative(point.PeriodSeconds, $"Points[{i}].PeriodSeconds");
            RequireNonNegative(point.Value, $"Points[{i}].Value");
            if (i > 0 && point.PeriodSeconds <= definition.Points[i - 1].PeriodSeconds)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Response spectrum periods must be strictly increasing (index {i}: {point.PeriodSeconds} <= {definition.Points[i - 1].PeriodSeconds}).");
            }
        }
    }

    internal static void ValidateAsce716ResponseSpectrumFunction(Asce716ResponseSpectrumFunctionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        RequireNonNegative(definition.Ss, nameof(definition.Ss));
        RequireNonNegative(definition.S1, nameof(definition.S1));
        RequirePositive(definition.TlSeconds, nameof(definition.TlSeconds));
        if (!ValidAsce716SiteClasses.Contains(definition.SiteClass))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported ASCE 7-16 SiteClass '{definition.SiteClass}'. Expected A, B, C, D, E, or F.");
        }
        if (definition.Fa.HasValue) RequirePositive(definition.Fa.Value, nameof(definition.Fa));
        if (definition.Fv.HasValue) RequirePositive(definition.Fv.Value, nameof(definition.Fv));
        RequireOpenUnitInterval(definition.DampingRatio, nameof(definition.DampingRatio));
    }

    internal static void ValidateAsce722ResponseSpectrumFunction(Asce722ResponseSpectrumFunctionDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        RequirePositive(definition.TlSeconds, nameof(definition.TlSeconds));
        if (!ValidAsce722SiteClasses.Contains(definition.SiteClass))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported ASCE 7-22 SiteClass '{definition.SiteClass}'.");
        }
        if (!definition.Sds.HasValue && !definition.Sd1.HasValue && !definition.Sms.HasValue && !definition.Sm1.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "ASCE 7-22 response spectrum function requires at least one spectral acceleration parameter (SDS/SD1 or SMS/SM1).");
        }
        if (definition.Sds.HasValue) RequireNonNegative(definition.Sds.Value, nameof(definition.Sds));
        if (definition.Sd1.HasValue) RequireNonNegative(definition.Sd1.Value, nameof(definition.Sd1));
        if (definition.Sms.HasValue) RequireNonNegative(definition.Sms.Value, nameof(definition.Sms));
        if (definition.Sm1.HasValue) RequireNonNegative(definition.Sm1.Value, nameof(definition.Sm1));
        RequireOpenUnitInterval(definition.DampingRatio, nameof(definition.DampingRatio));
    }

    internal static void ValidateResponseSpectrumLoadCase(ResponseSpectrumLoadCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        _ = RequireLoadingIdentifier(definition.ModalCase, nameof(definition.ModalCase));
        if (definition.Loads is null || definition.Loads.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Response spectrum load case requires at least one directional load entry.");
        }

        for (var i = 0; i < definition.Loads.Count; i++)
        {
            var load = definition.Loads[i];
            if (!ValidResponseSpectrumLoadNames.Contains(load.LoadName))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported response spectrum load direction '{load.LoadName}'. Expected U1, U2, U3, R1, R2, or R3.");
            }
            _ = RequireLoadingIdentifier(load.FunctionName, $"Loads[{i}].FunctionName");
            RequireFinite(load.ScaleFactor, $"Loads[{i}].ScaleFactor");
            if (load.ScaleFactor == 0d)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Loads[{i}].ScaleFactor must be non-zero.");
            }
            _ = RequireLoadingIdentifier(load.CoordinateSystem, $"Loads[{i}].CoordinateSystem");
            RequireFinite(load.AngleDegrees, $"Loads[{i}].AngleDegrees");
        }

        RequireRange(definition.EccentricityRatio, 0.0, 1.0, nameof(definition.EccentricityRatio));
        RequireOpenUnitInterval(definition.DampingRatio, nameof(definition.DampingRatio));
        if (!ValidModalCombinations.Contains(definition.ModalCombination))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported modal combination '{definition.ModalCombination}'.");
        }
        if (!ValidDirectionalCombinations.Contains(definition.DirectionalCombination))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported directional combination '{definition.DirectionalCombination}'.");
        }
        if (definition.AbsScaleFactor.HasValue) RequireNonNegative(definition.AbsScaleFactor.Value, nameof(definition.AbsScaleFactor));
        if (definition.F1.HasValue) RequireNonNegative(definition.F1.Value, nameof(definition.F1));
        if (definition.F2.HasValue) RequireNonNegative(definition.F2.Value, nameof(definition.F2));
        if (definition.Td.HasValue) RequireNonNegative(definition.Td.Value, nameof(definition.Td));
    }

    internal static void ValidateStaticLinearLoadCase(StaticLinearLoadCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        if (definition.Loads is null || definition.Loads.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Static linear load case requires at least one load entry.");
        }

        for (var i = 0; i < definition.Loads.Count; i++)
        {
            var load = definition.Loads[i];
            if (!ValidStaticLoadTypes.Contains(load.LoadType))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported static linear load type '{load.LoadType}'. Expected 'Load' or 'Accel'.");
            }
            _ = RequireLoadingIdentifier(load.LoadName, $"Loads[{i}].LoadName");
            RequireFinite(load.ScaleFactor, $"Loads[{i}].ScaleFactor");
        }
    }

    internal static void ValidateModalEigenCase(ModalEigenCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        if (definition.MinModes < 1)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"MinModes must be >= 1, got {definition.MinModes}.");
        }
        if (definition.MaxModes < definition.MinModes)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"MaxModes ({definition.MaxModes}) must be >= MinModes ({definition.MinModes}).");
        }
        if (definition.ShiftFrequency.HasValue) RequireNonNegative(definition.ShiftFrequency.Value, nameof(definition.ShiftFrequency));
        if (definition.CutoffFrequency.HasValue) RequireNonNegative(definition.CutoffFrequency.Value, nameof(definition.CutoffFrequency));
        if (definition.ConvergenceTolerance.HasValue) RequirePositive(definition.ConvergenceTolerance.Value, nameof(definition.ConvergenceTolerance));
        if (definition.Loads is not null)
        {
            for (var i = 0; i < definition.Loads.Count; i++)
            {
                _ = RequireLoadingIdentifier(definition.Loads[i].LoadType, $"Loads[{i}].LoadType");
                _ = RequireLoadingIdentifier(definition.Loads[i].LoadName, $"Loads[{i}].LoadName");
                RequireRange(definition.Loads[i].TargetParticipationRatio, 0.0, 100.0, $"Loads[{i}].TargetParticipationRatio");
            }
        }
    }

    internal static void ValidateModalRitzCase(ModalRitzCaseDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _ = RequireLoadingIdentifier(definition.Name, nameof(definition.Name));
        if (definition.MinModes < 1)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"MinModes must be >= 1, got {definition.MinModes}.");
        }
        if (definition.MaxModes < definition.MinModes)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"MaxModes ({definition.MaxModes}) must be >= MinModes ({definition.MinModes}).");
        }
        if (definition.Loads is not null)
        {
            for (var i = 0; i < definition.Loads.Count; i++)
            {
                _ = RequireLoadingIdentifier(definition.Loads[i].LoadType, $"Loads[{i}].LoadType");
                _ = RequireLoadingIdentifier(definition.Loads[i].LoadName, $"Loads[{i}].LoadName");
                if (definition.Loads[i].MaxCycles < 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Loads[{i}].MaxCycles must be >= 0, got {definition.Loads[i].MaxCycles}.");
                }
                RequireRange(definition.Loads[i].TargetParticipationRatio, 0.0, 100.0, $"Loads[{i}].TargetParticipationRatio");
            }
        }
    }

    internal static void ValidateFrameDistributedLoad(FrameDistributedLoadAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        _ = RequireLoadingIdentifier(assignment.FrameName, nameof(assignment.FrameName));
        _ = RequireLoadingIdentifier(assignment.LoadPattern, nameof(assignment.LoadPattern));
        _ = RequireLoadingIdentifier(assignment.CoordinateSystem, nameof(assignment.CoordinateSystem));
        if (assignment.LoadType is not (1 or 2))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"LoadType must be 1 (Force/Length) or 2 (Moment/Length), got {assignment.LoadType}.");
        }
        if (assignment.Direction is < 1 or > 11)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Direction must be between 1 and 11, got {assignment.Direction}.");
        }

        RequireFinite(assignment.StartDistance, nameof(assignment.StartDistance));
        RequireFinite(assignment.EndDistance, nameof(assignment.EndDistance));
        if (assignment.RelativeDistance)
        {
            RequireRange(assignment.StartDistance, 0.0, 1.0, nameof(assignment.StartDistance));
            RequireRange(assignment.EndDistance, 0.0, 1.0, nameof(assignment.EndDistance));
        }
        else
        {
            RequireNonNegative(assignment.StartDistance, nameof(assignment.StartDistance));
        }

        if (assignment.EndDistance <= assignment.StartDistance)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"EndDistance ({assignment.EndDistance}) must be strictly greater than StartDistance ({assignment.StartDistance}).");
        }

        RequireFinite(assignment.StartValue, nameof(assignment.StartValue));
        RequireFinite(assignment.EndValue, nameof(assignment.EndValue));
    }

    internal static void ValidateGlobalPDeltaOptions(GlobalPDeltaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!ValidPDeltaMethods.Contains(options.Method))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Unsupported global P-Delta method '{options.Method}'. Expected 'None', 'Non-Iterative - Based on Mass', or 'Iterative - Based on Loads'.");
        }

        if (string.Equals(options.Method, "Iterative - Based on Loads", StringComparison.OrdinalIgnoreCase))
        {
            if (options.Loads is null || options.Loads.Count == 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "Iterative load-based P-Delta requires at least one (LoadPattern, ScaleFactor) entry.");
            }
            for (var i = 0; i < options.Loads.Count; i++)
            {
                _ = RequireLoadingIdentifier(options.Loads[i].LoadPattern, $"Loads[{i}].LoadPattern");
                RequireFinite(options.Loads[i].ScaleFactor, $"Loads[{i}].ScaleFactor");
            }
        }

        if (options.RelativeConvergenceTolerance.HasValue)
        {
            RequirePositive(options.RelativeConvergenceTolerance.Value, nameof(options.RelativeConvergenceTolerance));
        }
        if (options.MaxIterations.HasValue && options.MaxIterations.Value < 1)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"MaxIterations must be >= 1, got {options.MaxIterations.Value}.");
        }
    }

    internal static void ValidateNonlinearGeometryTypeCode(int code)
    {
        if (code is not (0 or 1 or 2))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"StaticNonlinear geometric nonlinearity code must be 0 (None), 1 (P-Delta), or 2 (P-Delta + Large Displacements), got {code}.");
        }
    }

    private static void ValidateAutoSeismicDirections(AutoSeismicDirections directions)
    {
        ArgumentNullException.ThrowIfNull(directions);
        if (!directions.X && !directions.XPlusEcc && !directions.XMinusEcc
            && !directions.Y && !directions.YPlusEcc && !directions.YMinusEcc)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "At least one auto-seismic direction flag must be true.");
        }
    }

    private static string RequireLoadingIdentifier(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidIdentifier, $"Identifier '{parameterName}' cannot be null or whitespace.");
        }
        return value.Trim();
    }

    private static void RequireFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{parameterName}' must be a finite number.");
        }
    }

    private static void RequirePositive(double value, string parameterName)
    {
        RequireFinite(value, parameterName);
        if (value <= 0d)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{parameterName}' must be strictly positive, got {value}.");
        }
    }

    private static void RequireNonNegative(double value, string parameterName)
    {
        RequireFinite(value, parameterName);
        if (value < 0d)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{parameterName}' must be non-negative, got {value}.");
        }
    }

    private static void RequireRange(double value, double min, double max, string parameterName)
    {
        RequireFinite(value, parameterName);
        if (value < min || value > max)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{parameterName}' must be within [{min}, {max}], got {value}.");
        }
    }

    private static void RequireOpenUnitInterval(double value, string parameterName)
    {
        RequireFinite(value, parameterName);
        if (value <= 0d || value >= 1d)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{parameterName}' must be strictly between 0 and 1, got {value}.");
        }
    }

    private static string NormalizeResponseSpectrumLoadName(string loadName) =>
        loadName.Trim().ToUpperInvariant();

    private static string NormalizeStaticLoadType(string loadType) =>
        string.Equals(loadType.Trim(), "Accel", StringComparison.OrdinalIgnoreCase) ? "Accel" : "Load";

    private static Dictionary<string, string> CreateEmptyRow(string[] fieldKeys)
    {
        var row = new Dictionary<string, string>(fieldKeys.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var key in fieldKeys)
        {
            row[key] = string.Empty;
        }
        return row;
    }

    private static Dictionary<string, string> CloneRow(Dictionary<string, string> source) =>
        new(source, StringComparer.OrdinalIgnoreCase);

    private static void SetFieldIfPresent(Dictionary<string, string> row, string[] fieldKeys, string fieldKey, string value)
    {
        if (fieldKeys.Contains(fieldKey, StringComparer.OrdinalIgnoreCase))
        {
            row[fieldKey] = value;
        }
    }

    private static string FormatDouble(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool ParseYesNo(Dictionary<string, string> row, string key) =>
        row.TryGetValue(key, out var raw)
        && (string.Equals(raw?.Trim(), "Yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw?.Trim(), "True", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw?.Trim(), "1", StringComparison.OrdinalIgnoreCase));

    private static bool TryGetNonEmpty(Dictionary<string, string> row, string key, out string value)
    {
        if (row.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            value = raw.Trim();
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static string? GetOptionalField(Dictionary<string, string> row, string key) =>
        TryGetNonEmpty(row, key, out var val) ? ModelTextSanitizer.Sanitize(val) : null;

    private static double? ParseOptionalDouble(Dictionary<string, string> row, string key) =>
        TryParseOptionalDouble(row, key, out var value) ? value : null;

    private static bool TryParseOptionalDouble(Dictionary<string, string> row, string key, out double? value)
    {
        if (!TryGetNonEmpty(row, key, out var raw))
        {
            value = null;
            return false;
        }

        if (double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static double ParseDoubleOrDefault(Dictionary<string, string> row, string key, double defaultValue) =>
        ParseOptionalDouble(row, key) ?? defaultValue;

    private static double ParseRequiredDouble(Dictionary<string, string> row, string key, string tableKey)
    {
        var value = ParseOptionalDouble(row, key);
        if (!value.HasValue)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"ETABS table '{tableKey}' is missing a valid numeric value for required field '{key}'.");
        }
        return value.Value;
    }
}
