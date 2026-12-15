using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Editing;

public sealed record ModelSaveResult(
    string Path,
    bool InPlace,
    bool ResultsFreshPreserved,
    string? Warning = null);

public sealed partial class ModelEditingService(
    IEtabsModelEditor editor,
    SessionStateMachine session,
    PathAllowlist paths,
    IEtabsStiffnessGateway? stiffnessGateway = null,
    IEtabsFoundationGateway? foundationGateway = null,
    IEtabsLoadingAnalysisGateway? loadingAnalysisGateway = null,
    IEtabsConcreteDesignGateway? concreteDesignGateway = null,
    IEtabsPhase5ModelingGateway? phase5ModelingGateway = null)
{
    private readonly IEtabsStiffnessGateway? stiffness = stiffnessGateway ?? editor as IEtabsStiffnessGateway;
    private readonly IEtabsFoundationGateway? foundation = foundationGateway ?? editor as IEtabsFoundationGateway;
    private readonly IEtabsLoadingAnalysisGateway? loadingAnalysis = loadingAnalysisGateway ?? editor as IEtabsLoadingAnalysisGateway;
    private readonly IEtabsConcreteDesignGateway? concreteDesign = concreteDesignGateway ?? editor as IEtabsConcreteDesignGateway;
    private readonly IEtabsPhase5ModelingGateway? phase5Modeling = phase5ModelingGateway ?? editor as IEtabsPhase5ModelingGateway;
    public const int MaxBatchOperations = 200;
    public const int MaxExpandedBatchOperations = 2_000;
    public const string ConflictingExistingDefinitionErrorCode = "CONFLICTING_EXISTING_DEFINITION";

    private static readonly HashSet<string> ValidMaterialTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Steel", "Concrete", "NoDesign", "Aluminum", "ColdFormed", "Rebar", "Tendon", "Masonry"
    };

    private static readonly HashSet<string> ValidShellTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ShellThin", "ShellThick", "Membrane", "Layered"
    };

    private static readonly HashSet<string> ValidLoadPatternTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dead", "SuperDead", "Live", "ReduceLive", "Quake", "Wind", "Snow", "Other",
        "Move", "Temperature", "Rooflive", "Notional", "PatternLive", "Wave", "Braking",
        "Centrifugal", "Friction", "Ice", "WindOnLiveLoad", "HorizontalEarthPressure",
        "VerticalEarthPressure", "EarthSurcharge", "DownDrag", "VehicleCollision",
        "VesselCollision", "TemperatureGradient", "Settlement", "Shrinkage", "Creep",
        "WaterloadPressure", "LiveLoadSurcharge", "LockedInForces", "PedestrianLL",
        "Prestress", "Hyperstatic", "Bouyancy", "StreamFlow", "Impact", "Construction",
        "DeadWearing", "DeadWater", "DeadManufacture", "EarthHydrostatic",
        "PassiveEarthPressure", "ActiveEarthPressure", "PedestrianLLReduced",
        "SnowHighAltitude", "EuroLm1Char", "EuroLm1Freq", "EuroLm2", "EuroLm3", "EuroLm4",
        "SeaState", "Permit", "MoveFatigue", "MoveFatiguePermit", "MoveDeflection",
        "MoveTrain", "PrestressTransfer", "PatternAuto", "QuakeDrift", "QuakeVerticalOnly"
    };

    private string? creationModelInstanceId;
    private readonly HashSet<string> knownMaterials = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownFrameSections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownAreaSections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownDiaphragms = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownPiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownSpandrels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownPoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownFrames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownAreas = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownLoadPatterns = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownLoadCases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownLoadCombos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownAreaSprings = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownPointSprings = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> knownRsFunctions = new(StringComparer.OrdinalIgnoreCase);

    // Native blank-model defaults discovered dynamically from ETABS via ReadExistingModelSymbolsAsync (GAP-01).
    private readonly Dictionary<string, ExistingLoadPatternSymbol> defaultLoadPatterns = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExistingDiaphragmSymbol> defaultDiaphragms = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultPiers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ExistingSpandrelSymbol> defaultSpandrels = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultLoadCases = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultMaterials = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultFrameSections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultAreaSections = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> defaultLoadCombos = new(StringComparer.OrdinalIgnoreCase);

    public async Task CreateModelAsync(string units, CancellationToken token = default)
    {
        DemandEditableSession();
        await editor.CreateModelAsync(units, token).ConfigureAwait(false);
        session.OpenUnsavedModel();
        creationModelInstanceId = session.Snapshot.ModelInstanceId;
        ResetKnownEntities();
        var symbols = await editor.ReadExistingModelSymbolsAsync(token).ConfigureAwait(false);
        SeedExistingModelSymbols(symbols);
    }

    public async Task<ExistingModelSymbols> RefreshExistingModelSymbolsAsync(CancellationToken token = default)
    {
        DemandCreationModel();
        var symbols = await editor.ReadExistingModelSymbolsAsync(token).ConfigureAwait(false);
        SeedExistingModelSymbols(symbols);
        return symbols;
    }
    public async Task AddMaterialAsync(string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC, CancellationToken token = default)
    {
        DemandCreationModel();
        (name, type) = ValidateMaterial(name, type, elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC);
        await editor.AddIsotropicMaterialAsync(name, type, elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownMaterials.Add(name);
    }
    public async Task AddFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken token = default)
    {
        DemandCreationModel();
        (name, material) = ValidateFrameSection(name, material, depthMeters, widthMeters);
        await editor.AddRectangularFrameSectionAsync(name, material, depthMeters, widthMeters, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownFrameSections.Add(name);
    }
    public async Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken token = default)
    {
        DemandCreationModel();
        (name, material, shellType) = ValidateAreaSection(name, material, thicknessMeters, shellType);
        await editor.AddSlabSectionAsync(name, material, thicknessMeters, shellType, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownAreaSections.Add(name);
    }
    public async Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken token = default)
    {
        DemandCreationModel();
        (name, material, shellType) = ValidateAreaSection(name, material, thicknessMeters, shellType);
        await editor.AddWallSectionAsync(name, material, thicknessMeters, shellType, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownAreaSections.Add(name);
    }
    public async Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken token = default)
    {
        DemandCreationModel();
        name = ValidatePoint(name, xMeters, yMeters, zMeters);
        var actual = await editor.AddPointAsync(name, xMeters, yMeters, zMeters, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownPoints.Add(name);
        knownPoints.Add(actual);
        return actual;
    }
    public async Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validName, validStart, validEnd, validSection) = ValidateFrame(name, startPoint, endPoint, section);
        var actual = await editor.AddFrameAsync(validName, validStart, validEnd, validSection, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownFrames.Add(validName);
        knownFrames.Add(actual);
        return actual;
    }
    public async Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validName, points, validProperty) = ValidateArea(name, pointNames, property);
        var actual = await editor.AddAreaAsync(validName, points, validProperty, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownAreas.Add(validName);
        knownAreas.Add(actual);
        return actual;
    }
    public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken token = default) =>
        AddDiaphragmAsync(name, semiRigid, reuseOrUpdateExisting: false, token);

    public async Task AddDiaphragmAsync(string name, bool semiRigid, bool reuseOrUpdateExisting, CancellationToken token = default)
    {
        DemandCreationModel();
        var validName = Name(name);
        if (defaultDiaphragms.TryGetValue(validName, out var existing))
        {
            if (existing.SemiRigid == semiRigid)
            {
                knownDiaphragms.Add(validName);
                return;
            }

            if (!reuseOrUpdateExisting)
            {
                throw new EtabsMcpException(
                    ErrorCode.NameConflict,
                    $"{ConflictingExistingDefinitionErrorCode}: Diaphragm '{validName}' already exists as a blank-model default with semiRigid={existing.SemiRigid}, conflicting with requested semiRigid={semiRigid}.");
            }
        }

        await editor.AddDiaphragmAsync(validName, semiRigid, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownDiaphragms.Add(validName);
        if (defaultDiaphragms.ContainsKey(validName))
        {
            defaultDiaphragms[validName] = new ExistingDiaphragmSymbol(validName, semiRigid);
        }
    }

    public async Task AddPierLabelAsync(string name, CancellationToken token = default)
    {
        DemandCreationModel();
        var validName = Name(name);
        if (defaultPiers.Contains(validName))
        {
            knownPiers.Add(validName);
            return;
        }

        await editor.AddPierLabelAsync(validName, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownPiers.Add(validName);
    }

    public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken token = default) =>
        AddSpandrelLabelAsync(name, isMultiStory, reuseOrUpdateExisting: false, token);

    public async Task AddSpandrelLabelAsync(string name, bool isMultiStory, bool reuseOrUpdateExisting, CancellationToken token = default)
    {
        DemandCreationModel();
        var validName = Name(name);
        if (defaultSpandrels.TryGetValue(validName, out var existing))
        {
            if (existing.IsMultiStory == isMultiStory)
            {
                knownSpandrels.Add(validName);
                return;
            }

            if (!reuseOrUpdateExisting)
            {
                throw new EtabsMcpException(
                    ErrorCode.NameConflict,
                    $"{ConflictingExistingDefinitionErrorCode}: Spandrel label '{validName}' already exists as a blank-model default with isMultiStory={existing.IsMultiStory}, conflicting with requested isMultiStory={isMultiStory}.");
            }
        }

        await editor.AddSpandrelLabelAsync(validName, isMultiStory, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownSpandrels.Add(validName);
        if (defaultSpandrels.ContainsKey(validName))
        {
            defaultSpandrels[validName] = new ExistingSpandrelSymbol(validName, isMultiStory);
        }
    }
    public async Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken token = default)
    {
        DemandCreationModel(); await editor.AssignAreaDiaphragmAsync(Name(areaName), Name(diaphragmName), token).ConfigureAwait(false); session.MarkModelMutated();
    }
    public async Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken token = default)
    {
        DemandCreationModel(); await editor.AssignAreaPierAsync(Name(areaName), Name(pierName), token).ConfigureAwait(false); session.MarkModelMutated();
    }
    public async Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken token = default)
    {
        DemandCreationModel(); await editor.AssignAreaSpandrelAsync(Name(areaName), Name(spandrelName), token).ConfigureAwait(false); session.MarkModelMutated();
    }
    public async Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> dofs, CancellationToken token = default)
    {
        DemandCreationModel();
        var validPoint = ValidateRestraint(pointName, dofs);
        await editor.AssignRestraintAsync(validPoint, dofs, token).ConfigureAwait(false);
        session.MarkModelMutated();
    }
    public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken token = default) =>
        AddLoadPatternAsync(name, type, selfWeightMultiplier, reuseOrUpdateExisting: false, token);

    public async Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, bool reuseOrUpdateExisting, CancellationToken token = default)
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

        await editor.AddLoadPatternAsync(name, type, selfWeightMultiplier, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownLoadPatterns.Add(name);
    }
    public async Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken token = default)
    {
        DemandCreationModel(); Finite(originXMeters, nameof(originXMeters)); Finite(originYMeters, nameof(originYMeters)); Finite(rotationDegrees, nameof(rotationDegrees));
        await editor.AddGridSystemAsync(Name(name), originXMeters, originYMeters, rotationDegrees, token).ConfigureAwait(false); session.MarkModelMutated();
    }
    public async Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken token = default)
    {
        DemandCreationModel();
        var exactNames = ValidateStories(names, heightsMeters);
        await editor.SetStoriesAsync(exactNames, heightsMeters, token).ConfigureAwait(false);
        session.MarkModelMutated();
    }
    public async Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validName, validPattern) = ValidateStaticLoadCase(name, loadPattern, scaleFactor);
        await editor.AddStaticLoadCaseAsync(validName, validPattern, scaleFactor, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownLoadCases.Add(validName);
    }
    public async Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validName, validCases) = ValidateLoadCombination(name, type, cases, scaleFactors);
        await editor.AddLoadCombinationAsync(validName, type, validCases, scaleFactors, token).ConfigureAwait(false);
        session.MarkModelMutated();
        knownLoadCombos.Add(validName);
    }
    public async Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken token = default)
    {
        DemandCreationModel();
        var validPatterns = ValidateMassSource(patterns, multipliers);
        await editor.SetMassSourceAsync(elementMass, additionalMass, loadPatterns, validPatterns, multipliers, token).ConfigureAwait(false);
        session.MarkModelMutated();
    }
    public async Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> vector, bool replace, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validPoint, validPattern) = ValidatePointLoad(pointName, pattern, vector);
        await editor.AssignPointLoadAsync(validPoint, validPattern, vector, replace, token).ConfigureAwait(false);
        session.MarkModelMutated();
    }
    public async Task AssignAreaUniformLoadAsync(string areaName, string pattern, IReadOnlyList<double> vector, bool replace, CancellationToken token = default)
    {
        DemandCreationModel();
        var (validArea, validPattern) = ValidateAreaUniformLoad(areaName, pattern, vector);
        await editor.AssignAreaUniformLoadAsync(validArea, validPattern, vector[0], replace, token).ConfigureAwait(false);
        session.MarkModelMutated();
    }
    public async Task SaveAsAsync(string path, CancellationToken token = default)
    {
        _ = await SaveAsWithDetailsAsync(path, token).ConfigureAwait(false);
    }

    public async Task<ModelSaveResult> SaveModelInPlaceAsync(CancellationToken token = default)
    {
        DemandCreationModel();
        var snapshot = session.Snapshot;
        if (snapshot.State != SessionConnectionState.ModelOpen || string.IsNullOrWhiteSpace(snapshot.ModelPath))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidSessionState,
                "In-place save requires an open model already bound to a .EDB path; call save_model_as first.");
        }

        if (!paths.IsAllowed(snapshot.ModelPath) || !Path.GetExtension(snapshot.ModelPath).Equals(".edb", StringComparison.OrdinalIgnoreCase))
        {
            throw new EtabsMcpException(ErrorCode.PathNotAllowed, "In-place save path must be an allowlisted .EDB path.");
        }

        await editor.SaveModelInPlaceAsync(token).ConfigureAwait(false);
        // In-place File.Save("") preserves ETABS .Y*/.K_*/.msh solver sidecar caches;
        // do NOT invalidate ResultsFresh or advance ModelRevision.
        return new ModelSaveResult(
            snapshot.ModelPath,
            InPlace: true,
            ResultsFreshPreserved: snapshot.ResultsFresh,
            Warning: null);
    }

    public async Task<ModelSaveResult> SaveAsWithDetailsAsync(string path, CancellationToken token = default)
    {
        DemandCreationModel();
        if (!paths.IsAllowed(path) || !Path.GetExtension(path).Equals(".edb", StringComparison.OrdinalIgnoreCase))
        {
            throw new EtabsMcpException(ErrorCode.PathNotAllowed, "Save path must be an allowlisted .EDB path.");
        }

        var canonical = Path.GetFullPath(path);
        var currentPath = session.Snapshot.ModelPath;
        if (!string.IsNullOrWhiteSpace(currentPath)
            && string.Equals(Path.GetFullPath(currentPath), canonical, StringComparison.OrdinalIgnoreCase))
        {
            // Saving to the already-bound path uses in-place File.Save("") to preserve solver sidecar caches.
            await editor.SaveModelInPlaceAsync(token).ConfigureAwait(false);
            return new ModelSaveResult(
                canonical,
                InPlace: true,
                ResultsFreshPreserved: session.Snapshot.ResultsFresh,
                Warning: null);
        }

        if (File.Exists(canonical))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidModelFile,
                "Save-As requires a new .EDB destination; use the protected change-set workflow for an existing model.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(canonical)!);
        var hadFreshResults = session.Snapshot.ResultsFresh;
        await editor.SaveAsAsync(canonical, token).ConfigureAwait(false);
        // ETABS File.Save(newPath) uses Save-As semantics and strips .Y*/.K_*/.msh solver sidecar caches.
        // Truthfully mark the model mutated so ResultsFresh=false reflects disk/session reality.
        session.MarkModelMutated(canonical);
        var warning = hadFreshResults
            ? "ETABS Save-As to a new path strips solver sidecar caches (.Y*/.K_*/.msh); analysis and design results are no longer fresh. Save to the target path before running analysis, then use in-place save after analysis to persist results."
            : "Saved model to a new path. After running analysis/design, use in-place save to persist solver sidecar caches.";
        return new ModelSaveResult(
            canonical,
            InPlace: false,
            ResultsFreshPreserved: false,
            Warning: warning);
    }

    public Task<BatchModelCreationResult> ExecuteBatchAsync(
        IReadOnlyList<BatchModelOperation>? operations,
        CancellationToken token = default) =>
        ExecuteBatchAsync(operations, ResultDetail.Summary, token);

    public async Task<BatchModelCreationResult> ExecuteBatchAsync(
        IReadOnlyList<BatchModelOperation>? operations,
        ResultDetail detail,
        CancellationToken token = default)
    {
        DemandCreationModel();

        if (!Enum.IsDefined(detail))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported batch result detail '{detail}'.");
        }

        if (operations is null || operations.Count == 0)
        {
            return new BatchModelCreationResult(
                BatchExecutionStatus.FailedBeforeMutation,
                0,
                0,
                FailedStepIndex: 0,
                Error: "Batch requires at least one operation.",
                ValidationErrors: [new BatchValidationError(0, string.Empty, "Batch requires at least one operation.")]);
        }

        if (operations.Count > MaxBatchOperations)
        {
            var message = $"Batch has {operations.Count} operations, exceeding the maximum of {MaxBatchOperations}.";
            return new BatchModelCreationResult(
                BatchExecutionStatus.FailedBeforeMutation,
                operations.Count,
                0,
                FailedStepIndex: 0,
                Error: message,
                ValidationErrors: [new BatchValidationError(0, string.Empty, message)]);
        }

        var plan = ValidateAndOrderBatch(operations);
        if (plan.Errors.Count > 0)
        {
            var first = plan.Errors[0];
            return new BatchModelCreationResult(
                BatchExecutionStatus.FailedBeforeMutation,
                operations.Count,
                0,
                FailedStepIndex: first.StepIndex,
                FailedOp: first.Op,
                Error: first.Message,
                ValidationErrors: plan.Errors,
                ExpandedCount: plan.OrderedSteps.Count > 0 ? plan.OrderedSteps.Count : null,
                ErrorCode: first.Code);
        }

        var pointNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var frameNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var areaNameMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var remappedNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var countsByOp = new Dictionary<string, int>(StringComparer.Ordinal);
        var reusedExistingDefaults = new List<string>();
        var applied = new List<BatchAppliedStep>(plan.OrderedSteps.Count);
        var mutatedCount = 0;

        for (var executionIndex = 0; executionIndex < plan.OrderedSteps.Count; executionIndex++)
        {
            var step = plan.OrderedSteps[executionIndex];
            // Phase VI: Coalesce contiguous homogeneous geometry/restraint runs into a single STA dispatch
            if (TryCollectBulkRun(plan.OrderedSteps, executionIndex, out var runEndExclusive))
            {
                var runCount = runEndExclusive - executionIndex;
                var runOutcome = await ExecuteBulkRunAsync(
                    plan.OrderedSteps,
                    executionIndex,
                    runCount,
                    operations.Count,
                    pointNameMap,
                    frameNameMap,
                    areaNameMap,
                    remappedNames,
                    countsByOp,
                    reusedExistingDefaults,
                    applied,
                    mutatedCount,
                    token).ConfigureAwait(false);
                mutatedCount = runOutcome.MutatedCount;
                if (runOutcome.FailureResult is not null)
                {
                    return runOutcome.FailureResult;
                }

                executionIndex = runEndExclusive - 1;
                continue;
            }

            try
            {
                var (createdName, reusedDefault, updatedDefault) = await ExecuteBatchStepAsync(
                    step.NormalizedOp,
                    step.Operation,
                    step.DefaultHandling,
                    pointNameMap,
                    frameNameMap,
                    areaNameMap,
                    remappedNames,
                    token).ConfigureAwait(false);
                applied.Add(new BatchAppliedStep(
                    step.OriginalIndex,
                    step.NormalizedOp,
                    createdName,
                    ReusedExistingDefault: reusedDefault ? true : null,
                    UpdatedExistingDefault: updatedDefault ? true : null));
                if (reusedDefault && !string.IsNullOrWhiteSpace(createdName))
                {
                    reusedExistingDefaults.Add($"{step.NormalizedOp}:{createdName}");
                }
                else
                {
                    mutatedCount++;
                }

                countsByOp[step.NormalizedOp] = countsByOp.TryGetValue(step.NormalizedOp, out var existing) ? existing + 1 : 1;
            }
            catch (EtabsMcpException exception) when (exception.Code == ErrorCode.UncertainMutationState)
            {
                if (mutatedCount > 0)
                {
                    session.MarkModelMutated();
                }

                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    $"Batch step {step.OriginalIndex} ('{step.NormalizedOp}') timed out or was cancelled while executing in COM after {applied.Count} prior step(s) completed. Its completion state is indeterminate; reconcile model state before retrying.",
                    exception);
            }
            catch (Exception exception)
            {
                if (mutatedCount > 0)
                {
                    session.MarkModelMutated();
                }

                var (_, safeMessage) = SafeErrorMessages.FromException(exception);
                var status = mutatedCount == 0
                    ? BatchExecutionStatus.FailedBeforeMutation
                    : BatchExecutionStatus.PartialMutation;
                return new BatchModelCreationResult(
                    status,
                    operations.Count,
                    applied.Count,
                    FailedStepIndex: step.OriginalIndex,
                    FailedExecutionIndex: executionIndex,
                    FailedOp: step.NormalizedOp,
                    Error: safeMessage,
                    AppliedSteps: applied.Count > 0 ? applied : null,
                    ExpandedCount: plan.OrderedSteps.Count,
                    CountsByOp: countsByOp.Count > 0 ? countsByOp : null,
                    RemappedNames: remappedNames.Count > 0 ? remappedNames : null,
                    ReusedExistingDefaults: reusedExistingDefaults.Count > 0 ? reusedExistingDefaults : null);
            }
        }

        if (mutatedCount > 0)
        {
            session.MarkModelMutated();
        }

        IReadOnlyList<BatchAppliedStep>? appliedStepsOut = null;
        bool? appliedStepsOmitted = null;
        IReadOnlyDictionary<string, IReadOnlyList<string>>? createdNamesByOp = null;

        if (detail == ResultDetail.Full)
        {
            appliedStepsOut = applied;
        }
        else if (detail == ResultDetail.Compact)
        {
            appliedStepsOmitted = true;
            createdNamesByOp = BuildCreatedNamesByOp(applied);
        }
        else
        {
            appliedStepsOmitted = true;
        }

        return new BatchModelCreationResult(
            BatchExecutionStatus.Complete,
            operations.Count,
            applied.Count,
            AppliedSteps: appliedStepsOut,
            ExpandedCount: plan.OrderedSteps.Count,
            CountsByOp: countsByOp,
            RemappedNames: remappedNames.Count > 0 ? remappedNames : null,
            AppliedStepsOmitted: appliedStepsOmitted,
            CreatedNamesByOp: createdNamesByOp,
            ReusedExistingDefaults: reusedExistingDefaults.Count > 0 ? reusedExistingDefaults : null);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildCreatedNamesByOp(IReadOnlyList<BatchAppliedStep> applied)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var step in applied)
        {
            if (string.IsNullOrWhiteSpace(step.Name))
            {
                continue;
            }

            if (!grouped.TryGetValue(step.Op, out var list))
            {
                list = [];
                grouped[step.Op] = list;
            }

            list.Add(step.Name);
        }

        return grouped.ToDictionary(kvp => kvp.Key, kvp => (IReadOnlyList<string>)kvp.Value, StringComparer.Ordinal);
    }

    private async Task<(string? CreatedName, bool ReusedExistingDefault, bool UpdatedExistingDefault)> ExecuteBatchStepAsync(
        string op,
        BatchModelOperation item,
        BatchDefaultHandling defaultHandling,
        Dictionary<string, string> pointNameMap,
        Dictionary<string, string> frameNameMap,
        Dictionary<string, string> areaNameMap,
        Dictionary<string, string> remappedNames,
        CancellationToken token)
    {
        switch (op)
        {
            case "add_material":
            {
                var v = item.Values!;
                var (validName, validType) = ValidateMaterial(item.Name!, item.Type!, v[0], v[1], v[2]);
                if (HasExtendedMaterialProperties(item))
                {
                    await RequireStiffnessGateway("add_material with engineering properties")
                        .WriteMaterialEngineeringPropertiesAsync(BuildMaterialEngineeringRequest(validName, validType, item), token)
                        .ConfigureAwait(false);
                }
                else
                {
                    await editor.AddIsotropicMaterialAsync(validName, validType, v[0], v[1], v[2], token).ConfigureAwait(false);
                }

                knownMaterials.Add(validName);
                return (validName, false, false);
            }
            case "add_diaphragm":
            {
                var validName = Name(item.Name!);
                if (defaultHandling == BatchDefaultHandling.ReuseExisting)
                {
                    knownDiaphragms.Add(validName);
                    return (validName, true, false);
                }

                await editor.AddDiaphragmAsync(validName, item.Flags![0], token).ConfigureAwait(false);
                knownDiaphragms.Add(validName);
                if (defaultHandling == BatchDefaultHandling.UpdateExisting)
                {
                    defaultDiaphragms[validName] = new ExistingDiaphragmSymbol(validName, item.Flags![0]);
                    return (validName, false, true);
                }

                return (validName, false, false);
            }
            case "add_pier_label":
            {
                var validName = Name(item.Name!);
                if (defaultHandling == BatchDefaultHandling.ReuseExisting)
                {
                    knownPiers.Add(validName);
                    return (validName, true, false);
                }

                await editor.AddPierLabelAsync(validName, token).ConfigureAwait(false);
                knownPiers.Add(validName);
                return (validName, false, false);
            }
            case "add_spandrel_label":
            {
                var validName = Name(item.Name!);
                if (defaultHandling == BatchDefaultHandling.ReuseExisting)
                {
                    knownSpandrels.Add(validName);
                    return (validName, true, false);
                }

                await editor.AddSpandrelLabelAsync(validName, item.Flags![0], token).ConfigureAwait(false);
                knownSpandrels.Add(validName);
                if (defaultHandling == BatchDefaultHandling.UpdateExisting)
                {
                    defaultSpandrels[validName] = new ExistingSpandrelSymbol(validName, item.Flags![0]);
                    return (validName, false, true);
                }

                return (validName, false, false);
            }
            case "add_grid_system":
            {
                var v = item.Values!;
                var validName = Name(item.Name!);
                await editor.AddGridSystemAsync(validName, v[0], v[1], v[2], token).ConfigureAwait(false);
                return (validName, false, false);
            }
            case "add_frame_section":
            {
                var v = item.Values!;
                var (validName, validMaterial) = ValidateFrameSection(item.Name!, item.Ref!, v[0], v[1]);
                await editor.AddRectangularFrameSectionAsync(validName, validMaterial, v[0], v[1], token).ConfigureAwait(false);
                if (item.Modifiers is not null)
                {
                    await RequireStiffnessGateway("add_frame_section with modifiers")
                        .SetFrameSectionModifiersAsync(validName, ParseFrameModifiers(item.Modifiers), token)
                        .ConfigureAwait(false);
                }

                await ApplyFrameSectionRebarIfSpecifiedAsync(validName, item, token).ConfigureAwait(false);
                knownFrameSections.Add(validName);
                return (validName, false, false);
            }
            case "add_slab_section":
            {
                var (validName, validMaterial, validShellType) = ValidateAreaSection(item.Name!, item.Ref!, item.Values![0], item.Type!);
                var slabType = ResolveSlabTypeFromBatchItem(item);
                if (string.Equals(slabType, "Slab", StringComparison.OrdinalIgnoreCase))
                {
                    await editor.AddSlabSectionAsync(validName, validMaterial, item.Values![0], validShellType, token).ConfigureAwait(false);
                }
                else
                {
                    await editor.AddSlabSectionAsync(validName, validMaterial, item.Values![0], validShellType, slabType, token).ConfigureAwait(false);
                }
                if (item.Modifiers is not null)
                {
                    await RequireStiffnessGateway("add_slab_section with modifiers")
                        .SetAreaSectionModifiersAsync(validName, ParseAreaModifiers(item.Modifiers), token)
                        .ConfigureAwait(false);
                }

                knownAreaSections.Add(validName);
                return (validName, false, false);
            }
            case "add_wall_section":
            {
                var (validName, validMaterial, validShellType) = ValidateAreaSection(item.Name!, item.Ref!, item.Values![0], item.Type!);
                await editor.AddWallSectionAsync(validName, validMaterial, item.Values![0], validShellType, token).ConfigureAwait(false);
                if (item.Modifiers is not null)
                {
                    await RequireStiffnessGateway("add_wall_section with modifiers")
                        .SetAreaSectionModifiersAsync(validName, ParseAreaModifiers(item.Modifiers), token)
                        .ConfigureAwait(false);
                }

                knownAreaSections.Add(validName);
                return (validName, false, false);
            }
            case "add_stories":
            {
                var exactNames = ValidateStories(item.Names!, item.Values!);
                await editor.SetStoriesAsync(exactNames, item.Values!, token).ConfigureAwait(false);
                return (null, false, false);
            }
            case "add_point":
            {
                var v = item.Values!;
                var requested = ValidatePoint(item.Name!, v[0], v[1], v[2]);
                var actual = await editor.AddPointAsync(requested, v[0], v[1], v[2], token).ConfigureAwait(false);
                knownPoints.Add(requested);
                knownPoints.Add(actual);
                pointNameMap[requested] = actual;
                if (!string.Equals(requested, actual, StringComparison.Ordinal))
                {
                    remappedNames[requested] = actual;
                }

                return (actual, false, false);
            }
            case "add_frame":
            {
                var start = ResolveMapped(pointNameMap, item.Names![0]);
                var end = ResolveMapped(pointNameMap, item.Names![1]);
                var (validName, validStart, validEnd, validSection) = ValidateFrame(item.Name!, start, end, item.Ref!);
                var actual = await editor.AddFrameAsync(validName, validStart, validEnd, validSection, token).ConfigureAwait(false);
                if (item.LocalAxisDegrees.HasValue)
                {
                    await RequireStiffnessGateway("add_frame with localAxisDegrees")
                        .SetFrameLocalAxesAsync(actual, item.LocalAxisDegrees.Value, validStart, validEnd, token)
                        .ConfigureAwait(false);
                }

                if (item.Modifiers is not null)
                {
                    await RequireStiffnessGateway("add_frame with modifiers")
                        .SetFrameObjectModifiersAsync(actual, ParseFrameModifiers(item.Modifiers), token)
                        .ConfigureAwait(false);
                }

                knownFrames.Add(validName);
                knownFrames.Add(actual);
                frameNameMap[validName] = actual;
                if (!string.Equals(validName, actual, StringComparison.Ordinal))
                {
                    remappedNames[validName] = actual;
                }

                return (actual, false, false);
            }
            case "add_area":
            {
                var requested = Name(item.Name!);
                var mappedPoints = item.Names!.Select(p => ResolveMapped(pointNameMap, p)).ToArray();
                var (validName, validPoints, validProperty) = ValidateArea(requested, mappedPoints, item.Ref!);
                var actual = await editor.AddAreaAsync(validName, validPoints, validProperty, token).ConfigureAwait(false);
                knownAreas.Add(validName);
                knownAreas.Add(actual);
                areaNameMap[requested] = actual;
                if (!string.Equals(validName, actual, StringComparison.Ordinal))
                {
                    remappedNames[validName] = actual;
                }

                return (actual, false, false);
            }
            case "assign_restraint":
            {
                var pt = ResolveMapped(pointNameMap, item.Target!);
                var validPoint = ValidateRestraint(pt, item.Flags!);
                await editor.AssignRestraintAsync(validPoint, item.Flags!, token).ConfigureAwait(false);
                return (validPoint, false, false);
            }
            case "assign_diaphragm":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                await editor.AssignAreaDiaphragmAsync(Name(area), Name(item.Ref!), token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "assign_pier_label":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                await editor.AssignAreaPierAsync(Name(area), Name(item.Ref!), token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "assign_spandrel_label":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                await editor.AssignAreaSpandrelAsync(Name(area), Name(item.Ref!), token).ConfigureAwait(false);
                return (area, false, false);
            }
            case "add_load_pattern":
            {
                var (validName, validType) = ValidateLoadPattern(item.Name!, item.Type!, item.Values![0]);
                var addAnalysisCase = ResolveAddAnalysisCaseFromBatchItem(item);
                if (defaultHandling == BatchDefaultHandling.ReuseExisting)
                {
                    knownLoadPatterns.Add(validName);
                    return (validName, true, false);
                }

                if (defaultHandling == BatchDefaultHandling.UpdateExisting)
                {
                    await editor.UpdateLoadPatternAsync(validName, validType, item.Values![0], token).ConfigureAwait(false);
                    knownLoadPatterns.Add(validName);
                    defaultLoadPatterns[validName] = new ExistingLoadPatternSymbol(validName, validType, item.Values![0]);
                    return (validName, false, true);
                }

                if (addAnalysisCase)
                {
                    await editor.AddLoadPatternAsync(validName, validType, item.Values![0], token).ConfigureAwait(false);
                    knownLoadCases.Add(validName);
                }
                else
                {
                    await editor.AddLoadPatternAsync(validName, validType, item.Values![0], addAnalysisCase: false, token).ConfigureAwait(false);
                }
                knownLoadPatterns.Add(validName);
                return (validName, false, false);
            }
            case "add_load_case":
            {
                if (IsModalLoadCaseOperation(item))
                {
                    var validName = Name(item.Name!);
                    await ExecuteModalCaseAsync(validName, item, token).ConfigureAwait(false);
                    knownLoadCases.Add(validName);
                    return (validName, false, defaultHandling == BatchDefaultHandling.UpdateExisting);
                }

                if (item.Loads.HasValue && item.Loads.Value.ValueKind == System.Text.Json.JsonValueKind.Array && item.Loads.Value.GetArrayLength() > 0)
                {
                    var validName = Name(item.Name!);
                    var parsedLoads = ParseStaticLinearLoads(item.Loads.Value);
                    await RequireLoadingAnalysisGateway("add_load_case with multi-pattern loads")
                        .SetStaticLinearLoadCaseAsync(new StaticLinearLoadCaseDefinition(validName, parsedLoads), token)
                        .ConfigureAwait(false);
                    knownLoadCases.Add(validName);
                    return (validName, false, defaultHandling == BatchDefaultHandling.UpdateExisting);
                }

                var (staticName, validPattern) = ValidateStaticLoadCase(item.Name!, item.Ref!, item.Values![0]);
                if (defaultHandling == BatchDefaultHandling.ReuseExisting)
                {
                    knownLoadCases.Add(staticName);
                    return (staticName, true, false);
                }

                await editor.AddStaticLoadCaseAsync(staticName, validPattern, item.Values![0], token).ConfigureAwait(false);
                knownLoadCases.Add(staticName);
                return (staticName, false, defaultHandling == BatchDefaultHandling.UpdateExisting);
            }
            case "add_load_combo":
            {
                var (validName, validCases) = ValidateLoadCombination(item.Name!, item.ComboType!.Value, item.Names!, item.Values!);
                await editor.AddLoadCombinationAsync(validName, item.ComboType!.Value, validCases, item.Values!, token).ConfigureAwait(false);
                knownLoadCombos.Add(validName);
                return (validName, false, false);
            }
            case "assign_point_load":
            {
                var pt = ResolveMapped(pointNameMap, item.Target!);
                var replace = item.Flags is not { Count: > 0 } || item.Flags[0];
                var (validPoint, validPattern) = ValidatePointLoad(pt, item.Ref!, item.Values!);
                await editor.AssignPointLoadAsync(validPoint, validPattern, item.Values!, replace, token).ConfigureAwait(false);
                return (validPoint, false, false);
            }
            case "assign_area_load":
            {
                var area = ResolveMapped(areaNameMap, item.Target!);
                var replace = item.Flags is not { Count: > 0 } || item.Flags[0];
                var (validArea, validPattern) = ValidateAreaUniformLoad(area, item.Ref!, item.Values!);
                await editor.AssignAreaUniformLoadAsync(validArea, validPattern, item.Values![0], replace, token).ConfigureAwait(false);
                return (validArea, false, false);
            }
            case "set_mass_source":
            {
                var f = item.Flags!;
                var validPatterns = ValidateMassSource(item.Names ?? [], item.Values ?? []);
                await editor.SetMassSourceAsync(f[0], f[1], f[2], validPatterns, item.Values ?? [], token).ConfigureAwait(false);
                return (null, false, false);
            }
            default:
                return await ExecutePhase4BatchStepAsync(op, item, pointNameMap, frameNameMap, areaNameMap, remappedNames, token).ConfigureAwait(false);
        }
    }

    private BatchPlan ValidateAndOrderBatch(IReadOnlyList<BatchModelOperation> operations)
    {
        var errors = new List<BatchValidationError>();
        var expanded = ExpandDeclarativeOperations(operations, errors);
        var parsed = new List<BatchStep>(expanded.Count);

        var batchMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchFrameSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchAreaSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchDiaphragms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchPiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchSpandrels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchPoints = new Dictionary<string, (double X, double Y, double Z)>(StringComparer.OrdinalIgnoreCase);
        var batchFrames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchAreas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchLoadPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchLoadCases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchAutoLoadCases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchLoadCombos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchAreaSprings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchPointSprings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchRsFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasStories = false;
        var hasMassSource = false;

        // Pass 1: validate individual operations, normalize op names, and collect defined IDs.
        for (var idx = 0; idx < expanded.Count; idx++)
        {
            var (i, item) = expanded[idx];
            if (item is null)
            {
                errors.Add(new BatchValidationError(i, string.Empty, "Operation entry cannot be null."));
                continue;
            }

            var op = item.Op?.Trim().ToLowerInvariant() ?? string.Empty;
            var phase = GetDependencyPhase(op);
            if (phase < 0)
            {
                errors.Add(new BatchValidationError(i, op, $"Unsupported batch operation '{item.Op}'."));
                continue;
            }

            var defaultHandling = BatchDefaultHandling.CreateNew;

            try
            {
                switch (op)
                {
                    case "add_material":
                    {
                        if (item.Values is null || item.Values.Count != 3)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_material requires explicit values=[elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC] (no implicit thermal coefficient default).");
                        }

                        var (validName, _) = ValidateMaterial(item.Name ?? string.Empty, item.Type ?? string.Empty, item.Values[0], item.Values[1], item.Values[2]);
                        ValidateExtendedMaterialProperties(item);
                        if (!batchMaterials.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate material '{validName}' in batch."));
                        }

                        break;
                    }
                    case "add_diaphragm":
                    {
                        if (item.Flags is null || item.Flags.Count != 1)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_diaphragm requires explicit flags=[semiRigid] (no implicit rigid/semi-rigid default).");
                        }

                        var validName = Name(item.Name ?? string.Empty);
                        if (!batchDiaphragms.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate diaphragm '{validName}' in batch."));
                        }
                        else if (defaultDiaphragms.TryGetValue(validName, out var existingDiaphragm))
                        {
                            if (existingDiaphragm.SemiRigid == item.Flags[0])
                            {
                                defaultHandling = BatchDefaultHandling.ReuseExisting;
                            }
                            else if (item.ReuseOrUpdateExisting == true)
                            {
                                defaultHandling = BatchDefaultHandling.UpdateExisting;
                            }
                            else
                            {
                                errors.Add(new BatchValidationError(
                                    i,
                                    op,
                                    $"{ConflictingExistingDefinitionErrorCode}: Diaphragm '{validName}' already exists as a blank-model default with semiRigid={existingDiaphragm.SemiRigid}, conflicting with requested semiRigid={item.Flags[0]}. Set reuseOrUpdateExisting=true to update explicitly.",
                                    ConflictingExistingDefinitionErrorCode));
                            }
                        }

                        break;
                    }
                    case "add_pier_label":
                    {
                        var validName = Name(item.Name ?? string.Empty);
                        if (!batchPiers.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate pier label '{validName}' in batch."));
                        }
                        else if (defaultPiers.Contains(validName))
                        {
                            defaultHandling = BatchDefaultHandling.ReuseExisting;
                        }

                        break;
                    }
                    case "add_spandrel_label":
                    {
                        if (item.Flags is null || item.Flags.Count != 1)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_spandrel_label requires explicit flags=[isMultiStory].");
                        }

                        var validName = Name(item.Name ?? string.Empty);
                        if (!batchSpandrels.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate spandrel label '{validName}' in batch."));
                        }
                        else if (defaultSpandrels.TryGetValue(validName, out var existingSpandrel))
                        {
                            if (existingSpandrel.IsMultiStory == item.Flags[0])
                            {
                                defaultHandling = BatchDefaultHandling.ReuseExisting;
                            }
                            else if (item.ReuseOrUpdateExisting == true)
                            {
                                defaultHandling = BatchDefaultHandling.UpdateExisting;
                            }
                            else
                            {
                                errors.Add(new BatchValidationError(
                                    i,
                                    op,
                                    $"{ConflictingExistingDefinitionErrorCode}: Spandrel label '{validName}' already exists as a blank-model default with isMultiStory={existingSpandrel.IsMultiStory}, conflicting with requested isMultiStory={item.Flags[0]}. Set reuseOrUpdateExisting=true to update explicitly.",
                                    ConflictingExistingDefinitionErrorCode));
                            }
                        }

                        break;
                    }
                    case "add_grid_system":
                    {
                        if (item.Values is null || item.Values.Count != 3)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_grid_system requires explicit values=[originXMeters, originYMeters, rotationDegrees].");
                        }

                        Name(item.Name ?? string.Empty);
                        Finite(item.Values[0], "originXMeters");
                        Finite(item.Values[1], "originYMeters");
                        Finite(item.Values[2], "rotationDegrees");
                        break;
                    }
                    case "add_frame_section":
                    {
                        if (item.Values is null || item.Values.Count != 2)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_section requires values=[depthMeters, widthMeters].");
                        }

                        var (validName, _) = ValidateFrameSection(item.Name ?? string.Empty, item.Ref ?? string.Empty, item.Values[0], item.Values[1]);
                        if (item.Modifiers is not null)
                        {
                            ParseFrameModifiers(item.Modifiers);
                        }

                        ValidateFrameSectionRebarOption(validName, item);
                        if (!batchFrameSections.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate frame section '{validName}' in batch."));
                        }

                        break;
                    }
                    case "add_slab_section":
                    case "add_wall_section":
                    {
                        if (item.Values is null || item.Values.Count != 1)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} requires values=[thicknessMeters].");
                        }

                        if (string.IsNullOrWhiteSpace(item.Type))
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} requires explicit type=shellType (e.g. ShellThin, ShellThick, Membrane; no implicit shell formulation default).");
                        }

                        var (validName, _, _) = ValidateAreaSection(item.Name ?? string.Empty, item.Ref ?? string.Empty, item.Values[0], item.Type);
                        if (op == "add_slab_section")
                        {
                            _ = ResolveSlabTypeFromBatchItem(item);
                        }
                        if (item.Modifiers is not null)
                        {
                            ParseAreaModifiers(item.Modifiers);
                        }

                        if (!batchAreaSections.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate area section '{validName}' in batch."));
                        }

                        break;
                    }
                    case "add_stories":
                    {
                        ValidateStories(item.Names ?? [], item.Values ?? []);
                        if (hasStories)
                        {
                            errors.Add(new BatchValidationError(i, op, "Only one add_stories operation is allowed per batch."));
                        }

                        hasStories = true;
                        break;
                    }
                    case "add_point":
                    {
                        if (item.Values is null || item.Values.Count != 3)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_point requires values=[xMeters, yMeters, zMeters].");
                        }

                        var x = item.Values[0];
                        var y = item.Values[1];
                        var z = item.Values[2];
                        var validName = ValidatePoint(item.Name ?? string.Empty, x, y, z);
                        if (!batchPoints.TryAdd(validName, (x, y, z)))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate point '{validName}' in batch."));
                        }

                        break;
                    }
                    case "add_frame":
                    {
                        if (item.Names is null || item.Names.Count != 2)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame requires names=[startPoint, endPoint].");
                        }

                        var (validName, start, end, _) = ValidateFrame(item.Name ?? string.Empty, item.Names[0], item.Names[1], item.Ref ?? string.Empty);
                        if (item.LocalAxisDegrees.HasValue)
                        {
                            Finite(item.LocalAxisDegrees.Value, "localAxisDegrees");
                        }

                        if (item.Modifiers is not null)
                        {
                            ParseFrameModifiers(item.Modifiers);
                        }

                        if (string.Equals(start, end, StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Frame '{validName}' cannot start and end at the same point '{start}'."));
                        }

                        if (!batchFrames.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate frame '{validName}' in batch."));
                        }

                        break;
                    }
                    case "add_area":
                    {
                        var (validName, _, _) = ValidateArea(item.Name ?? string.Empty, item.Names ?? [], item.Ref ?? string.Empty);
                        if (!batchAreas.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate area '{validName}' in batch."));
                        }

                        break;
                    }
                    case "assign_restraint":
                        ValidateRestraint(item.Target ?? string.Empty, item.Flags ?? []);
                        break;
                    case "assign_diaphragm":
                    case "assign_pier_label":
                    case "assign_spandrel_label":
                        Name(item.Target ?? string.Empty);
                        Name(item.Ref ?? string.Empty);
                        break;
                    case "add_load_pattern":
                    {
                        if (item.Values is null || item.Values.Count != 1)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_load_pattern requires explicit values=[selfWeightMultiplier] (no implicit self-weight default).");
                        }

                        var (validName, validType) = ValidateLoadPattern(item.Name ?? string.Empty, item.Type ?? string.Empty, item.Values[0]);
                        var addAnalysisCase = ResolveAddAnalysisCaseFromBatchItem(item);
                        if (!batchLoadPatterns.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate load pattern '{validName}' in batch."));
                        }
                        else if (defaultLoadPatterns.TryGetValue(validName, out var existingPattern))
                        {
                            if (IsLoadPatternCompatible(existingPattern, validType, item.Values[0]))
                            {
                                defaultHandling = BatchDefaultHandling.ReuseExisting;
                            }
                            else if (item.ReuseOrUpdateExisting == true)
                            {
                                defaultHandling = BatchDefaultHandling.UpdateExisting;
                            }
                            else
                            {
                                errors.Add(new BatchValidationError(
                                    i,
                                    op,
                                    $"{ConflictingExistingDefinitionErrorCode}: Load pattern '{validName}' already exists as a blank-model default with type='{existingPattern.Type}', selfWeightMultiplier={existingPattern.SelfWeightMultiplier}, conflicting with requested type='{validType}', selfWeightMultiplier={item.Values[0]}. Set reuseOrUpdateExisting=true to update explicitly.",
                                    ConflictingExistingDefinitionErrorCode));
                            }
                        }
                        else if (addAnalysisCase)
                        {
                            batchAutoLoadCases.Add(validName);
                        }

                        break;
                    }
                    case "add_load_case":
                    {
                        if (IsModalLoadCaseOperation(item))
                        {
                            var validModalName = ValidateModalCaseOp(item);
                            if (!batchLoadCases.Add(validModalName))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Duplicate load case '{validModalName}' in batch."));
                            }
                            else if (defaultLoadCases.Contains(validModalName))
                            {
                                defaultHandling = BatchDefaultHandling.UpdateExisting;
                            }

                            break;
                        }

                        if (item.Loads.HasValue && item.Loads.Value.ValueKind == System.Text.Json.JsonValueKind.Array && item.Loads.Value.GetArrayLength() > 0)
                        {
                            var validMultiName = Name(item.Name ?? string.Empty);
                            var parsedLoads = ParseStaticLinearLoads(item.Loads.Value);
                            foreach (var load in parsedLoads)
                            {
                                Name(load.LoadName ?? string.Empty);
                                Finite(load.ScaleFactor, "scaleFactor");
                            }

                            if (!batchLoadCases.Add(validMultiName))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Duplicate load case '{validMultiName}' in batch."));
                            }
                            else if (defaultLoadCases.Contains(validMultiName))
                            {
                                if (item.ReuseOrUpdateExisting == true)
                                {
                                    defaultHandling = BatchDefaultHandling.UpdateExisting;
                                }
                                else
                                {
                                    errors.Add(new BatchValidationError(
                                        i,
                                        op,
                                        $"{ConflictingExistingDefinitionErrorCode}: Load case '{validMultiName}' already exists as a blank-model default. Set reuseOrUpdateExisting=true to update explicitly.",
                                        ConflictingExistingDefinitionErrorCode));
                                }
                            }

                            break;
                        }

                        if (item.Values is null || item.Values.Count != 1)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_load_case requires explicit values=[scaleFactor] (no implicit scale-factor default), or loads=[...], or modal maxModes/minModes.");
                        }

                        var (validName, validPattern) = ValidateStaticLoadCase(item.Name ?? string.Empty, item.Ref ?? string.Empty, item.Values[0]);
                        if (!batchLoadCases.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate load case '{validName}' in batch."));
                        }
                        else if (defaultLoadCases.Contains(validName))
                        {
                            var isCompatibleDefaultStaticCase =
                                !string.Equals(validName, "Modal", StringComparison.OrdinalIgnoreCase)
                                && defaultLoadPatterns.ContainsKey(validName)
                                && string.Equals(validPattern, validName, StringComparison.OrdinalIgnoreCase)
                                && Math.Abs(item.Values[0] - 1.0) <= 1e-9;

                            if (isCompatibleDefaultStaticCase)
                            {
                                defaultHandling = BatchDefaultHandling.ReuseExisting;
                            }
                            else if (item.ReuseOrUpdateExisting == true && !string.Equals(validName, "Modal", StringComparison.OrdinalIgnoreCase))
                            {
                                defaultHandling = BatchDefaultHandling.UpdateExisting;
                            }
                            else
                            {
                                errors.Add(new BatchValidationError(
                                    i,
                                    op,
                                    $"{ConflictingExistingDefinitionErrorCode}: Load case '{validName}' already exists as a blank-model default and conflicts with requested static load case (pattern='{validPattern}', scaleFactor={item.Values[0]}). Set reuseOrUpdateExisting=true to update explicitly.",
                                    ConflictingExistingDefinitionErrorCode));
                            }
                        }

                        break;
                    }
                    case "add_load_combo":
                    {
                        var (validName, _) = ValidateLoadCombination(item.Name ?? string.Empty, item.ComboType ?? -1, item.Names ?? [], item.Values ?? []);
                        if (!batchLoadCombos.Add(validName))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Duplicate load combination '{validName}' in batch."));
                        }

                        break;
                    }
                    case "assign_point_load":
                        if (item.Flags is { Count: > 1 })
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_point_load accepts at most one optional flag ([replace]).");
                        }

                        ValidatePointLoad(item.Target ?? string.Empty, item.Ref ?? string.Empty, item.Values ?? []);
                        break;
                    case "assign_area_load":
                        if (item.Flags is { Count: > 1 })
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_area_load accepts at most one optional flag ([replace]).");
                        }

                        ValidateAreaUniformLoad(item.Target ?? string.Empty, item.Ref ?? string.Empty, item.Values ?? []);
                        break;
                    case "set_mass_source":
                        if (item.Flags is null || item.Flags.Count != 3)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "set_mass_source requires explicit flags=[elementMass, additionalMass, includeLoadPatterns] (no implicit mass-source defaults).");
                        }

                        ValidateMassSource(item.Names ?? [], item.Values ?? []);
                        if (hasMassSource)
                        {
                            errors.Add(new BatchValidationError(i, op, "Only one set_mass_source operation is allowed per batch."));
                        }

                        hasMassSource = true;
                        break;
                    default:
                        ValidatePhase4BatchStepPass1(
                            i,
                            op,
                            item,
                            errors,
                            batchMaterials,
                            batchAreas,
                            batchLoadCases,
                            batchAreaSprings,
                            batchPointSprings,
                            batchRsFunctions);
                        break;
                }
            }
            catch (EtabsMcpException exception)
            {
                errors.Add(new BatchValidationError(i, op, exception.Message));
            }

            parsed.Add(new BatchStep(i, phase, op, item, defaultHandling));
        }

        // Pass 2: cross-reference and geometry checks against session + batch definitions.
        var allMaterials = new HashSet<string>(knownMaterials, StringComparer.OrdinalIgnoreCase);
        allMaterials.UnionWith(batchMaterials);
        var allFrameSections = new HashSet<string>(knownFrameSections, StringComparer.OrdinalIgnoreCase);
        allFrameSections.UnionWith(batchFrameSections);
        var allAreaSections = new HashSet<string>(knownAreaSections, StringComparer.OrdinalIgnoreCase);
        allAreaSections.UnionWith(batchAreaSections);
        var allDiaphragms = new HashSet<string>(knownDiaphragms, StringComparer.OrdinalIgnoreCase);
        allDiaphragms.UnionWith(batchDiaphragms);
        var allPiers = new HashSet<string>(knownPiers, StringComparer.OrdinalIgnoreCase);
        allPiers.UnionWith(batchPiers);
        var allSpandrels = new HashSet<string>(knownSpandrels, StringComparer.OrdinalIgnoreCase);
        allSpandrels.UnionWith(batchSpandrels);
        var allPoints = new HashSet<string>(knownPoints, StringComparer.OrdinalIgnoreCase);
        allPoints.UnionWith(batchPoints.Keys);
        var allAreas = new HashSet<string>(knownAreas, StringComparer.OrdinalIgnoreCase);
        allAreas.UnionWith(batchAreas);
        var allLoadPatterns = new HashSet<string>(knownLoadPatterns, StringComparer.OrdinalIgnoreCase);
        allLoadPatterns.UnionWith(batchLoadPatterns);
        var allLoadCases = new HashSet<string>(knownLoadCases, StringComparer.OrdinalIgnoreCase);
        allLoadCases.UnionWith(batchLoadCases);
        allLoadCases.UnionWith(batchAutoLoadCases);
        var allFrames = new HashSet<string>(knownFrames, StringComparer.OrdinalIgnoreCase);
        allFrames.UnionWith(batchFrames);
        var allLoadCombos = new HashSet<string>(knownLoadCombos, StringComparer.OrdinalIgnoreCase);
        allLoadCombos.UnionWith(batchLoadCombos);
        var allAreaSprings = new HashSet<string>(knownAreaSprings, StringComparer.OrdinalIgnoreCase);
        allAreaSprings.UnionWith(batchAreaSprings);
        var allPointSprings = new HashSet<string>(knownPointSprings, StringComparer.OrdinalIgnoreCase);
        allPointSprings.UnionWith(batchPointSprings);
        var allRsFunctions = new HashSet<string>(knownRsFunctions, StringComparer.OrdinalIgnoreCase);
        allRsFunctions.UnionWith(batchRsFunctions);

        foreach (var step in parsed)
        {
            var item = step.Operation;
            var i = step.OriginalIndex;
            var op = step.NormalizedOp;

            switch (op)
            {
                case "add_frame_section":
                case "add_slab_section":
                case "add_wall_section":
                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allMaterials.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced material '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "add_frame":
                    if (item.Names is { Count: 2 })
                    {
                        var start = item.Names[0]?.Trim() ?? string.Empty;
                        var end = item.Names[1]?.Trim() ?? string.Empty;
                        if (start.Length > 0 && !allPoints.Contains(start))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced start point '{start}' is not defined in this session or batch."));
                        }

                        if (end.Length > 0 && !allPoints.Contains(end))
                        {
                            errors.Add(new BatchValidationError(i, op, $"Referenced end point '{end}' is not defined in this session or batch."));
                        }

                        if (start.Length > 0 && end.Length > 0
                            && batchPoints.TryGetValue(start, out var p1)
                            && batchPoints.TryGetValue(end, out var p2))
                        {
                            var dx = p2.X - p1.X;
                            var dy = p2.Y - p1.Y;
                            var dz = p2.Z - p1.Z;
                            if ((dx * dx) + (dy * dy) + (dz * dz) <= 1e-18)
                            {
                                errors.Add(new BatchValidationError(i, op, $"Frame '{item.Name?.Trim()}' has zero length between '{start}' and '{end}'."));
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allFrameSections.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced frame section '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "add_area":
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

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allAreaSections.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area section '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "assign_restraint":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allPoints.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced point '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "assign_diaphragm":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allAreas.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allDiaphragms.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced diaphragm '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "assign_pier_label":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allAreas.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allPiers.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced pier label '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "assign_spandrel_label":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allAreas.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allSpandrels.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced spandrel label '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "add_load_case":
                    if (item.Loads.HasValue && item.Loads.Value.ValueKind == System.Text.Json.JsonValueKind.Array && item.Loads.Value.GetArrayLength() > 0)
                    {
                        foreach (var load in ParseStaticLinearLoads(item.Loads.Value))
                        {
                            if (!string.Equals(load.LoadType?.Trim(), "Accel", StringComparison.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(load.LoadName)
                                && !allLoadPatterns.Contains(load.LoadName.Trim()))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{load.LoadName.Trim()}' is not defined in this session or batch."));
                            }
                        }
                    }
                    else if (!IsModalLoadCaseOperation(item) && !string.IsNullOrWhiteSpace(item.Ref) && !allLoadPatterns.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "add_load_combo":
                    if (item.Names is not null)
                    {
                        foreach (var caseName in item.Names)
                        {
                            if (!string.IsNullOrWhiteSpace(caseName) && !allLoadCases.Contains(caseName.Trim()))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Referenced load case '{caseName.Trim()}' is not defined in this session or batch."));
                            }
                        }
                    }

                    break;
                case "assign_point_load":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allPoints.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced point '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allLoadPatterns.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "assign_area_load":
                    if (!string.IsNullOrWhiteSpace(item.Target) && !allAreas.Contains(item.Target.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced area '{item.Target.Trim()}' is not defined in this session or batch."));
                    }

                    if (!string.IsNullOrWhiteSpace(item.Ref) && !allLoadPatterns.Contains(item.Ref.Trim()))
                    {
                        errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{item.Ref.Trim()}' is not defined in this session or batch."));
                    }

                    break;
                case "set_mass_source":
                    if (item.Names is not null)
                    {
                        foreach (var pattern in item.Names)
                        {
                            if (!string.IsNullOrWhiteSpace(pattern) && !allLoadPatterns.Contains(pattern.Trim()))
                            {
                                errors.Add(new BatchValidationError(i, op, $"Referenced load pattern '{pattern.Trim()}' is not defined in this session or batch."));
                            }
                        }
                    }

                    break;
                default:
                    ValidatePhase4BatchStepPass2(
                        i,
                        op,
                        item,
                        errors,
                        allFrameSections,
                        allAreaSections,
                        allPoints,
                        allFrames,
                        allAreas,
                        allLoadPatterns,
                        allLoadCases,
                        allLoadCombos,
                        allAreaSprings,
                        allPointSprings,
                        allRsFunctions);
                    break;
            }
        }

        var ordered = parsed
            .OrderBy(step => step.Phase)
            .ThenBy(step => step.OriginalIndex)
            .ToArray();

        return new BatchPlan(ordered, errors);
    }

    private static int GetDependencyPhase(string op) => op switch
    {
        "add_material" or "set_material_properties" or "add_diaphragm" or "add_pier_label" or "add_spandrel_label" or "add_group" => 0,
        "add_frame_section" or "add_slab_section" or "add_wall_section" or "add_area_spring" or "add_point_spring" => 1,
        "set_concrete_rebar_beam" or "set_concrete_rebar_column" or "add_stories" or "add_grid_system" => 2,
        "add_point" or "set_grid_lines" => 3,
        "add_frame" or "add_area" or "add_area_opening" => 4,
        "assign_restraint" or "assign_diaphragm" or "assign_pier_label" or "assign_spandrel_label"
            or "assign_frame_modifiers" or "assign_area_modifiers" or "assign_frame_local_axes"
            or "assign_area_spring" or "assign_point_spring" or "set_area_auto_mesh"
            or "set_area_opening" or "remove_area_opening" or "assign_group" => 5,
        "add_load_pattern" or "add_response_spectrum_function" => 6,
        "set_auto_seismic" or "set_modal_case" => 7,
        "add_load_case" or "add_response_spectrum_case" => 8,
        "add_load_combo" => 9,
        "assign_point_load" or "assign_area_load" or "assign_frame_distributed_load"
            or "set_mass_source" or "set_pdelta_options" or "set_design_code" => 10,
        "set_design_combos" or "set_concrete_design_preference"
            or "set_concrete_design_overwrite" or "reset_concrete_design_overwrite" => 11,
        "delete_load_case" or "delete_group" or "cleanup_unused_definitions" => 12,
        _ => -1
    };

    private static List<(int OriginalIndex, BatchModelOperation? Operation)> ExpandDeclarativeOperations(
        IReadOnlyList<BatchModelOperation> operations,
        List<BatchValidationError> errors)
    {
        var expanded = new List<(int OriginalIndex, BatchModelOperation? Operation)>(operations.Count);

        for (var i = 0; i < operations.Count; i++)
        {
            var item = operations[i];
            if (item is null)
            {
                expanded.Add((i, null));
                continue;
            }

            var op = item.Op?.Trim().ToLowerInvariant() ?? string.Empty;
            var remainingBudget = MaxExpandedBatchOperations - expanded.Count;

            try
            {
                switch (op)
                {
                    case "add_point_grid":
                    {
                        var prefix = Name(item.Name ?? string.Empty);
                        var xs = ValidateCoordinateAxis(item.Xs, "xs");
                        var ys = ValidateCoordinateAxis(item.Ys, "ys");
                        var zs = ValidateCoordinateAxis(item.Zs, "zs");
                        var count = checked((long)xs.Count * ys.Count * zs.Count);
                        EnsureExpansionBudget(count, remainingBudget, op);

                        for (var iz = 0; iz < zs.Count; iz++)
                        for (var iy = 0; iy < ys.Count; iy++)
                        for (var ix = 0; ix < xs.Count; ix++)
                        {
                            expanded.Add((i, BatchModelOperation.AddPoint($"{prefix}_{ix}_{iy}_{iz}", xs[ix], ys[iy], zs[iz])));
                        }

                        break;
                    }
                    case "add_frame_grid":
                    {
                        var prefix = Name(item.Name ?? string.Empty);
                        var pointPrefix = Name(item.Target ?? string.Empty);
                        var section = Name(item.Ref ?? string.Empty);
                        var orientation = item.Type?.Trim().ToLowerInvariant() ?? string.Empty;
                        var (nx, ny, zStart, zEnd) = ValidateGridBounds(item.Grid, op);

                        switch (orientation)
                        {
                            case "column":
                                if (zEnd <= zStart)
                                {
                                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_grid orientation='column' requires zEnd > zStart.");
                                }

                                EnsureExpansionBudget(checked((long)nx * ny * (zEnd - zStart)), remainingBudget, op);
                                for (var iz = zStart; iz < zEnd; iz++)
                                for (var iy = 0; iy < ny; iy++)
                                for (var ix = 0; ix < nx; ix++)
                                {
                                    expanded.Add((i, BatchModelOperation.AddFrame(
                                        $"{prefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix}_{iy}_{iz + 1}",
                                        section)));
                                }

                                break;
                            case "beam_x":
                                if (nx < 2)
                                {
                                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_grid orientation='beam_x' requires nx >= 2.");
                                }

                                EnsureExpansionBudget(checked((long)(nx - 1) * ny * (zEnd - zStart + 1)), remainingBudget, op);
                                for (var iz = zStart; iz <= zEnd; iz++)
                                for (var iy = 0; iy < ny; iy++)
                                for (var ix = 0; ix < nx - 1; ix++)
                                {
                                    expanded.Add((i, BatchModelOperation.AddFrame(
                                        $"{prefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix + 1}_{iy}_{iz}",
                                        section)));
                                }

                                break;
                            case "beam_y":
                                if (ny < 2)
                                {
                                    throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frame_grid orientation='beam_y' requires ny >= 2.");
                                }

                                EnsureExpansionBudget(checked((long)nx * (ny - 1) * (zEnd - zStart + 1)), remainingBudget, op);
                                for (var iz = zStart; iz <= zEnd; iz++)
                                for (var iy = 0; iy < ny - 1; iy++)
                                for (var ix = 0; ix < nx; ix++)
                                {
                                    expanded.Add((i, BatchModelOperation.AddFrame(
                                        $"{prefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix}_{iy}_{iz}",
                                        $"{pointPrefix}_{ix}_{iy + 1}_{iz}",
                                        section)));
                                }

                                break;
                            default:
                                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"add_frame_grid requires explicit type in {{'column', 'beam_x', 'beam_y'}} (got '{item.Type}').");
                        }

                        break;
                    }
                    case "add_area_grid":
                    {
                        var prefix = Name(item.Name ?? string.Empty);
                        var pointPrefix = Name(item.Target ?? string.Empty);
                        var property = Name(item.Ref ?? string.Empty);
                        var (nx, ny, zStart, zEnd) = ValidateGridBounds(item.Grid, op);
                        if (nx < 2 || ny < 2)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_area_grid requires nx >= 2 and ny >= 2.");
                        }

                        EnsureExpansionBudget(checked((long)(nx - 1) * (ny - 1) * (zEnd - zStart + 1)), remainingBudget, op);
                        for (var iz = zStart; iz <= zEnd; iz++)
                        for (var iy = 0; iy < ny - 1; iy++)
                        for (var ix = 0; ix < nx - 1; ix++)
                        {
                            expanded.Add((i, BatchModelOperation.AddArea(
                                $"{prefix}_{ix}_{iy}_{iz}",
                                [
                                    $"{pointPrefix}_{ix}_{iy}_{iz}",
                                    $"{pointPrefix}_{ix + 1}_{iy}_{iz}",
                                    $"{pointPrefix}_{ix + 1}_{iy + 1}_{iz}",
                                    $"{pointPrefix}_{ix}_{iy + 1}_{iz}"
                                ],
                                property)));
                        }

                        break;
                    }
                    case "add_frames":
                    {
                        var prefix = Name(item.Name ?? string.Empty);
                        var section = Name(item.Ref ?? string.Empty);
                        if (item.Names is null || item.Names.Count < 2 || item.Names.Count % 2 != 0)
                        {
                            throw new EtabsMcpException(ErrorCode.InvalidFilter, "add_frames requires a non-empty even-length names array of [start0, end0, start1, end1, ...].");
                        }

                        var count = item.Names.Count / 2;
                        EnsureExpansionBudget(count, remainingBudget, op);
                        for (var k = 0; k < count; k++)
                        {
                            expanded.Add((i, BatchModelOperation.AddFrame($"{prefix}_{k}", item.Names[2 * k], item.Names[2 * k + 1], section)));
                        }

                        break;
                    }
                    case "assign_restraints":
                    case "assign_restraint" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: false, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, BatchModelOperation.AssignRestraint(target, item.Flags ?? [])));
                        }

                        break;
                    }
                    case "assign_diaphragms":
                    case "assign_diaphragm" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var diaphragm = Name(item.Ref ?? string.Empty);
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: true, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, BatchModelOperation.AssignDiaphragm(target, diaphragm)));
                        }

                        break;
                    }
                    case "assign_pier_labels":
                    case "assign_pier_label" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var pier = Name(item.Ref ?? string.Empty);
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: true, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, BatchModelOperation.AssignPierLabel(target, pier)));
                        }

                        break;
                    }
                    case "assign_spandrel_labels":
                    case "assign_spandrel_label" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var spandrel = Name(item.Ref ?? string.Empty);
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: true, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, BatchModelOperation.AssignSpandrelLabel(target, spandrel)));
                        }

                        break;
                    }
                    case "assign_frame_modifiers" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: false, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, item with { Op = "assign_frame_modifiers", Target = target, Names = null }));
                        }

                        break;
                    }
                    case "assign_area_modifiers" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: true, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, item with { Op = "assign_area_modifiers", Target = target, Names = null }));
                        }

                        break;
                    }
                    case "assign_frame_local_axes" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: false, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, item with { Op = "assign_frame_local_axes", Target = target, Names = null }));
                        }

                        break;
                    }
                    case "set_concrete_design_overwrite" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: false, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, item with { Op = "set_concrete_design_overwrite", Target = target, Names = null }));
                        }

                        break;
                    }
                    case "assign_point_loads":
                    case "assign_point_load" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var pattern = Name(item.Ref ?? string.Empty);
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: false, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, new BatchModelOperation("assign_point_load", Target: target, Ref: pattern, Values: item.Values, Flags: item.Flags)));
                        }

                        break;
                    }
                    case "assign_area_loads":
                    case "assign_area_load" when string.IsNullOrWhiteSpace(item.Target) && item.Names is { Count: > 0 }:
                    {
                        var pattern = Name(item.Ref ?? string.Empty);
                        var targets = ExpandExplicitTargets(item, isAreaBayGrid: true, op, remainingBudget);
                        foreach (var target in targets)
                        {
                            expanded.Add((i, new BatchModelOperation("assign_area_load", Target: target, Ref: pattern, Values: item.Values, Flags: item.Flags)));
                        }

                        break;
                    }
                    default:
                        EnsureExpansionBudget(1, remainingBudget, op);
                        expanded.Add((i, item));
                        break;
                }
            }
            catch (EtabsMcpException exception)
            {
                errors.Add(new BatchValidationError(i, op, exception.Message));
            }
            catch (OverflowException)
            {
                errors.Add(new BatchValidationError(i, op, $"Declarative operation '{op}' exceeds maximum expanded batch limit of {MaxExpandedBatchOperations}."));
            }
        }

        return expanded;
    }

    private static IReadOnlyList<double> ValidateCoordinateAxis(IReadOnlyList<double>? coords, string axisName)
    {
        if (coords is null || coords.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"add_point_grid requires explicit non-empty '{axisName}' coordinate array.");
        }

        for (var i = 0; i < coords.Count; i++)
        {
            Finite(coords[i], axisName);
            for (var j = 0; j < i; j++)
            {
                if (Math.Abs(coords[i] - coords[j]) <= 1e-9)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"add_point_grid '{axisName}' contains duplicate coordinate {coords[i]}.");
                }
            }
        }

        return coords;
    }

    private static (int Nx, int Ny, int ZStart, int ZEnd) ValidateGridBounds(IReadOnlyList<int>? grid, string op)
    {
        if (grid is null || grid.Count != 4)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} requires explicit grid=[nx, ny, zStart, zEnd].");
        }

        var (nx, ny, zStart, zEnd) = (grid[0], grid[1], grid[2], grid[3]);
        if (nx < 1 || ny < 1 || zStart < 0 || zEnd < zStart)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} grid bounds must satisfy nx>=1, ny>=1, 0<=zStart<=zEnd.");
        }

        return (nx, ny, zStart, zEnd);
    }

    private static List<string> ExpandExplicitTargets(BatchModelOperation item, bool isAreaBayGrid, string op, int remainingBudget)
    {
        var hasNames = item.Names is { Count: > 0 };
        var hasGrid = item.Grid is not null || !string.IsNullOrWhiteSpace(item.Target);
        if (hasNames == hasGrid)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} requires either explicit 'names' OR explicit 'target' + 'grid=[nx, ny, zStart, zEnd]' (not both and not neither).");
        }

        if (hasNames)
        {
            EnsureExpansionBudget(item.Names!.Count, remainingBudget, op);
            return item.Names.Select(Name).ToList();
        }

        var prefix = Name(item.Target ?? string.Empty);
        var (nx, ny, zStart, zEnd) = ValidateGridBounds(item.Grid, op);
        var xLimit = isAreaBayGrid ? nx - 1 : nx;
        var yLimit = isAreaBayGrid ? ny - 1 : ny;
        if (xLimit < 1 || yLimit < 1)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{op} grid requires nx >= 2 and ny >= 2 for area bays.");
        }

        var count = checked((long)xLimit * yLimit * (zEnd - zStart + 1));
        EnsureExpansionBudget(count, remainingBudget, op);
        var targets = new List<string>((int)count);
        for (var iz = zStart; iz <= zEnd; iz++)
        for (var iy = 0; iy < yLimit; iy++)
        for (var ix = 0; ix < xLimit; ix++)
        {
            targets.Add($"{prefix}_{ix}_{iy}_{iz}");
        }

        return targets;
    }

    private static void EnsureExpansionBudget(long needed, int remainingBudget, string op)
    {
        if (needed > remainingBudget)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Expanded batch exceeds maximum of {MaxExpandedBatchOperations} atomic operations at '{op}'.");
        }
    }

    private static string ResolveMapped(Dictionary<string, string> map, string name)
    {
        var trimmed = Name(name);
        return map.TryGetValue(trimmed, out var actual) ? actual : trimmed;
    }

    private void ResetKnownEntities()
    {
        knownMaterials.Clear();
        knownFrameSections.Clear();
        knownAreaSections.Clear();
        knownDiaphragms.Clear();
        knownPiers.Clear();
        knownSpandrels.Clear();
        knownPoints.Clear();
        knownFrames.Clear();
        knownAreas.Clear();
        knownLoadPatterns.Clear();
        knownLoadCases.Clear();
        knownLoadCombos.Clear();
        knownAreaSprings.Clear();
        knownPointSprings.Clear();
        knownRsFunctions.Clear();

        defaultLoadPatterns.Clear();
        defaultDiaphragms.Clear();
        defaultPiers.Clear();
        defaultSpandrels.Clear();
        defaultLoadCases.Clear();
        defaultMaterials.Clear();
        defaultFrameSections.Clear();
        defaultAreaSections.Clear();
        defaultLoadCombos.Clear();
    }

    private void SeedExistingModelSymbols(ExistingModelSymbols? symbols)
    {
        if (symbols is null)
        {
            return;
        }

        foreach (var pattern in symbols.LoadPatterns)
        {
            defaultLoadPatterns[pattern.Name] = pattern;
            knownLoadPatterns.Add(pattern.Name);
        }

        foreach (var loadCase in symbols.LoadCases)
        {
            defaultLoadCases.Add(loadCase);
            knownLoadCases.Add(loadCase);
        }

        foreach (var diaphragm in symbols.Diaphragms)
        {
            defaultDiaphragms[diaphragm.Name] = diaphragm;
            knownDiaphragms.Add(diaphragm.Name);
        }

        foreach (var pier in symbols.PierLabels)
        {
            defaultPiers.Add(pier);
            knownPiers.Add(pier);
        }

        foreach (var spandrel in symbols.SpandrelLabels)
        {
            defaultSpandrels[spandrel.Name] = spandrel;
            knownSpandrels.Add(spandrel.Name);
        }

        foreach (var material in symbols.Materials)
        {
            defaultMaterials.Add(material);
            knownMaterials.Add(material);
        }

        foreach (var section in symbols.FrameSections)
        {
            defaultFrameSections.Add(section);
            knownFrameSections.Add(section);
        }

        foreach (var areaSection in symbols.AreaSections)
        {
            defaultAreaSections.Add(areaSection);
            knownAreaSections.Add(areaSection);
        }

        foreach (var combo in symbols.LoadCombinations)
        {
            defaultLoadCombos.Add(combo);
            knownLoadCombos.Add(combo);
        }
    }

    private static bool IsLoadPatternCompatible(ExistingLoadPatternSymbol existing, string requestedType, double requestedSelfWeightMultiplier) =>
        string.Equals(existing.Type, requestedType, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(existing.SelfWeightMultiplier - requestedSelfWeightMultiplier) <= 1e-9;

    private static (string Name, string MaterialType) ValidateMaterial(string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC)
    {
        name = Name(name);
        var normalizedType = ValidateEtabsEnum(type, ValidMaterialTypes, "ETABS material type");
        Positive(elasticModulusKnPerM2, nameof(elasticModulusKnPerM2));
        if (!double.IsFinite(poissonRatio) || poissonRatio is <= -1 or >= 0.5)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Poisson ratio must be between -1 and 0.5.");
        }

        Finite(thermalCoefficientPerC, nameof(thermalCoefficientPerC));
        return (name, normalizedType);
    }

    private static (string Name, string Material) ValidateFrameSection(string name, string material, double depthMeters, double widthMeters)
    {
        name = Name(name);
        material = Name(material);
        Positive(depthMeters, nameof(depthMeters));
        Positive(widthMeters, nameof(widthMeters));
        return (name, material);
    }

    private static (string Name, string Material, string ShellType) ValidateAreaSection(string name, string material, double thicknessMeters, string shellType)
    {
        name = Name(name);
        material = Name(material);
        Positive(thicknessMeters, nameof(thicknessMeters));
        var normalizedShellType = ValidateEtabsEnum(shellType, ValidShellTypes, "ETABS shell type");
        return (name, material, normalizedShellType);
    }

    private static string ValidatePoint(string name, double xMeters, double yMeters, double zMeters)
    {
        name = Name(name);
        Finite(xMeters, nameof(xMeters));
        Finite(yMeters, nameof(yMeters));
        Finite(zMeters, nameof(zMeters));
        return name;
    }

    private static (string Name, string StartPoint, string EndPoint, string Section) ValidateFrame(string name, string startPoint, string endPoint, string section) =>
        (Name(name), Name(startPoint), Name(endPoint), Name(section));

    private static (string Name, string[] Points, string Property) ValidateArea(string name, IReadOnlyList<string> pointNames, string property)
    {
        if (pointNames.Count is < 3 or > 100)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Area boundaries require 3 to 100 point names.");
        }

        var points = pointNames.Select(Name).ToArray();
        if (points.Distinct(StringComparer.OrdinalIgnoreCase).Count() != points.Length)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Area boundary point names must be unique.");
        }

        return (Name(name), points, Name(property));
    }

    private static string ValidateRestraint(string pointName, IReadOnlyList<bool> dofs)
    {
        if (dofs.Count != 6)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Restraint requires exactly six DOF flags.");
        }

        return Name(pointName);
    }

    private static (string Name, string PatternType) ValidateLoadPattern(string name, string type, double selfWeightMultiplier)
    {
        if (!double.IsFinite(selfWeightMultiplier) || selfWeightMultiplier < 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "selfWeightMultiplier must be finite and non-negative.");
        }

        var normalizedType = ValidateEtabsEnum(type, ValidLoadPatternTypes, "ETABS load pattern type");
        return (Name(name), normalizedType);
    }

    private static string ValidateEtabsEnum(string value, HashSet<string> allowedValues, string label)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || !allowedValues.Contains(trimmed))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown {label} '{trimmed}'.");
        }

        return trimmed;
    }

    private static string[] ValidateStories(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters)
    {
        if (names.Count == 0 || names.Count != heightsMeters.Count || heightsMeters.Any(value => !double.IsFinite(value) || value <= 0))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Stories require equally sized non-empty name and positive height arrays.");
        }

        var exactNames = names.Select(Name).ToArray();
        if (exactNames.Distinct(StringComparer.OrdinalIgnoreCase).Count() != exactNames.Length)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Story names must be unique.");
        }

        return exactNames;
    }

    private static (string Name, string LoadPattern) ValidateStaticLoadCase(string name, string loadPattern, double scaleFactor)
    {
        Finite(scaleFactor, nameof(scaleFactor));
        return (Name(name), Name(loadPattern));
    }

    private static (string Name, string[] Cases) ValidateLoadCombination(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors)
    {
        if (type is < 0 or > 4 || cases.Count == 0 || cases.Count != scaleFactors.Count || scaleFactors.Any(value => !double.IsFinite(value)))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Combination type must be 0-4 and cases/scales must be equally sized finite arrays.");
        }

        return (Name(name), cases.Select(Name).ToArray());
    }

    private static string[] ValidateMassSource(IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers)
    {
        if (patterns.Count != multipliers.Count || multipliers.Any(value => !double.IsFinite(value)))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Mass-source patterns and multipliers must be equally sized finite arrays.");
        }

        return patterns.Select(Name).ToArray();
    }

    private static (string PointName, string Pattern) ValidatePointLoad(string pointName, string pattern, IReadOnlyList<double> vector)
    {
        if (vector.Count != 6 || vector.Any(value => !double.IsFinite(value)))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Point load requires six finite canonical kN/kN-m values.");
        }

        return (Name(pointName), Name(pattern));
    }

    private static (string AreaName, string Pattern) ValidateAreaUniformLoad(string areaName, string pattern, IReadOnlyList<double> vector)
    {
        if (vector.Count != 1 || !double.IsFinite(vector[0]) || vector[0] <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Area uniform load requires one positive finite canonical kN/m2 magnitude in Global-Z-down direction.");
        }

        return (Name(areaName), Name(pattern));
    }

    private static string Name(string value) { var result = ModelNameFilter.Normalize(value); if (result.Length == 0 || result.Contains('*') || result.Contains('?')) throw new EtabsMcpException(ErrorCode.InvalidFilter, "Names must be exact and non-empty."); return value.Trim(); }
    private static void Positive(double value, string name) { if (!double.IsFinite(value) || value <= 0) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{name} must be finite and positive."); }
    private static void Finite(double value, string name) { if (!double.IsFinite(value)) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"{name} must be finite."); }
    private void DemandCreationModel()
    {
        DemandEditableSession();
        if (creationModelInstanceId is null || !string.Equals(creationModelInstanceId, session.Snapshot.ModelInstanceId, StringComparison.Ordinal))
            throw new EtabsMcpException(ErrorCode.InvalidSessionState, "Direct definition tools require the currently open model to be created by create_model in this server session.");
    }

    private void DemandEditableSession()
    {
        if (session.Snapshot.MutationStateUncertain)
        {
            throw new EtabsMcpException(ErrorCode.UncertainMutationState, "A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state before editing.");
        }

        if (session.Snapshot.State is not (EtabsMcp.Domain.Session.SessionConnectionState.Connected or EtabsMcp.Domain.Session.SessionConnectionState.ModelOpen))
        {
            throw new EtabsMcpException(ErrorCode.InvalidSessionState, "Model editing is not valid while analysis or design is running.");
        }
    }

    private enum BatchDefaultHandling
    {
        CreateNew,
        ReuseExisting,
        UpdateExisting
    }

    private sealed record BatchStep(
        int OriginalIndex,
        int Phase,
        string NormalizedOp,
        BatchModelOperation Operation,
        BatchDefaultHandling DefaultHandling = BatchDefaultHandling.CreateNew);

    private sealed record BatchPlan(IReadOnlyList<BatchStep> OrderedSteps, IReadOnlyList<BatchValidationError> Errors);
}
