using System.Diagnostics;
using System.Runtime.InteropServices;
using ETABSv1;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Units;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway(EtabsMcpConfiguration? configuration = null, SessionStateMachine? session = null) : IEtabsGateway, IEtabsModelReader, IEtabsModelMetadataReader, IEtabsGeometryReader, IEtabsDefinitionsReader, IEtabsLoadAssignmentReader, IEtabsAnalysisGateway, IEtabsDesignGateway, IEtabsResultsGateway, IEtabsModelEditor, IEtabsChangeGateway, IAsyncDisposable
{
    private static readonly TimeSpan FastCallTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan AnalysisTimeout = TimeSpan.FromHours(2);
    private static readonly TimeSpan ShutdownDisconnectTimeout = TimeSpan.FromSeconds(3);

    private readonly EtabsOperationQueue queue = new(
        onAbandonedMutation: session is null ? null : _ => session.MarkMutationUncertain());
    private readonly int maxNativeResultRows = configuration?.MaxNativeResultRows ?? EtabsMcpConfiguration.DefaultMaxNativeResultRows;
    private EtabsReadStrategy readStrategy = configuration?.ReadStrategy ?? EtabsReadStrategyResolver.Resolve(null);
    private cOAPI? api;
    private bool startedByGateway;
    private int? attachedProcessId;
    private DateTimeOffset? attachedProcessStartTimeUtc;
    private int disposedFlag;

    internal QueueDisposalDiagnostics? LastQueueDisposal => queue.LastDisposal;
    internal bool LastDisconnectTimedOutOrFailed { get; private set; }
    internal TimeSpan? ReadTimeoutOverride { get; set; }
    internal EtabsReadStrategy ReadStrategy
    {
        get => readStrategy;
        set => readStrategy = value;
    }

    public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            EnsureDisconnected();
            cHelper helper = new Helper();
            try
            {
                api = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject")
                    ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "ETABS returned no API object.");
                RequireSuccess("ApplicationStart", api.ApplicationStart());
                startedByGateway = true;
                return ReadConnectionInfo();
            }
            finally
            {
                ReleaseTemporaryComReference(helper);
            }
        }, StartTimeout, EtabsOperationKind.Lifecycle, cancellationToken);

    public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) =>
        AttachAsync(null, null, cancellationToken);

    public async Task<EtabsConnectionInfo> AttachAsync(int? processId, DateTimeOffset? expectedStartTimeUtc = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await queue.InvokeAsync(() =>
            {
                EnsureDisconnected();
                cHelper helper = new Helper();
                try
                {
                    if (processId.HasValue)
                    {
                        var target = ValidateExplicitAttachTarget(processId.Value, expectedStartTimeUtc, InspectProcessById);
                        api = helper.GetObjectProcess("CSI.ETABS.API.ETABSObject", target.ProcessId)
                            ?? throw new EtabsMcpException(
                                ErrorCode.AttachFailed,
                                $"Could not attach to ETABS PID {target.ProcessId}. Verify ETABS 22 is responsive and running at the same privilege level.");

                        try
                        {
                            VerifyAttachedProcessIdentity(target.ProcessId, target.StartTimeUtc, InspectProcessById);
                        }
                        catch
                        {
                            ReleaseApi();
                            throw;
                        }

                        startedByGateway = false;
                        attachedProcessId = target.ProcessId;
                        attachedProcessStartTimeUtc = target.StartTimeUtc;
                        return ReadConnectionInfo(target.ProcessId, target.StartTimeUtc);
                    }

                    var running = DescribeRunningEtabsProcesses();
                    EnsureSingleRunningInstance(running);
                    api = helper.GetObject("CSI.ETABS.API.ETABSObject")
                        ?? throw new EtabsMcpException(ErrorCode.AttachFailed, "No running ETABS API object was available.");
                    startedByGateway = false;
                    if (running.Count == 1)
                    {
                        attachedProcessId = running[0].ProcessId;
                        attachedProcessStartTimeUtc = running[0].StartTimeUtc;
                    }

                    return ReadConnectionInfo(attachedProcessId, attachedProcessStartTimeUtc);
                }
                finally
                {
                    ReleaseTemporaryComReference(helper);
                }
            }, FastCallTimeout, EtabsOperationKind.Lifecycle, cancellationToken).ConfigureAwait(false);
        }
        catch (EtabsMcpException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                processId.HasValue
                    ? $"Could not attach to ETABS PID {processId.Value}. Verify the PID is a running ETABS 22 instance with matching permissions."
                    : "Could not attach to a running ETABS instance. Verify ETABS 22 is open and responsive.");
        }
    }

    public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (api is null)
            {
                return false;
            }

            if (attachedProcessId.HasValue
                && !IsTrackedProcessStillAlive(attachedProcessId.Value, attachedProcessStartTimeUtc, InspectProcessById))
            {
                ReleaseApi();
                return false;
            }

            try
            {
                string version = string.Empty;
                double versionNumber = 0;
                return api.SapModel.GetVersion(ref version, ref versionNumber) == 0;
            }
            catch (COMException)
            {
                ReleaseApi();
                return false;
            }
            catch (InvalidComObjectException)
            {
                ReleaseApi();
                return false;
            }
        }, FastCallTimeout, cancellationToken);

    /// <summary>
    /// Test-only diagnostic accessor for the currently-selected result output
    /// cases/combinations. Not exposed through any MCP tool; it exists solely
    /// so a live integration test can prove that <see cref="ReadWithOutputSelection{T}"/>
    /// restores the caller's prior selection instead of leaving it overwritten,
    /// on both the success path and the failed-selection path.
    /// </summary>
    internal Task<OutputSelectionSnapshot> DebugCaptureOutputSelectionAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() => CaptureOutputSelection(RequireModel()), FastCallTimeout, cancellationToken);

    /// <summary>
    /// Test-only diagnostic mutator for the result output selection, paired with
    /// <see cref="DebugCaptureOutputSelectionAsync"/>. Not exposed through any MCP
    /// tool. It exists so a live integration test can establish a known baseline
    /// selection before provoking a failure, and put the attached session's own
    /// selection back during teardown. Production result reads must go through
    /// <see cref="ReadWithOutputSelection{T}"/>, which restores automatically.
    /// </summary>
    internal Task DebugApplyOutputSelectionAsync(
        IReadOnlyList<string> cases,
        IReadOnlyList<string> combinations,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            ApplyOutputSelection(RequireModel(), cases, combinations);
            return true;
        }, FastCallTimeout, cancellationToken);

    /// <summary>
    /// Test-only direct SapModel hook for simulating out-of-band ETABS GUI edits
    /// on the server-started disposable instance without invoking MCP revision tracking
    /// or touching any other ETABS instance via ROT.
    /// </summary>
    internal Task DebugMutateModelDirectAsync(
        Action<cSapModel> mutate,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            mutate(RequireModel());
            return true;
        }, AnalysisTimeout, EtabsOperationKind.ReadOnly, cancellationToken);

    public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (api is null)
            {
                throw new EtabsMcpException(ErrorCode.InvalidSessionState, "No ETABS API connection is active.");
            }

            RequireSuccess("File.OpenFile", api.SapModel.File.OpenFile(path));
            return true;
        }, StartTimeout, EtabsOperationKind.Lifecycle, cancellationToken);

    public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (api is null)
            {
                throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS API connection is active.");
            }

            var count = 0;
            string[] names = [];
            bool[] selected = [];
            RequireSuccess("Analyze.GetRunCaseFlag", api.SapModel.Analyze.GetRunCaseFlag(ref count, ref names, ref selected));
            var available = names.Take(count).Select(ModelTextSanitizer.Sanitize).ToArray();
            var selectedCases = Enumerable.Range(0, count).Where(index => selected[index]).Select(index => available[index]).ToArray();
            var warnings = selectedCases.Length == 0 ? new[] { "No analysis cases are selected to run." } : [];
            return new AnalysisValidationInfo(api.SapModel.GetModelIsLocked(), selectedCases, available, warnings);
        }, FastCallTimeout, cancellationToken);

    public Task RunAnalysisAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (api is null)
            {
                throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS API connection is active.");
            }

            RequireSuccess("Analyze.RunAnalysis", api.SapModel.Analyze.RunAnalysis());
            return true;
        }, AnalysisTimeout, EtabsOperationKind.Mutating, cancellationToken, cancelOnlyWhileQueued: true);

    public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var returnCode = designType switch
            {
                "concrete" => model.DesignConcrete.StartDesign(),
                "steel" => model.DesignSteel.StartDesign(),
                _ => throw new EtabsMcpException(ErrorCode.InvalidDesignType, "designType must be exactly 'concrete' or 'steel'.")
            };
            RequireSuccess(designType == "concrete" ? "DesignConcrete.StartDesign" : "DesignSteel.StartDesign", returnCode);
            return true;
        }, AnalysisTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            return designType switch
            {
                "concrete" => model.DesignConcrete.GetResultsAvailable(),
                "steel" => model.DesignSteel.GetResultsAvailable(),
                _ => throw new EtabsMcpException(ErrorCode.InvalidDesignType, "designType must be exactly 'concrete' or 'steel'.")
            };
        }, FastCallTimeout, cancellationToken);

    public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<SteelDesignSummary>>(() =>
        {
            var model = RequireModel();
            var (queryName, itemType) = ResolveDesignQueryTarget(frameName);
            var count = 0;
            string[] frameNames = [], designSections = [], statuses = [], pmmCombos = [], majorShearCombos = [], minorShearCombos = [];
            eFrameDesignOrientation[] frameTypes = [];
            double[] pmmRatios = [], axialRatios = [], majorMomentRatios = [], minorMomentRatios = [], majorShearRatios = [], minorShearRatios = [];
            RequireResultSuccess("DesignSteel.GetSummaryResults_3", model.DesignSteel.GetSummaryResults_3(queryName, ref count,
                ref frameNames, ref frameTypes, ref designSections, ref statuses, ref pmmCombos, ref pmmRatios, ref axialRatios,
                ref majorMomentRatios, ref minorMomentRatios, ref majorShearCombos, ref majorShearRatios, ref minorShearCombos,
                ref minorShearRatios, itemType));
            RequireAlignedResultArrays("DesignSteel.GetSummaryResults_3", count, frameNames, frameTypes, designSections, statuses,
                pmmCombos, pmmRatios, axialRatios, majorMomentRatios, minorMomentRatios, majorShearCombos, majorShearRatios,
                minorShearCombos, minorShearRatios);

            return ProjectResultRows("DesignSteel.GetSummaryResults_3", count, index => new SteelDesignSummary(
                ModelTextSanitizer.PreserveIdentifier(frameNames[index]), frameTypes[index].ToString(), ModelTextSanitizer.PreserveIdentifier(designSections[index]),
                ModelTextSanitizer.SanitizeDisplayText(statuses[index]), ModelTextSanitizer.PreserveIdentifier(pmmCombos[index]), new(pmmRatios[index], "ratio"),
                new(axialRatios[index], "ratio"), new(majorMomentRatios[index], "ratio"), new(minorMomentRatios[index], "ratio"),
                ModelTextSanitizer.PreserveIdentifier(majorShearCombos[index]), new(majorShearRatios[index], "ratio"),
                ModelTextSanitizer.PreserveIdentifier(minorShearCombos[index]), new(minorShearRatios[index], "ratio"), true));
        }, FastCallTimeout, cancellationToken);

    public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ConcreteBeamDesignSummary>>(() =>
        {
            var model = RequireModel();
            var (queryName, itemType) = ResolveDesignQueryTarget(frameName);
            ReadPresentUnits(model, out _, out var length);
            var count = 0;
            string[] frameNames = [], topCombos = [], bottomCombos = [], majorShearCombos = [], torsionLongitudinalCombos = [], torsionTotalCombos = [], errors = [], warnings = [];
            double[] locations = [], topAreas = [], topAreasRequired = [], topAreasMinimum = [], topAreasProvided = [], bottomAreas = [], bottomAreasRequired = [], bottomAreasMinimum = [], bottomAreasProvided = [], majorShearAreas = [], majorShearAreasRequired = [], majorShearAreasMinimum = [], majorShearAreasProvided = [], torsionLongitudinalAreas = [], torsionTotalAreas = [];
            RequireResultSuccess("DesignConcrete.GetSummaryResultsBeam_2", model.DesignConcrete.GetSummaryResultsBeam_2(queryName, ref count,
                ref frameNames, ref locations, ref topCombos, ref topAreas, ref topAreasRequired, ref topAreasMinimum, ref topAreasProvided,
                ref bottomCombos, ref bottomAreas, ref bottomAreasRequired, ref bottomAreasMinimum, ref bottomAreasProvided,
                ref majorShearCombos, ref majorShearAreas, ref majorShearAreasRequired, ref majorShearAreasMinimum, ref majorShearAreasProvided,
                ref torsionLongitudinalCombos, ref torsionLongitudinalAreas, ref torsionTotalCombos, ref torsionTotalAreas, ref errors, ref warnings,
                itemType));
            RequireAlignedResultArrays("DesignConcrete.GetSummaryResultsBeam_2", count, frameNames, locations, topCombos, topAreas, topAreasRequired,
                topAreasMinimum, topAreasProvided, bottomCombos, bottomAreas, bottomAreasRequired, bottomAreasMinimum, bottomAreasProvided,
                majorShearCombos, majorShearAreas, majorShearAreasRequired, majorShearAreasMinimum, majorShearAreasProvided,
                torsionLongitudinalCombos, torsionLongitudinalAreas, torsionTotalCombos, torsionTotalAreas, errors, warnings);
            DemandResultRowBudget("DesignConcrete.GetSummaryResultsBeam_2", count, maxNativeResultRows);

            return MapConcreteBeamDesignSummaries(count, length, frameNames, locations, topCombos, topAreas, topAreasRequired,
                topAreasMinimum, topAreasProvided, bottomCombos, bottomAreas, bottomAreasRequired, bottomAreasMinimum, bottomAreasProvided,
                majorShearCombos, majorShearAreas, majorShearAreasRequired, majorShearAreasMinimum, majorShearAreasProvided,
                torsionLongitudinalCombos, torsionLongitudinalAreas, torsionTotalCombos, torsionTotalAreas, errors, warnings);
        }, FastCallTimeout, cancellationToken);

    public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ConcreteColumnDesignSummary>>(() =>
        {
            var model = RequireModel();
            var (queryName, itemType) = ResolveDesignQueryTarget(frameName);
            ReadPresentUnits(model, out _, out var length);
            var count = 0;
            string[] frameNames = [], pmmCombos = [], majorShearCombos = [], minorShearCombos = [], errors = [], warnings = [];
            int[] designOptions = [];
            double[] locations = [], pmmAreas = [], pmmRatios = [], majorShearAreas = [], minorShearAreas = [];
            RequireResultSuccess("DesignConcrete.GetSummaryResultsColumn", model.DesignConcrete.GetSummaryResultsColumn(queryName, ref count,
                ref frameNames, ref designOptions, ref locations, ref pmmCombos, ref pmmAreas, ref pmmRatios, ref majorShearCombos,
                ref majorShearAreas, ref minorShearCombos, ref minorShearAreas, ref errors, ref warnings, itemType));
            RequireAlignedResultArrays("DesignConcrete.GetSummaryResultsColumn", count, frameNames, designOptions, locations, pmmCombos,
                pmmAreas, pmmRatios, majorShearCombos, majorShearAreas, minorShearCombos, minorShearAreas, errors, warnings);
            DemandResultRowBudget("DesignConcrete.GetSummaryResultsColumn", count, maxNativeResultRows);

            return MapConcreteColumnDesignSummaries(count, length, frameNames, designOptions, locations, pmmCombos, pmmAreas, pmmRatios,
                majorShearCombos, majorShearAreas, minorShearCombos, minorShearAreas, errors, warnings);
        }, FastCallTimeout, cancellationToken);

    private static (string QueryName, eItemType ItemType) ResolveDesignQueryTarget(string? frameName) =>
        string.IsNullOrWhiteSpace(frameName)
            ? ("All", eItemType.Group)
            : (frameName, eItemType.Objects);

    private static IReadOnlyList<ConcreteBeamDesignSummary> MapConcreteBeamDesignSummaries(
        int count,
        eLength length,
        string[] frameNames,
        double[] locations,
        string[] topCombos,
        double[] topAreas,
        double[] topAreasRequired,
        double[] topAreasMinimum,
        double[] topAreasProvided,
        string[] bottomCombos,
        double[] bottomAreas,
        double[] bottomAreasRequired,
        double[] bottomAreasMinimum,
        double[] bottomAreasProvided,
        string[] majorShearCombos,
        double[] majorShearAreas,
        double[] majorShearAreasRequired,
        double[] majorShearAreasMinimum,
        double[] majorShearAreasProvided,
        string[] torsionLongitudinalCombos,
        double[] torsionLongitudinalAreas,
        string[] torsionTotalCombos,
        double[] torsionTotalAreas,
        string[] errors,
        string[] warnings) =>
        Enumerable.Range(0, count).Select(index => new ConcreteBeamDesignSummary(
            ModelTextSanitizer.PreserveIdentifier(frameNames[index]), CanonicalLength(locations[index], length), ModelTextSanitizer.PreserveIdentifier(topCombos[index]),
            CanonicalArea(topAreas[index], length), CanonicalArea(topAreasRequired[index], length), CanonicalArea(topAreasMinimum[index], length), CanonicalArea(topAreasProvided[index], length),
            ModelTextSanitizer.PreserveIdentifier(bottomCombos[index]), CanonicalArea(bottomAreas[index], length), CanonicalArea(bottomAreasRequired[index], length), CanonicalArea(bottomAreasMinimum[index], length), CanonicalArea(bottomAreasProvided[index], length),
            ModelTextSanitizer.PreserveIdentifier(majorShearCombos[index]), CanonicalAreaPerLength(majorShearAreas[index], length), CanonicalAreaPerLength(majorShearAreasRequired[index], length), CanonicalAreaPerLength(majorShearAreasMinimum[index], length), CanonicalAreaPerLength(majorShearAreasProvided[index], length),
            ModelTextSanitizer.PreserveIdentifier(torsionLongitudinalCombos[index]), CanonicalArea(torsionLongitudinalAreas[index], length),
            ModelTextSanitizer.PreserveIdentifier(torsionTotalCombos[index]), CanonicalAreaPerLength(torsionTotalAreas[index], length),
            ModelTextSanitizer.SanitizeDisplayText(errors[index]), ModelTextSanitizer.SanitizeDisplayText(warnings[index]), true)).ToArray();

    private static IReadOnlyList<ConcreteColumnDesignSummary> MapConcreteColumnDesignSummaries(
        int count,
        eLength length,
        string[] frameNames,
        int[] designOptions,
        double[] locations,
        string[] pmmCombos,
        double[] pmmAreas,
        double[] pmmRatios,
        string[] majorShearCombos,
        double[] majorShearAreas,
        string[] minorShearCombos,
        double[] minorShearAreas,
        string[] errors,
        string[] warnings) =>
        Enumerable.Range(0, count).Select(index => new ConcreteColumnDesignSummary(
            ModelTextSanitizer.PreserveIdentifier(frameNames[index]), designOptions[index], CanonicalLength(locations[index], length),
            ModelTextSanitizer.PreserveIdentifier(pmmCombos[index]), CanonicalArea(pmmAreas[index], length), new(pmmRatios[index], "ratio"),
            ModelTextSanitizer.PreserveIdentifier(majorShearCombos[index]), CanonicalAreaPerLength(majorShearAreas[index], length),
            ModelTextSanitizer.PreserveIdentifier(minorShearCombos[index]), CanonicalAreaPerLength(minorShearAreas[index], length),
            ModelTextSanitizer.SanitizeDisplayText(errors[index]), ModelTextSanitizer.SanitizeDisplayText(warnings[index]), true)).ToArray();

    public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(
        IReadOnlyList<string> cases,
        IReadOnlyList<string> combinations,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<BaseReactionResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0;
                string[] loadCases = [], stepTypes = [];
                double[] stepNumbers = [], fx = [], fy = [], fz = [], mx = [], my = [], mz = [];
                double gx = 0, gy = 0, gz = 0;
                RequireResultSuccess("Results.BaseReact", model.Results.BaseReact(ref count, ref loadCases, ref stepTypes, ref stepNumbers,
                    ref fx, ref fy, ref fz, ref mx, ref my, ref mz, ref gx, ref gy, ref gz));
                return ProjectResultRows("Results.BaseReact", count, index => MapBaseReactionRow(
                    index, force, length, loadCases, stepTypes, stepNumbers, fx, fy, fz, mx, my, mz, gx, gy, gz));
            });
        }, FastCallTimeout, cancellationToken);

    internal static BaseReactionResult[] MapBaseReactions(
        int count, eForce force, eLength length,
        string[] loadCases, string[] stepTypes, double[] stepNumbers,
        double[] fx, double[] fy, double[] fz, double[] mx, double[] my, double[] mz,
        double gx, double gy, double gz) =>
        ProjectResultRows("Results.BaseReact", count, int.MaxValue, index => MapBaseReactionRow(
            index, force, length, loadCases, stepTypes, stepNumbers, fx, fy, fz, mx, my, mz, gx, gy, gz));

    private static BaseReactionResult MapBaseReactionRow(
        int index, eForce force, eLength length,
        string[] loadCases, string[] stepTypes, double[] stepNumbers,
        double[] fx, double[] fy, double[] fz, double[] mx, double[] my, double[] mz,
        double gx, double gy, double gz) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(loadCases[index]), ModelTextSanitizer.SanitizeDisplayText(stepTypes[index]), stepNumbers[index],
            CanonicalForce(fx[index], force), CanonicalForce(fy[index], force), CanonicalForce(fz[index], force),
            CanonicalMoment(mx[index], force, length), CanonicalMoment(my[index], force, length), CanonicalMoment(mz[index], force, length),
            CanonicalLength(gx, length), CanonicalLength(gy, length), CanonicalLength(gz, length));

    public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(
        string pointName,
        IReadOnlyList<string> cases,
        IReadOnlyList<string> combinations,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<JointDisplacementResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out _, out var length);
                var count = 0;
                string[] objects = [], elements = [], loadCases = [], stepTypes = [];
                double[] stepNumbers = [], u1 = [], u2 = [], u3 = [], r1 = [], r2 = [], r3 = [];
                RequireResultSuccess("Results.JointDispl", model.Results.JointDispl(pointName, eItemTypeElm.ObjectElm, ref count,
                    ref objects, ref elements, ref loadCases, ref stepTypes, ref stepNumbers,
                    ref u1, ref u2, ref u3, ref r1, ref r2, ref r3));
                return ProjectResultRows("Results.JointDispl", count, index => MapJointDisplacementRow(
                    index, length, objects, elements, loadCases, stepTypes, stepNumbers, u1, u2, u3, r1, r2, r3));
            });
        }, FastCallTimeout, cancellationToken);

    internal static JointDisplacementResult[] MapJointDisplacements(
        int count, eLength length,
        string[] objects, string[] elements, string[] loadCases, string[] stepTypes, double[] stepNumbers,
        double[] u1, double[] u2, double[] u3, double[] r1, double[] r2, double[] r3) =>
        ProjectResultRows("Results.JointDispl", count, int.MaxValue, index => MapJointDisplacementRow(
            index, length, objects, elements, loadCases, stepTypes, stepNumbers, u1, u2, u3, r1, r2, r3));

    private static JointDisplacementResult MapJointDisplacementRow(
        int index, eLength length,
        string[] objects, string[] elements, string[] loadCases, string[] stepTypes, double[] stepNumbers,
        double[] u1, double[] u2, double[] u3, double[] r1, double[] r2, double[] r3) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(objects[index]), ModelTextSanitizer.PreserveIdentifier(elements[index]),
            ModelTextSanitizer.PreserveIdentifier(loadCases[index]), ModelTextSanitizer.SanitizeDisplayText(stepTypes[index]), stepNumbers[index],
            CanonicalLength(u1[index], length), CanonicalLength(u2[index], length), CanonicalLength(u3[index], length),
            new CanonicalValue(r1[index], "rad"), new CanonicalValue(r2[index], "rad"), new CanonicalValue(r3[index], "rad"));

    public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<JointReactionResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] objects = [], elements = [], loadCases = [], stepTypes = [];
                double[] steps = [], f1 = [], f2 = [], f3 = [], m1 = [], m2 = [], m3 = [];
                RequireResultSuccess("Results.JointReact", model.Results.JointReact(pointName, eItemTypeElm.ObjectElm, ref count,
                    ref objects, ref elements, ref loadCases, ref stepTypes, ref steps, ref f1, ref f2, ref f3, ref m1, ref m2, ref m3));
                return ProjectResultRows("Results.JointReact", count, i => MapJointReactionRow(
                    i, force, length, objects, elements, loadCases, stepTypes, steps, f1, f2, f3, m1, m2, m3));
            });
        }, FastCallTimeout, cancellationToken);

    internal static JointReactionResult[] MapJointReactions(
        int count, eForce force, eLength length,
        string[] objects, string[] elements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] f1, double[] f2, double[] f3, double[] m1, double[] m2, double[] m3) =>
        ProjectResultRows("Results.JointReact", count, int.MaxValue, i => MapJointReactionRow(
            i, force, length, objects, elements, loadCases, stepTypes, steps, f1, f2, f3, m1, m2, m3));

    private static JointReactionResult MapJointReactionRow(
        int i, eForce force, eLength length,
        string[] objects, string[] elements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] f1, double[] f2, double[] f3, double[] m1, double[] m2, double[] m3) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(objects[i]), ModelTextSanitizer.PreserveIdentifier(elements[i]), ModelTextSanitizer.PreserveIdentifier(loadCases[i]),
            ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), steps[i], CanonicalForce(f1[i], force), CanonicalForce(f2[i], force), CanonicalForce(f3[i], force),
            CanonicalMoment(m1[i], force, length), CanonicalMoment(m2[i], force, length), CanonicalMoment(m3[i], force, length));

    public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<FrameForceResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] objects = [], elements = [], loadCases = [], stepTypes = [];
                double[] objectStations = [], elementStations = [], steps = [], p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
                RequireResultSuccess("Results.FrameForce", model.Results.FrameForce(frameName, eItemTypeElm.ObjectElm, ref count,
                    ref objects, ref objectStations, ref elements, ref elementStations, ref loadCases, ref stepTypes, ref steps,
                    ref p, ref v2, ref v3, ref t, ref m2, ref m3));
                return ProjectResultRows("Results.FrameForce", count, i => MapFrameForceRow(
                    i, force, length, objects, objectStations, elements, elementStations, loadCases, stepTypes, steps, p, v2, v3, t, m2, m3));
            });
        }, FastCallTimeout, cancellationToken);

    internal static FrameForceResult[] MapFrameForces(
        int count, eForce force, eLength length,
        string[] objects, double[] objectStations, string[] elements, double[] elementStations,
        string[] loadCases, string[] stepTypes, double[] steps,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        ProjectResultRows("Results.FrameForce", count, int.MaxValue, i => MapFrameForceRow(
            i, force, length, objects, objectStations, elements, elementStations, loadCases, stepTypes, steps, p, v2, v3, t, m2, m3));

    private static FrameForceResult MapFrameForceRow(
        int i, eForce force, eLength length,
        string[] objects, double[] objectStations, string[] elements, double[] elementStations,
        string[] loadCases, string[] stepTypes, double[] steps,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(objects[i]), CanonicalLength(objectStations[i], length),
            ModelTextSanitizer.PreserveIdentifier(elements[i]), CanonicalLength(elementStations[i], length), ModelTextSanitizer.PreserveIdentifier(loadCases[i]),
            ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), steps[i], CanonicalForce(p[i], force), CanonicalForce(v2[i], force), CanonicalForce(v3[i], force),
            CanonicalMoment(t[i], force, length), CanonicalMoment(m2[i], force, length), CanonicalMoment(m3[i], force, length));

    public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<AreaForceResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] objects = [], elements = [], pointElements = [], loadCases = [], stepTypes = [];
                double[] steps = [], f11 = [], f22 = [], f12 = [], fMax = [], fMin = [], fAngle = [], fVm = [], m11 = [], m22 = [], m12 = [], mMax = [], mMin = [], mAngle = [], v13 = [], v23 = [], vMax = [], vAngle = [];
                RequireResultSuccess("Results.AreaForceShell", model.Results.AreaForceShell(areaName, eItemTypeElm.ObjectElm, ref count,
                    ref objects, ref elements, ref pointElements, ref loadCases, ref stepTypes, ref steps,
                    ref f11, ref f22, ref f12, ref fMax, ref fMin, ref fAngle, ref fVm,
                    ref m11, ref m22, ref m12, ref mMax, ref mMin, ref mAngle,
                    ref v13, ref v23, ref vMax, ref vAngle));
                return ProjectResultRows("Results.AreaForceShell", count, i => MapAreaForceRow(
                    i, force, length, objects, elements, pointElements, loadCases, stepTypes, steps,
                    f11, f22, f12, fMax, fMin, fAngle, fVm, m11, m22, m12, mMax, mMin, mAngle, v13, v23, vMax, vAngle));
            });
        }, FastCallTimeout, cancellationToken);

    internal static AreaForceResult[] MapAreaForces(
        int count, eForce force, eLength length,
        string[] objects, string[] elements, string[] pointElements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] f11, double[] f22, double[] f12, double[] fMax, double[] fMin, double[] fAngle, double[] fVm,
        double[] m11, double[] m22, double[] m12, double[] mMax, double[] mMin, double[] mAngle,
        double[] v13, double[] v23, double[] vMax, double[] vAngle) =>
        ProjectResultRows("Results.AreaForceShell", count, int.MaxValue, i => MapAreaForceRow(
            i, force, length, objects, elements, pointElements, loadCases, stepTypes, steps,
            f11, f22, f12, fMax, fMin, fAngle, fVm, m11, m22, m12, mMax, mMin, mAngle, v13, v23, vMax, vAngle));

    private static AreaForceResult MapAreaForceRow(
        int i, eForce force, eLength length,
        string[] objects, string[] elements, string[] pointElements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] f11, double[] f22, double[] f12, double[] fMax, double[] fMin, double[] fAngle, double[] fVm,
        double[] m11, double[] m22, double[] m12, double[] mMax, double[] mMin, double[] mAngle,
        double[] v13, double[] v23, double[] vMax, double[] vAngle) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(objects[i]), ModelTextSanitizer.PreserveIdentifier(elements[i]), ModelTextSanitizer.PreserveIdentifier(pointElements[i]),
            ModelTextSanitizer.PreserveIdentifier(loadCases[i]), ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), steps[i],
            CanonicalForcePerLength(f11[i], force, length), CanonicalForcePerLength(f22[i], force, length), CanonicalForcePerLength(f12[i], force, length),
            CanonicalForcePerLength(fMax[i], force, length), CanonicalForcePerLength(fMin[i], force, length), new CanonicalValue(fAngle[i], "deg"), CanonicalForcePerLength(fVm[i], force, length),
            CanonicalMomentPerLength(m11[i], force, length), CanonicalMomentPerLength(m22[i], force, length), CanonicalMomentPerLength(m12[i], force, length),
            CanonicalMomentPerLength(mMax[i], force, length), CanonicalMomentPerLength(mMin[i], force, length), new CanonicalValue(mAngle[i], "deg"),
            CanonicalForcePerLength(v13[i], force, length), CanonicalForcePerLength(v23[i], force, length), CanonicalForcePerLength(vMax[i], force, length), new CanonicalValue(vAngle[i], "deg"));

    public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ShellStressResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] objects = [], elements = [], pointElements = [], loadCases = [], stepTypes = [];
                double[] steps = [], s11Top = [], s22Top = [], s12Top = [], sMaxTop = [], sMinTop = [], sAngleTop = [], sVmTop = [],
                    s11Bottom = [], s22Bottom = [], s12Bottom = [], sMaxBottom = [], sMinBottom = [], sAngleBottom = [], sVmBottom = [],
                    s13Average = [], s23Average = [], sMaxAverage = [], sAngleAverage = [];
                RequireResultSuccess("Results.AreaStressShell", model.Results.AreaStressShell(areaName, eItemTypeElm.ObjectElm, ref count,
                    ref objects, ref elements, ref pointElements, ref loadCases, ref stepTypes, ref steps,
                    ref s11Top, ref s22Top, ref s12Top, ref sMaxTop, ref sMinTop, ref sAngleTop, ref sVmTop,
                    ref s11Bottom, ref s22Bottom, ref s12Bottom, ref sMaxBottom, ref sMinBottom, ref sAngleBottom, ref sVmBottom,
                    ref s13Average, ref s23Average, ref sMaxAverage, ref sAngleAverage));
                return ProjectResultRows("Results.AreaStressShell", count, i => MapShellStressRow(
                    i, force, length, objects, elements, pointElements, loadCases, stepTypes, steps,
                    s11Top, s22Top, s12Top, sMaxTop, sMinTop, sAngleTop, sVmTop,
                    s11Bottom, s22Bottom, s12Bottom, sMaxBottom, sMinBottom, sAngleBottom, sVmBottom,
                    s13Average, s23Average, sMaxAverage, sAngleAverage));
            });
        }, FastCallTimeout, cancellationToken);

    internal static ShellStressResult[] MapShellStresses(
        int count, eForce force, eLength length,
        string[] objects, string[] elements, string[] pointElements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] s11Top, double[] s22Top, double[] s12Top, double[] sMaxTop, double[] sMinTop, double[] sAngleTop, double[] sVmTop,
        double[] s11Bottom, double[] s22Bottom, double[] s12Bottom, double[] sMaxBottom, double[] sMinBottom, double[] sAngleBottom, double[] sVmBottom,
        double[] s13Average, double[] s23Average, double[] sMaxAverage, double[] sAngleAverage) =>
        ProjectResultRows("Results.AreaStressShell", count, int.MaxValue, i => MapShellStressRow(
            i, force, length, objects, elements, pointElements, loadCases, stepTypes, steps,
            s11Top, s22Top, s12Top, sMaxTop, sMinTop, sAngleTop, sVmTop,
            s11Bottom, s22Bottom, s12Bottom, sMaxBottom, sMinBottom, sAngleBottom, sVmBottom,
            s13Average, s23Average, sMaxAverage, sAngleAverage));

    private static ShellStressResult MapShellStressRow(
        int i, eForce force, eLength length,
        string[] objects, string[] elements, string[] pointElements, string[] loadCases, string[] stepTypes, double[] steps,
        double[] s11Top, double[] s22Top, double[] s12Top, double[] sMaxTop, double[] sMinTop, double[] sAngleTop, double[] sVmTop,
        double[] s11Bottom, double[] s22Bottom, double[] s12Bottom, double[] sMaxBottom, double[] sMinBottom, double[] sAngleBottom, double[] sVmBottom,
        double[] s13Average, double[] s23Average, double[] sMaxAverage, double[] sAngleAverage) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(objects[i]), ModelTextSanitizer.PreserveIdentifier(elements[i]), ModelTextSanitizer.PreserveIdentifier(pointElements[i]),
            ModelTextSanitizer.PreserveIdentifier(loadCases[i]), ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), steps[i],
            CanonicalForcePerArea(s11Top[i], force, length), CanonicalForcePerArea(s22Top[i], force, length), CanonicalForcePerArea(s12Top[i], force, length),
            CanonicalForcePerArea(sMaxTop[i], force, length), CanonicalForcePerArea(sMinTop[i], force, length), new CanonicalValue(sAngleTop[i], "deg"), CanonicalForcePerArea(sVmTop[i], force, length),
            CanonicalForcePerArea(s11Bottom[i], force, length), CanonicalForcePerArea(s22Bottom[i], force, length), CanonicalForcePerArea(s12Bottom[i], force, length),
            CanonicalForcePerArea(sMaxBottom[i], force, length), CanonicalForcePerArea(sMinBottom[i], force, length), new CanonicalValue(sAngleBottom[i], "deg"), CanonicalForcePerArea(sVmBottom[i], force, length),
            CanonicalForcePerArea(s13Average[i], force, length), CanonicalForcePerArea(s23Average[i], force, length), CanonicalForcePerArea(sMaxAverage[i], force, length), new CanonicalValue(sAngleAverage[i], "deg"));

    public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<PierForceResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] stories = [], piers = [], loadCases = [], locations = [];
                double[] p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
                RequireResultSuccess("Results.PierForce", model.Results.PierForce(ref count, ref stories, ref piers, ref loadCases, ref locations,
                    ref p, ref v2, ref v3, ref t, ref m2, ref m3));
                return ProjectResultRows("Results.PierForce", count, i => MapPierForceRow(
                    i, force, length, stories, piers, loadCases, locations, p, v2, v3, t, m2, m3));
            });
        }, FastCallTimeout, cancellationToken);

    internal static PierForceResult[] MapPierForces(
        int count, eForce force, eLength length,
        string[] stories, string[] piers, string[] loadCases, string[] locations,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        ProjectResultRows("Results.PierForce", count, int.MaxValue, i => MapPierForceRow(
            i, force, length, stories, piers, loadCases, locations, p, v2, v3, t, m2, m3));

    private static PierForceResult MapPierForceRow(
        int i, eForce force, eLength length,
        string[] stories, string[] piers, string[] loadCases, string[] locations,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(stories[i]), ModelTextSanitizer.PreserveIdentifier(piers[i]), ModelTextSanitizer.PreserveIdentifier(loadCases[i]), ModelTextSanitizer.SanitizeDisplayText(locations[i]),
            CanonicalForce(p[i], force), CanonicalForce(v2[i], force), CanonicalForce(v3[i], force),
            CanonicalMoment(t[i], force, length), CanonicalMoment(m2[i], force, length), CanonicalMoment(m3[i], force, length));

    public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<SpandrelForceResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out var force, out var length);
                var count = 0; string[] stories = [], spandrels = [], loadCases = [], locations = [];
                double[] p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
                RequireResultSuccess("Results.SpandrelForce", model.Results.SpandrelForce(ref count, ref stories, ref spandrels, ref loadCases, ref locations,
                    ref p, ref v2, ref v3, ref t, ref m2, ref m3));
                return ProjectResultRows("Results.SpandrelForce", count, i => MapSpandrelForceRow(
                    i, force, length, stories, spandrels, loadCases, locations, p, v2, v3, t, m2, m3));
            });
        }, FastCallTimeout, cancellationToken);

    internal static SpandrelForceResult[] MapSpandrelForces(
        int count, eForce force, eLength length,
        string[] stories, string[] spandrels, string[] loadCases, string[] locations,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        ProjectResultRows("Results.SpandrelForce", count, int.MaxValue, i => MapSpandrelForceRow(
            i, force, length, stories, spandrels, loadCases, locations, p, v2, v3, t, m2, m3));

    private static SpandrelForceResult MapSpandrelForceRow(
        int i, eForce force, eLength length,
        string[] stories, string[] spandrels, string[] loadCases, string[] locations,
        double[] p, double[] v2, double[] v3, double[] t, double[] m2, double[] m3) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(stories[i]), ModelTextSanitizer.PreserveIdentifier(spandrels[i]), ModelTextSanitizer.PreserveIdentifier(loadCases[i]), ModelTextSanitizer.SanitizeDisplayText(locations[i]),
            CanonicalForce(p[i], force), CanonicalForce(v2[i], force), CanonicalForce(v3[i], force),
            CanonicalMoment(t[i], force, length), CanonicalMoment(m2[i], force, length), CanonicalMoment(m3[i], force, length));

    public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<StoryDriftResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                ReadPresentUnits(model, out _, out var length);
                var count = 0; string[] stories = [], loadCases = [], stepTypes = [], directions = [], labels = [];
                double[] steps = [], drifts = [], x = [], y = [], z = [];
                RequireResultSuccess("Results.StoryDrifts", model.Results.StoryDrifts(ref count, ref stories, ref loadCases, ref stepTypes,
                    ref steps, ref directions, ref drifts, ref labels, ref x, ref y, ref z));
                return ProjectResultRows("Results.StoryDrifts", count, i => MapStoryDriftRow(
                    i, length, stories, loadCases, stepTypes, steps, directions, drifts, labels, x, y, z));
            });
        }, FastCallTimeout, cancellationToken);

    internal static StoryDriftResult[] MapStoryDrifts(
        int count, eLength length,
        string[] stories, string[] loadCases, string[] stepTypes, double[] steps, string[] directions,
        double[] drifts, string[] labels, double[] x, double[] y, double[] z) =>
        ProjectResultRows("Results.StoryDrifts", count, int.MaxValue, i => MapStoryDriftRow(
            i, length, stories, loadCases, stepTypes, steps, directions, drifts, labels, x, y, z));

    private static StoryDriftResult MapStoryDriftRow(
        int i, eLength length,
        string[] stories, string[] loadCases, string[] stepTypes, double[] steps, string[] directions,
        double[] drifts, string[] labels, double[] x, double[] y, double[] z) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(stories[i]),
            ModelTextSanitizer.PreserveIdentifier(loadCases[i]), ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), steps[i], ModelTextSanitizer.SanitizeDisplayText(directions[i]),
            drifts[i], ModelTextSanitizer.PreserveIdentifier(labels[i]), CanonicalLength(x[i], length), CanonicalLength(y[i], length), CanonicalLength(z[i], length));

    public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ModalParticipationResult>>(() =>
        {
            var model = RequireModel();
            return ReadWithOutputSelection(model, cases, combinations, () =>
            {
                var count = 0; string[] loadCases = [], stepTypes = [];
                double[] modes = [], periods = [], ux = [], uy = [], uz = [], sumUx = [], sumUy = [], sumUz = [], rx = [], ry = [], rz = [], sumRx = [], sumRy = [], sumRz = [];
                RequireResultSuccess("Results.ModalParticipatingMassRatios", model.Results.ModalParticipatingMassRatios(ref count, ref loadCases,
                    ref stepTypes, ref modes, ref periods, ref ux, ref uy, ref uz, ref sumUx, ref sumUy, ref sumUz,
                    ref rx, ref ry, ref rz, ref sumRx, ref sumRy, ref sumRz));
                return ProjectResultRows("Results.ModalParticipatingMassRatios", count, i => MapModalParticipationRow(
                    i, loadCases, stepTypes, modes, periods, ux, uy, uz, sumUx, sumUy, sumUz, rx, ry, rz, sumRx, sumRy, sumRz));
            });
        }, FastCallTimeout, cancellationToken);

    internal static ModalParticipationResult[] MapModalParticipation(
        int count,
        string[] loadCases, string[] stepTypes, double[] modes, double[] periods,
        double[] ux, double[] uy, double[] uz, double[] sumUx, double[] sumUy, double[] sumUz,
        double[] rx, double[] ry, double[] rz, double[] sumRx, double[] sumRy, double[] sumRz) =>
        ProjectResultRows("Results.ModalParticipatingMassRatios", count, int.MaxValue, i => MapModalParticipationRow(
            i, loadCases, stepTypes, modes, periods, ux, uy, uz, sumUx, sumUy, sumUz, rx, ry, rz, sumRx, sumRy, sumRz));

    private static ModalParticipationResult MapModalParticipationRow(
        int i,
        string[] loadCases, string[] stepTypes, double[] modes, double[] periods,
        double[] ux, double[] uy, double[] uz, double[] sumUx, double[] sumUy, double[] sumUz,
        double[] rx, double[] ry, double[] rz, double[] sumRx, double[] sumRy, double[] sumRz) =>
        new(
            ModelTextSanitizer.PreserveIdentifier(loadCases[i]),
            ModelTextSanitizer.SanitizeDisplayText(stepTypes[i]), modes[i], new CanonicalValue(periods[i], "s"), ux[i], uy[i], uz[i],
            sumUx[i], sumUy[i], sumUz[i], rx[i], ry[i], rz[i], sumRx[i], sumRy[i], sumRz[i]);

    public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel();
        if (!startedByGateway) throw new EtabsMcpException(ErrorCode.InvalidSessionState, "create_model requires an ETABS instance started by this server.");
        var unit = ParseUnits(units);
        RequireSuccess("InitializeNewModel", model.InitializeNewModel(unit));
        RequireSuccess("File.NewBlank", model.File.NewBlank());
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ExistingModelSymbols> ReadExistingModelSymbolsAsync(CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel();

        // LoadPatterns (with type and selfWeightMultiplier)
        var patternCount = 0;
        string[] patternNames = [];
        RequireSuccess("LoadPatterns.GetNameList", model.LoadPatterns.GetNameList(ref patternCount, ref patternNames));
        var loadPatterns = new List<ExistingLoadPatternSymbol>(patternCount);
        for (var i = 0; i < Math.Min(patternCount, patternNames?.Length ?? 0); i++)
        {
            var rawName = patternNames![i];
            var patternType = eLoadPatternType.Other;
            var swm = 0.0;
            RequireSuccess("LoadPatterns.GetLoadType", model.LoadPatterns.GetLoadType(rawName, ref patternType));
            RequireSuccess("LoadPatterns.GetSelfWTMultiplier", model.LoadPatterns.GetSelfWTMultiplier(rawName, ref swm));
            loadPatterns.Add(new ExistingLoadPatternSymbol(
                ModelTextSanitizer.PreserveIdentifier(rawName),
                patternType.ToString(),
                swm));
        }

        // LoadCases
        var caseCount = 0;
        string[] caseNames = [];
        RequireSuccess("LoadCases.GetNameList", model.LoadCases.GetNameList(ref caseCount, ref caseNames));
        var loadCases = TakeSanitizedNames(caseCount, caseNames);

        // Diaphragms (with semiRigid flag)
        var diaphragmCount = 0;
        string[] diaphragmNames = [];
        RequireSuccess("Diaphragm.GetNameList", model.Diaphragm.GetNameList(ref diaphragmCount, ref diaphragmNames));
        var diaphragms = new List<ExistingDiaphragmSymbol>(diaphragmCount);
        for (var i = 0; i < Math.Min(diaphragmCount, diaphragmNames?.Length ?? 0); i++)
        {
            var rawName = diaphragmNames![i];
            var semiRigid = false;
            RequireSuccess("Diaphragm.GetDiaphragm", model.Diaphragm.GetDiaphragm(rawName, ref semiRigid));
            diaphragms.Add(new ExistingDiaphragmSymbol(
                ModelTextSanitizer.PreserveIdentifier(rawName),
                semiRigid));
        }

        // PierLabels
        var pierCount = 0;
        string[] pierNames = [];
        RequireSuccess("PierLabel.GetNameList", model.PierLabel.GetNameList(ref pierCount, ref pierNames));
        var pierLabels = TakeSanitizedNames(pierCount, pierNames);

        // SpandrelLabels (note 3rd ref bool[] IsMultiStory parameter!)
        var spandrelCount = 0;
        string[] spandrelNames = [];
        bool[] spandrelMultiStory = [];
        RequireSuccess("SpandrelLabel.GetNameList", model.SpandrelLabel.GetNameList(ref spandrelCount, ref spandrelNames, ref spandrelMultiStory));
        var spandrels = new List<ExistingSpandrelSymbol>(spandrelCount);
        var safeSpandrelCount = Math.Min(spandrelCount, Math.Min(spandrelNames?.Length ?? 0, spandrelMultiStory?.Length ?? 0));
        for (var i = 0; i < safeSpandrelCount; i++)
        {
            spandrels.Add(new ExistingSpandrelSymbol(
                ModelTextSanitizer.PreserveIdentifier(spandrelNames![i]),
                spandrelMultiStory![i]));
        }

        // PropMaterial
        var materialCount = 0;
        string[] materialNames = [];
        RequireSuccess("PropMaterial.GetNameList", model.PropMaterial.GetNameList(ref materialCount, ref materialNames));
        var materials = TakeSanitizedNames(materialCount, materialNames);

        // PropFrame
        var frameSectionCount = 0;
        string[] frameSectionNames = [];
        RequireSuccess("PropFrame.GetNameList", model.PropFrame.GetNameList(ref frameSectionCount, ref frameSectionNames));
        var frameSections = TakeSanitizedNames(frameSectionCount, frameSectionNames);

        // PropArea
        var areaSectionCount = 0;
        string[] areaSectionNames = [];
        RequireSuccess("PropArea.GetNameList", model.PropArea.GetNameList(ref areaSectionCount, ref areaSectionNames));
        var areaSections = TakeSanitizedNames(areaSectionCount, areaSectionNames);

        // RespCombo
        var comboCount = 0;
        string[] comboNames = [];
        RequireSuccess("RespCombo.GetNameList", model.RespCombo.GetNameList(ref comboCount, ref comboNames));
        var combos = TakeSanitizedNames(comboCount, comboNames);

        return new ExistingModelSymbols(
            loadPatterns,
            loadCases,
            diaphragms,
            pierLabels,
            spandrels,
            materials,
            frameSections,
            areaSections,
            combos);
    }, FastCallTimeout, cancellationToken);

    private static IReadOnlyList<string> TakeSanitizedNames(int count, string[]? names)
    {
        var safeCount = Math.Max(0, Math.Min(count, names?.Length ?? 0));
        var result = new string[safeCount];
        for (var i = 0; i < safeCount; i++)
        {
            result[i] = ModelTextSanitizer.PreserveIdentifier(names![i]);
        }

        return result;
    }

    public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnitsAll(model, out var force, out var length, out var temperature);
        if (int.TryParse(type, out _) || !Enum.TryParse<eMatType>(type, true, out var materialType) || !Enum.IsDefined(materialType)) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown ETABS material type '{type}'.");
        RequireSuccess("PropMaterial.SetMaterial", model.PropMaterial.SetMaterial(name, materialType));
        RequireSuccess("PropMaterial.SetMPIsotropic", model.PropMaterial.SetMPIsotropic(name,
            FromCanonicalStress(elasticModulus, force, length), poissonRatio, FromCanonicalThermalCoefficient(thermalCoefficient, temperature)));
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length);
        RequireSuccess("PropFrame.SetRectangle", model.PropFrame.SetRectangle(name, material,
            FromCanonicalLength(depthMeters, length), FromCanonicalLength(widthMeters, length)));
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) =>
        AddSlabSectionAsync(name, material, thicknessMeters, shellType, "Slab", cancellationToken);

    public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, string slabType, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length);
        if (int.TryParse(shellType, out _) || !Enum.TryParse<eShellType>(shellType, true, out var shell) || !Enum.IsDefined(shell) || shell is eShellType.PlateThin_DO_NOT_USE or eShellType.PlateThick_DO_NOT_USE) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown ETABS shell type '{shellType}'.");
        var resolvedSlabType = ParseAllowedSlabType(slabType);
        RequireSuccess("PropArea.SetSlab", model.PropArea.SetSlab(name, resolvedSlabType, shell, material, FromCanonicalLength(thicknessMeters, length), -1, string.Empty, string.Empty));
        var readSlabType = eSlabType.Slab;
        var readShellType = eShellType.ShellThin;
        var readMat = string.Empty;
        var readThick = 0d;
        var readColor = 0;
        var readNotes = string.Empty;
        var readGuid = string.Empty;
        RequireSuccess("PropArea.GetSlab", model.PropArea.GetSlab(name, ref readSlabType, ref readShellType, ref readMat, ref readThick, ref readColor, ref readNotes, ref readGuid));
        if (readSlabType != resolvedSlabType)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"PropArea.SetSlab succeeded for '{name}', but GetSlab readback reported SlabType '{readSlabType}' instead of '{resolvedSlabType}'.");
        }
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    internal static eSlabType ParseAllowedSlabType(string? slabType)
    {
        var raw = string.IsNullOrWhiteSpace(slabType) ? "Slab" : slabType.Trim();
        if (int.TryParse(raw, out _)
            || !Enum.TryParse<eSlabType>(raw, true, out var parsed)
            || !Enum.IsDefined(parsed)
            || parsed == eSlabType.Stiff_DO_NOT_USE)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported ETABS slab type '{slabType}'. Allowed values: Slab, Drop, Ribbed, Waffle, Mat, Footing.");
        }

        return parsed;
    }

    public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length);
        if (int.TryParse(shellType, out _) || !Enum.TryParse<eShellType>(shellType, true, out var shell) || !Enum.IsDefined(shell) || shell is eShellType.PlateThin_DO_NOT_USE or eShellType.PlateThick_DO_NOT_USE) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown ETABS shell type '{shellType}'.");
        RequireSuccess("PropArea.SetWall", model.PropArea.SetWall(name, eWallPropType.Specified, shell, material, FromCanonicalLength(thicknessMeters, length), -1, string.Empty, string.Empty)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length); string actualName = string.Empty;
        RequireSuccess("PointObj.AddCartesian", model.PointObj.AddCartesian(FromCanonicalLength(xMeters, length), FromCanonicalLength(yMeters, length),
            FromCanonicalLength(zMeters, length), ref actualName, name));
        return ModelTextSanitizer.PreserveIdentifier(actualName);
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); string actualName = string.Empty;
        RequireSuccess("FrameObj.AddByPoint", model.FrameObj.AddByPoint(startPoint, endPoint, ref actualName, section, name));
        return ModelTextSanitizer.PreserveIdentifier(actualName);
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var points = pointNames.ToArray(); string actualName = string.Empty;
        RequireSuccess("AreaObj.AddByPoint", RequireModel().AreaObj.AddByPoint(points.Length, ref points, ref actualName, property, name)); return ModelTextSanitizer.PreserveIdentifier(actualName);
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("Diaphragm.SetDiaphragm", RequireModel().Diaphragm.SetDiaphragm(name, semiRigid)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("PierLabel.SetPier", RequireModel().PierLabel.SetPier(name)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("SpandrelLabel.SetSpandrel", RequireModel().SpandrelLabel.SetSpandrel(name, isMultiStory)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("AreaObj.SetDiaphragm", RequireModel().AreaObj.SetDiaphragm(areaName, diaphragmName)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("AreaObj.SetPier", RequireModel().AreaObj.SetPier(areaName, pierName, eItemType.Objects)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("AreaObj.SetSpandrel", RequireModel().AreaObj.SetSpandrel(areaName, spandrelName, eItemType.Objects)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var values = degreesOfFreedom.ToArray(); RequireSuccess("PointObj.SetRestraint", RequireModel().PointObj.SetRestraint(pointName, ref values)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) =>
        AddLoadPatternAsync(name, type, selfWeightMultiplier, addAnalysisCase: true, cancellationToken);

    public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, bool addAnalysisCase, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        if (int.TryParse(type, out _) || !Enum.TryParse<eLoadPatternType>(type, true, out var patternType) || !Enum.IsDefined(patternType)) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown ETABS load pattern type '{type}'.");
        RequireSuccess("LoadPatterns.Add", RequireModel().LoadPatterns.Add(name, patternType, selfWeightMultiplier, addAnalysisCase)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task UpdateLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        if (int.TryParse(type, out _) || !Enum.TryParse<eLoadPatternType>(type, true, out var patternType) || !Enum.IsDefined(patternType)) throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unknown ETABS load pattern type '{type}'.");
        var model = RequireModel();
        RequireSuccess("LoadPatterns.SetLoadType", model.LoadPatterns.SetLoadType(name, patternType));
        RequireSuccess("LoadPatterns.SetSelfWTMultiplier", model.LoadPatterns.SetSelfWTMultiplier(name, selfWeightMultiplier));
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length);
        RequireSuccess("GridSys.SetGridSys", model.GridSys.SetGridSys(name, FromCanonicalLength(originXMeters, length), FromCanonicalLength(originYMeters, length), rotationDegrees)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length); var storyNames = names.ToArray(); var heights = heightsMeters.Select(value => FromCanonicalLength(value, length)).ToArray();
        var masters = names.Select(_ => false).ToArray(); var similar = names.Select(_ => string.Empty).ToArray(); var splices = names.Select(_ => false).ToArray(); var spliceHeights = names.Select(_ => 0d).ToArray(); var colors = names.Select(_ => -1).ToArray();
        RequireSuccess("Story.SetStories_2", model.Story.SetStories_2(0, storyNames.Length, ref storyNames, ref heights, ref masters, ref similar, ref splices, ref spliceHeights, ref colors)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); RequireSuccess("LoadCases.StaticLinear.SetCase", model.LoadCases.StaticLinear.SetCase(name)); var types = new[] { "Load" }; var loads = new[] { loadPattern }; var scales = new[] { scaleFactor };
        RequireSuccess("LoadCases.StaticLinear.SetLoads", model.LoadCases.StaticLinear.SetLoads(name, 1, ref types, ref loads, ref scales)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); RequireSuccess("RespCombo.Add", model.RespCombo.Add(name, type));
        for (var index = 0; index < cases.Count; index++) { var caseType = eCNameType.LoadCase; RequireSuccess("RespCombo.SetCaseList", model.RespCombo.SetCaseList(name, ref caseType, cases[index], scaleFactors[index])); } return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); var patternNames = patterns.ToArray(); var factors = multipliers.ToArray(); var includeElements = elementMass; var includeAdditional = additionalMass; var includeLoads = loadPatterns;
        RequireSuccess("PropMaterial.SetMassSource_1", model.PropMaterial.SetMassSource_1(ref includeElements, ref includeAdditional, ref includeLoads, patternNames.Length, ref patternNames, ref factors)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out var force, out var length);
        var values = forceMomentVector.Select((value, index) => index < 3 ? FromCanonicalForce(value, force) : FromCanonicalMoment(value, force, length)).ToArray();
        RequireSuccess("PointObj.SetLoadForce", model.PointObj.SetLoadForce(pointName, pattern, ref values, replace)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out var force, out var length);
        // ETABS AreaObj.SetLoadUniform Dir=10 is Gravity (Global -Z downward for positive values),
        // whereas Dir=6 is Global +Z upward. ModelEditingService enforces positive Global-Z-down values.
        RequireSuccess("AreaObj.SetLoadUniform", model.AreaObj.SetLoadUniform(areaName, pattern, FromCanonicalStress(valueKnPerM2, force, length), 10, replace, "Global", eItemType.Objects)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        RequireSuccess("File.Save", RequireModel().File.Save(path)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task SaveModelInPlaceAsync(CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        // Calling File.Save("") performs an in-place save in CSI ETABS, preserving .Y*/.K_*/.msh solver sidecars.
        RequireSuccess("File.Save", RequireModel().File.Save(string.Empty)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default) => queue.InvokeAsync(() => RequireModel().GetModelIsLocked(), FastCallTimeout, cancellationToken);

    public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default) => queue.InvokeAsync<string?>(() =>
    {
        string property = string.Empty, autoSelect = string.Empty; var code = RequireModel().FrameObj.GetSection(frameName, ref property, ref autoSelect);
        if (code != 0) return null; return ModelTextSanitizer.PreserveIdentifier(property);
    }, FastCallTimeout, cancellationToken);

    public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var count = 0; string[] names = []; RequireSuccess("PropFrame.GetNameList", RequireModel().PropFrame.GetNameList(ref count, ref names)); return names.Take(count).Contains(sectionName, StringComparer.Ordinal);
    }, FastCallTimeout, cancellationToken);

    public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        RequireSuccess("FrameObj.SetSection", RequireModel().FrameObj.SetSection(frameName, sectionName)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default) => queue.InvokeAsync<bool[]?>(() =>
    {
        bool[] restraint = []; var code = RequireModel().PointObj.GetRestraint(pointName, ref restraint);
        return code == 0 ? restraint : null;
    }, FastCallTimeout, cancellationToken);

    public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var values = degreesOfFreedom.ToArray(); RequireSuccess("PointObj.SetRestraint", RequireModel().PointObj.SetRestraint(pointName, ref values)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default) => queue.InvokeAsync<FrameReleaseState?>(() =>
    {
        bool[] start = [], end = []; double[] partialStart = [], partialEnd = []; var code = RequireModel().FrameObj.GetReleases(frameName, ref start, ref end, ref partialStart, ref partialEnd);
        return code == 0 ? new FrameReleaseState(start, end, partialStart, partialEnd) : null;
    }, FastCallTimeout, cancellationToken);

    public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var startValues = start.ToArray(); var endValues = end.ToArray(); var partialStartValues = partialStart.ToArray(); var partialEndValues = partialEnd.ToArray();
        RequireSuccess("FrameObj.SetReleases", RequireModel().FrameObj.SetReleases(frameName, ref startValues, ref endValues, ref partialStartValues, ref partialEndValues)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default) => queue.InvokeAsync<FrameEndOffsetState?>(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length); var automatic = false; var start = 0d; var end = 0d; var rigidZone = 0d;
        var code = model.FrameObj.GetEndLengthOffset(frameName, ref automatic, ref start, ref end, ref rigidZone);
        return code == 0 ? new FrameEndOffsetState(automatic, CanonicalLength(start, length).Value, CanonicalLength(end, length).Value, rigidZone) : null;
    }, FastCallTimeout, cancellationToken);

    public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); ReadPresentUnits(model, out _, out var length);
        RequireSuccess("FrameObj.SetEndLengthOffset", model.FrameObj.SetEndLengthOffset(frameName, value.Automatic, FromCanonicalLength(value.StartMeters, length), FromCanonicalLength(value.EndMeters, length), value.RigidZoneFactor)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default) => queue.InvokeAsync<StaticLoadCaseState?>(() =>
    {
        var count = 0; string[] types = [], names = []; double[] factors = []; var code = RequireModel().LoadCases.StaticLinear.GetLoads(caseName, ref count, ref types, ref names, ref factors);
        return code == 0 ? new StaticLoadCaseState(types.Take(count).ToArray(), names.Take(count).ToArray(), factors.Take(count).ToArray()) : null;
    }, FastCallTimeout, cancellationToken);

    public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var count = 0; string[] names = []; RequireSuccess("LoadPatterns.GetNameList", RequireModel().LoadPatterns.GetNameList(ref count, ref names)); return names.Take(count).Contains(patternName, StringComparer.Ordinal);
    }, FastCallTimeout, cancellationToken);

    public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var types = value.Types.ToArray(); var names = value.Names.ToArray(); var factors = value.ScaleFactors.ToArray();
        RequireSuccess("LoadCases.StaticLinear.SetLoads", RequireModel().LoadCases.StaticLinear.SetLoads(caseName, types.Length, ref types, ref names, ref factors)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default) => queue.InvokeAsync<ResponseComboState?>(() =>
    {
        var count = 0; eCNameType[] types = []; string[] names = []; double[] factors = []; var code = RequireModel().RespCombo.GetCaseList(comboName, ref count, ref types, ref names, ref factors);
        return code == 0 ? new ResponseComboState(types.Take(count).Select(type => type.ToString()).ToArray(), names.Take(count).ToArray(), factors.Take(count).ToArray()) : null;
    }, FastCallTimeout, cancellationToken);

    public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var count = 0; string[] names = []; RequireSuccess("LoadCases.GetNameList", RequireModel().LoadCases.GetNameList(ref count, ref names, eLoadCaseType.LinearStatic)); return names.Take(count).Contains(caseName, StringComparer.Ordinal);
    }, FastCallTimeout, cancellationToken);

    public Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        var model = RequireModel(); var existing = GetResponseCombo(comboName, model);
        if (existing is null) throw new EtabsMcpException(ErrorCode.ObjectNotFound, $"Response combination '{comboName}' was not found.");
        for (var index = 0; index < existing.TermNames.Length; index++)
        {
            if (!Enum.TryParse<eCNameType>(existing.TermTypes[index], true, out var type)) throw new EtabsMcpException(ErrorCode.ApiCallFailed, "ETABS returned an unsupported response-combination term type.");
            RequireSuccess("RespCombo.DeleteCase", model.RespCombo.DeleteCase(comboName, type, existing.TermNames[index]));
        }
        for (var index = 0; index < value.TermNames.Length; index++)
        {
            if (!Enum.TryParse<eCNameType>(value.TermTypes[index], true, out var type))
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Unsupported response-combination term type '{value.TermTypes[index]}'.");
            RequireSuccess("RespCombo.SetCaseList", model.RespCombo.SetCaseList(comboName, ref type, value.TermNames[index], value.ScaleFactors[index]));
        }
        return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        RequireSuccess("FrameObj.Delete", RequireModel().FrameObj.Delete(frameName, eItemType.Objects)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default) => queue.InvokeAsync(() =>
    {
        RequireSuccess("FrameObj.ChangeName", RequireModel().FrameObj.ChangeName(frameName, newName)); return true;
    }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("File.Save", RequireModel().File.Save()); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    public Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default) => queue.InvokeAsync(() => { RequireSuccess("File.Save", RequireModel().File.Save(path)); return true; }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            ReleaseApi();
            return true;
        }, FastCallTimeout, EtabsOperationKind.Lifecycle, cancellationToken);

    private Task<T> ExecuteModelReadAsync<T>(
        Func<cSapModel, T> read,
        bool isFullSnapshot,
        CancellationToken cancellationToken)
    {
        var telemetry = TelemetryContext.Current;
        return queue.InvokeAsync(() =>
        {
            if (isFullSnapshot)
            {
                telemetry?.RecordFullSnapshot();
            }
            else
            {
                telemetry?.RecordTargetedRead();
            }

            var model = RequireModel();
            return read(model);
        }, ReadTimeoutOverride ?? FastCallTimeout, EtabsOperationKind.ReadOnly, cancellationToken);
    }

    public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            ReadPresentUnitsAll(model, out var force, out var length, out var temperature);
            var lengthUnit = MapLength(length);
            var stories = ReadStoriesCore(model, lengthUnit);
            var file = ReadFileInfoCore(model);
            var units = new PresentUnitSystem(MapForce(force), MapLengthSymbol(length), MapTemperature(temperature));
            var counts = new ModelObjectCounts(
                stories.Length,
                model.PointObj.Count(),
                model.FrameObj.Count(),
                model.AreaObj.Count());

            var (points, restraints) = BulkGeometryReader.ReadPointsAndRestraints(new SapModelNativeGeometrySource(model), readStrategy);
            var pointNames = points.Select(point => point.Name).ToArray();

            var frames = BulkGeometryReader.ReadFrames(new SapModelNativeGeometrySource(model), readStrategy);
            var frameNames = frames.Select(frame => frame.Name).ToArray();

            var frameSections = ReadFrameSectionsCore(model);
            var loadPatterns = ReadLoadPatternsCore(model);
            var materials = ReadMaterialsCore(model);
            var loadCases = ReadLoadCasesCore(model);
            var loadCombinations = ReadLoadCombinationsCore(model);
            var groups = ReadGroupsCore(model);
            var diaphragms = ReadDiaphragmsCore(model);
            var pierLabels = ReadPierLabelsCore(model);
            var spandrelLabels = ReadSpandrelLabelsCore(model);
            var gridSystems = ReadGridSystemsCore(model, lengthUnit);

            var areas = BulkGeometryReader.ReadAreas(new SapModelNativeGeometrySource(model), readStrategy);
            var areaNames = areas.Select(area => area.Name).ToArray();

            var linkNames = ReadNames(model.LinkObj.GetNameList, "LinkObj.GetNameList");
            var links = ReadLinksCore(model, linkNames);

            var areaSections = ReadAreaSectionsCore(model);
            var linkProperties = ReadLinkPropertiesCore(model);
            var massSource = ReadMassSourceCore(model);
            var designPreferences = ReadDesignPreferencesCore(model);

            var objectDetails = new List<ObjectDetailsInfo>(pointNames.Length + frameNames.Length + areaNames.Length + linkNames.Length);
            foreach (var pointName in pointNames)
            {
                objectDetails.Add(ReadPointDetailsCore(model, pointName));
            }
            foreach (var frameName in frameNames)
            {
                objectDetails.Add(ReadFrameDetailsCore(model, frameName, lengthUnit));
            }
            foreach (var areaName in areaNames)
            {
                objectDetails.Add(ReadAreaDetailsCore(model, areaName));
            }
            foreach (var linkName in linkNames)
            {
                objectDetails.Add(ReadLinkDetailsCore(model, linkName));
            }

            var loadAssignments = ReadLoadAssignmentsCore(model, pointNames, frameNames, areaNames, force, length, temperature);

            var fingerprint = ModelFingerprint.Compute(
                new[] { file.Path, units.Force, units.Length, units.Temperature }
                    .Concat(stories.Select(story => $"story:{story.Name}:{story.Elevation.Value:R}:{story.Height.Value:R}:{story.IsMasterStory}:{story.SimilarToStory}"))
                    .Concat(points.Select(point => $"point:{point.Name}:{point.X.Value:R}:{point.Y.Value:R}:{point.Z.Value:R}"))
                    .Concat(restraints.Select(restraint => $"restraint:{restraint}"))
                    .Concat(frames.Select(frame => $"frame:{frame}"))
                    .Concat(frameSections.Select(sectionItem => $"section:{sectionItem}"))
                    .Concat(loadPatterns.Select(pattern => $"pattern:{pattern}"))
                    .Concat(materials.Select(item => $"material:{item}"))
                    .Concat(loadCases.Select(item => $"case:{item}"))
                    .Concat(loadCombinations.Select(item => $"combo:{item}"))
                    .Concat(groups.Select(item => $"group:{item}"))
                    .Concat(diaphragms.Select(item => $"diaphragm:{item}"))
                    .Concat(pierLabels.Select(item => $"pier:{item}"))
                    .Concat(spandrelLabels.Select(item => $"spandrel:{item}"))
                    .Concat(gridSystems.Select(item => $"grid:{item}"))
                    .Concat(areas.Select(item => $"area:{item.Name}:{string.Join(',', item.PointNames)}:{item.Property}:{item.Story}"))
                    .Concat(links.Select(item => $"link:{item}"))
                    .Concat(areaSections.Select(item => $"area-section:{item}"))
                    .Concat(linkProperties.Select(item => $"link-property:{item}"))
                    .Append($"mass-source:{massSource}")
                    .Append($"design-preferences:{designPreferences}")
                    .Concat(objectDetails.Select(item => $"object-details:{item}"))
                    .Concat(loadAssignments.Select(item => $"load-assignment:{item}")));
            file = file with { Fingerprint = fingerprint };
            return new ModelInspectionSnapshot(file, units, stories, counts, points, restraints, frames, frameSections, loadPatterns,
                materials, loadCases, loadCombinations, groups, diaphragms, pierLabels, spandrelLabels, gridSystems,
                areas, links, areaSections, linkProperties, massSource, designPreferences, objectDetails, loadAssignments);
        }, isFullSnapshot: true, cancellationToken);

    public Task CloseAsync(bool save, CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (api is null)
            {
                return true;
            }

            try
            {
                RequireSuccess("ApplicationExit", api.ApplicationExit(save));
            }
            finally
            {
                ReleaseApi();
            }
            return true;
        }, FastCallTimeout, EtabsOperationKind.Lifecycle, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposedFlag, 1) != 0)
        {
            return;
        }

        try
        {
            await queue.InvokeAsync(() =>
            {
                ReleaseApi();
                return true;
            }, ShutdownDisconnectTimeout, EtabsOperationKind.Lifecycle).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Never release COM off the STA thread and never abort shutdown before draining the queue.
            LastDisconnectTimedOutOrFailed = true;
        }
        finally
        {
            await queue.DisposeAsync().ConfigureAwait(false);
        }
    }

    private EtabsConnectionInfo ReadConnectionInfo(int? processId = null, DateTimeOffset? processStartTimeUtc = null)
    {
        if (api is null)
        {
            throw new EtabsMcpException(ErrorCode.AttachFailed, "No ETABS API connection is active.");
        }

        string version = string.Empty;
        double versionNumber = 0;
        RequireSuccess("GetVersion", api.SapModel.GetVersion(ref version, ref versionNumber));
        var modelPath = api.SapModel.GetModelFilename(true);
        return new(version, string.IsNullOrWhiteSpace(modelPath) ? null : modelPath, processId, processStartTimeUtc);
    }

    private void EnsureDisconnected()
    {
        if (api is not null)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, "An ETABS API connection is already active.");
        }
    }

    /// <summary>
    /// Refuses to attach when more than one ETABS process is running. The ETABS API's
    /// <c>cHelper.GetObject</c> has no process- or model-scoped overload (confirmed by
    /// reflection scan, see docs/wiki/etabs-v22-function-inventory.md) -- it binds to
    /// whichever running-object-table entry ETABS itself currently considers active, which
    /// is not under this server's control and is not stable across disconnect/reconnect.
    /// With two or more instances running there is no deterministic way to pick the one the
    /// caller means, so this refuses instead of silently attaching to whichever instance the
    /// API happens to return. Pure and static so the refusal/pass-through behavior can be
    /// unit-tested with synthetic process lists instead of real ETABS.exe instances.
    /// </summary>
    internal static void EnsureSingleRunningInstance(IReadOnlyList<RunningEtabsProcess> processes)
    {
        if (processes.Count <= 1)
        {
            return;
        }

        var descriptions = processes
            .OrderBy(process => process.ProcessId)
            .Select(process =>
            {
                var title = string.IsNullOrWhiteSpace(process.WindowTitle) ? "no window title" : process.WindowTitle;
                var startText = process.StartTimeUtc.HasValue ? $", started {process.StartTimeUtc.Value:O}" : string.Empty;
                return $"PID {process.ProcessId} (\"{title}\"{startText})";
            });
        throw new EtabsMcpException(
            ErrorCode.MultipleEtabsInstances,
            $"{processes.Count} ETABS instances are running; attach without an explicit processId requires exactly one so the target model is unambiguous. " +
            $"Close every instance except the one you want to use, or call attach_to_etabs with an explicit processId. Running instances: {string.Join("; ", descriptions)}.");
    }

    internal static RunningEtabsProcess ValidateExplicitAttachTarget(
        int requestedProcessId,
        DateTimeOffset? expectedStartTimeUtc,
        Func<int, RunningEtabsProcess?> lookupProcess)
    {
        if (requestedProcessId <= 0)
        {
            throw new EtabsMcpException(ErrorCode.AttachFailed, "Process ID must be a positive integer.");
        }

        var process = lookupProcess(requestedProcessId);
        if (process is null)
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                $"No running ETABS process with PID {requestedProcessId} was found (incorrect PID or process terminated).");
        }

        var target = process.Value;
        if (target.AccessDenied)
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                $"Permission mismatch: cannot inspect or attach to PID {requestedProcessId}. Ensure ETABS and the MCP server run at the same privilege level.");
        }

        if (target.HasExited)
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                $"ETABS process PID {requestedProcessId} has already terminated.");
        }

        if (!string.Equals(target.ProcessName, "ETABS", StringComparison.OrdinalIgnoreCase))
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                $"PID {requestedProcessId} belongs to process '{target.ProcessName}', not ETABS. Refusing to attach.");
        }

        if (expectedStartTimeUtc.HasValue)
        {
            if (!target.StartTimeUtc.HasValue)
            {
                throw new EtabsMcpException(
                    ErrorCode.AttachFailed,
                    $"Cannot verify process start time for PID {requestedProcessId} (possible permission mismatch); refusing attach to prevent PID reuse.");
            }

            if (Math.Abs((target.StartTimeUtc.Value - expectedStartTimeUtc.Value).TotalSeconds) > 2.0)
            {
                throw new EtabsMcpException(
                    ErrorCode.AttachFailed,
                    $"PID {requestedProcessId} start time mismatch (expected {expectedStartTimeUtc.Value:O}, actual {target.StartTimeUtc.Value:O}); PID reuse detected. Re-list running ETABS instances and retry.");
            }
        }

        return target;
    }

    internal static void VerifyAttachedProcessIdentity(
        int expectedProcessId,
        DateTimeOffset? expectedStartTimeUtc,
        Func<int, RunningEtabsProcess?> lookupProcess)
    {
        if (!IsTrackedProcessStillAlive(expectedProcessId, expectedStartTimeUtc, lookupProcess))
        {
            throw new EtabsMcpException(
                ErrorCode.AttachFailed,
                $"ETABS process PID {expectedProcessId} terminated or was reused during attachment; connection aborted.");
        }
    }

    internal static bool IsTrackedProcessStillAlive(
        int expectedProcessId,
        DateTimeOffset? expectedStartTimeUtc,
        Func<int, RunningEtabsProcess?> lookupProcess)
    {
        var current = lookupProcess(expectedProcessId);
        if (current is null || current.Value.AccessDenied || current.Value.HasExited)
        {
            return false;
        }

        if (!string.Equals(current.Value.ProcessName, "ETABS", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (expectedStartTimeUtc.HasValue)
        {
            if (!current.Value.StartTimeUtc.HasValue)
            {
                return false;
            }

            if (Math.Abs((current.Value.StartTimeUtc.Value - expectedStartTimeUtc.Value).TotalSeconds) > 2.0)
            {
                return false;
            }
        }

        return true;
    }

    private static RunningEtabsProcess? InspectProcessById(int pid)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            var processName = process.ProcessName;
            bool hasExited;
            DateTimeOffset? startTimeUtc;
            try
            {
                hasExited = process.HasExited;
                startTimeUtc = hasExited ? null : new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new RunningEtabsProcess(pid, SafeWindowTitle(process), null, processName, false, AccessDenied: true);
            }
            catch (UnauthorizedAccessException)
            {
                return new RunningEtabsProcess(pid, SafeWindowTitle(process), null, processName, false, AccessDenied: true);
            }
            catch (InvalidOperationException)
            {
                return new RunningEtabsProcess(pid, null, null, processName, HasExited: true);
            }

            return new RunningEtabsProcess(pid, SafeWindowTitle(process), startTimeUtc, processName, hasExited);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new RunningEtabsProcess(pid, null, null, string.Empty, false, AccessDenied: true);
        }
        catch (UnauthorizedAccessException)
        {
            return new RunningEtabsProcess(pid, null, null, string.Empty, false, AccessDenied: true);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static IReadOnlyList<RunningEtabsProcess> DescribeRunningEtabsProcesses()
    {
        var processes = Process.GetProcessesByName("ETABS");
        try
        {
            return processes
                .Select(process =>
                {
                    DateTimeOffset? startTime = null;
                    bool accessDenied = false;
                    bool hasExited = false;
                    try
                    {
                        hasExited = process.HasExited;
                        if (!hasExited)
                        {
                            startTime = new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
                        }
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        accessDenied = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        accessDenied = true;
                    }
                    catch (InvalidOperationException)
                    {
                        hasExited = true;
                    }

                    return new RunningEtabsProcess(process.Id, SafeWindowTitle(process), startTime, "ETABS", hasExited, accessDenied);
                })
                .ToArray();
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static string? SafeWindowTitle(Process process)
    {
        try
        {
            return process.MainWindowTitle;
        }
        catch
        {
            return null;
        }
    }

    internal readonly record struct RunningEtabsProcess(
        int ProcessId,
        string? WindowTitle,
        DateTimeOffset? StartTimeUtc = null,
        string ProcessName = "ETABS",
        bool HasExited = false,
        bool AccessDenied = false);

    private static void RequireSuccess(string function, int returnCode)
    {
        TelemetryContext.Current?.RecordNativeOapiCall();
        if (returnCode != 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"ETABS function {function} failed with return code {returnCode}.");
        }
    }

    private cSapModel RequireModel() => api?.SapModel
        ?? throw new EtabsMcpException(ErrorCode.NoModelOpen, "No ETABS API connection is active.");

    /// <summary>
    /// Overwrites the process-wide result-output selection with the requested
    /// cases/combinations. This method only mutates; it deliberately does NOT
    /// capture the prior selection, because a capture performed here would be
    /// lost if a later <c>SetCaseSelectedForOutput</c>/<c>SetComboSelectedForOutput</c>
    /// call throws -- leaving the caller's selection deselected and unrecoverable.
    /// Capture is the responsibility of <see cref="ReadWithOutputSelection{T}"/>,
    /// which snapshots via <see cref="CaptureOutputSelection"/> before calling
    /// this method and always restores via <see cref="RestoreOutputSelection"/>.
    /// </summary>
    private static void ApplyOutputSelection(cSapModel model, IReadOnlyList<string> cases, IReadOnlyList<string> combinations)
    {
        RequireSuccess("Results.Setup.DeselectAllCasesAndCombosForOutput", model.Results.Setup.DeselectAllCasesAndCombosForOutput());
        foreach (var caseName in cases)
        {
            RequireSuccess("Results.Setup.SetCaseSelectedForOutput", model.Results.Setup.SetCaseSelectedForOutput(caseName, true));
        }
        foreach (var combinationName in combinations)
        {
            RequireSuccess("Results.Setup.SetComboSelectedForOutput", model.Results.Setup.SetComboSelectedForOutput(combinationName, true));
        }
    }

    private static OutputSelectionSnapshot CaptureOutputSelection(cSapModel model)
    {
        var selectedCases = new List<string>();
        foreach (var requestedType in Enum.GetValues<eLoadCaseType>())
        {
            var caseCount = 0;
            string[] caseNames = [];
            RequireSuccess("LoadCases.GetNameList", model.LoadCases.GetNameList(ref caseCount, ref caseNames, requestedType));
            foreach (var caseName in caseNames.Take(caseCount))
            {
                var selected = false;
                RequireSuccess("Results.Setup.GetCaseSelectedForOutput", model.Results.Setup.GetCaseSelectedForOutput(caseName, ref selected));
                if (selected)
                {
                    selectedCases.Add(caseName);
                }
            }
        }

        var combinationCount = 0;
        string[] combinationNames = [];
        RequireSuccess("RespCombo.GetNameList", model.RespCombo.GetNameList(ref combinationCount, ref combinationNames));
        var selectedCombinations = new List<string>();
        foreach (var combinationName in combinationNames.Take(combinationCount))
        {
            var selected = false;
            RequireSuccess("Results.Setup.GetComboSelectedForOutput", model.Results.Setup.GetComboSelectedForOutput(combinationName, ref selected));
            if (selected)
            {
                selectedCombinations.Add(combinationName);
            }
        }

        return new(selectedCases.ToArray(), selectedCombinations.ToArray());
    }

    private static void RestoreOutputSelection(cSapModel model, OutputSelectionSnapshot previousSelection)
    {
        RequireSuccess("Results.Setup.DeselectAllCasesAndCombosForOutput", model.Results.Setup.DeselectAllCasesAndCombosForOutput());
        foreach (var caseName in previousSelection.Cases)
        {
            RequireSuccess("Results.Setup.SetCaseSelectedForOutput", model.Results.Setup.SetCaseSelectedForOutput(caseName, true));
        }
        foreach (var combinationName in previousSelection.Combinations)
        {
            RequireSuccess("Results.Setup.SetComboSelectedForOutput", model.Results.Setup.SetComboSelectedForOutput(combinationName, true));
        }
    }

    /// <summary>
    /// Runs a result read under a temporary output-case/combination selection,
    /// always restoring the caller's prior selection afterward -- including when
    /// <em>applying</em> the requested selection throws (an unknown case or
    /// combination name makes ETABS return a non-zero code from
    /// <c>SetCaseSelectedForOutput</c>/<c>SetComboSelectedForOutput</c>, after
    /// the preceding deselect-all has already cleared the caller's selection)
    /// and when <paramref name="read"/> throws. If restoration itself also
    /// throws after a primary failure, the original exception is preserved (not
    /// discarded): both are reported together, with the primary failure's
    /// <see cref="EtabsMcpException.Code"/> retained where possible. If there
    /// was no primary failure, a restoration failure surfaces on its own.
    /// </summary>
    private static T ReadWithOutputSelection<T>(
        cSapModel model,
        IReadOnlyList<string> cases,
        IReadOnlyList<string> combinations,
        Func<T> read) =>
        RunWithRestoredOutputSelection(
            () => CaptureOutputSelection(model),
            () => ApplyOutputSelection(model, cases, combinations),
            read,
            previousSelection => RestoreOutputSelection(model, previousSelection));

    /// <summary>
    /// Capture-apply-read-restore ordering guard for the process-wide ETABS
    /// result-output selection. Kept free of ETABS COM types so the ordering and
    /// exception-preservation contract can be unit-tested directly; the COM-typed
    /// <see cref="ReadWithOutputSelection{T}"/> supplies the real ETABS steps.
    /// The capture MUST happen before <paramref name="apply"/> runs, because
    /// <paramref name="apply"/> begins by deselecting everything.
    /// </summary>
    internal static T RunWithRestoredOutputSelection<T>(
        Func<OutputSelectionSnapshot> capture,
        Action apply,
        Func<T> read,
        Action<OutputSelectionSnapshot> restore)
    {
        var previousSelection = capture();
        Exception? primary = null;
        try
        {
            apply();
            return read();
        }
        catch (Exception exception)
        {
            primary = exception;
            throw;
        }
        finally
        {
            try
            {
                restore(previousSelection);
            }
            // The filter deliberately excludes the no-primary-failure case, so a
            // restoration failure on the success path propagates unchanged
            // instead of being wrapped in a misleading composite error.
            catch (Exception restoreFailure) when (primary is not null)
            {
                throw new EtabsMcpException(
                    primary is EtabsMcpException etabsPrimary ? etabsPrimary.Code : ErrorCode.ApiCallFailed,
                    $"{primary.Message} Restoring the prior output-case selection also failed: {restoreFailure.Message}",
                    new AggregateException(primary, restoreFailure));
            }
        }
    }

    internal sealed record OutputSelectionSnapshot(string[] Cases, string[] Combinations);

    /// <summary>
    /// Reads the auto-lateral (program-generated seismic/wind) definition for one load
    /// pattern, or <c>null</c> when ETABS reports none.
    ///
    /// This is deliberately non-fatal. It backs a read-only diagnostic, but it runs inside
    /// <see cref="ReadSnapshotAsync"/>, which every model-read tool depends on. ETABS is not
    /// contractually specified to return a non-zero code (rather than raising) when a pattern
    /// has no auto-lateral definition, so a raise here would take down <c>list_frames</c>,
    /// <c>list_points</c>, and every other reader with it. A pattern whose definition cannot be
    /// read is reported as having none, which is exactly how a genuinely undefined pattern reads.
    /// </summary>
    private static AutoLateralInfo? ReadAutoLateral(cSapModel model, string patternName, string patternType)
    {
        var kind = AutoLateralKindFor(patternType);
        if (kind is null)
        {
            return null;
        }

        try
        {
            var code = string.Empty;
            var returnCode = kind == SeismicAutoLateralKind
                ? model.LoadPatterns.GetAutoSeismicCode(patternName, ref code)
                : model.LoadPatterns.GetAutoWindCode(patternName, ref code);
            return MapAutoLateral(kind, returnCode, code);
        }
        catch (COMException)
        {
            return null;
        }
    }

    internal const string SeismicAutoLateralKind = "Seismic";
    internal const string WindAutoLateralKind = "Wind";

    /// <summary>
    /// Maps an ETABS load-pattern type name onto the auto-lateral family that can carry a
    /// definition for it, or <c>null</c> when the type can never have one. Kept string-typed
    /// (rather than taking <c>eLoadPatternType</c>) so it stays free of ETABS COM types and
    /// can be unit-tested without a live instance.
    ///
    /// Only these types are probed, which also keeps the snapshot read cheap: a model's
    /// gravity patterns cost no extra ETABS calls at all.
    /// </summary>
    internal static string? AutoLateralKindFor(string patternType) => patternType switch
    {
        "Quake" or "QuakeDrift" or "QuakeVerticalOnly" => SeismicAutoLateralKind,
        "Wind" => WindAutoLateralKind,
        _ => null
    };

    /// <summary>
    /// Normalizes an ETABS auto-lateral code probe into a definition or "none".
    ///
    /// Treats all three of ETABS' ways of saying "there is no definition here" as equivalent,
    /// because the API is not specific about which it uses: a non-zero return code, a blank
    /// code string, and the literal code name <c>None</c>. Pure and static so every branch is
    /// unit-testable without a running ETABS.
    /// </summary>
    internal static AutoLateralInfo? MapAutoLateral(string kind, int returnCode, string? code)
    {
        if (returnCode != 0)
        {
            return null;
        }

        var trimmed = code?.Trim();
        if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new AutoLateralInfo(kind, ModelTextSanitizer.Sanitize(trimmed));
    }

    private static void ReadPresentUnits(cSapModel model, out eForce force, out eLength length)
    {
        force = eForce.NotApplicable;
        length = eLength.NotApplicable;
        var temperature = eTemperature.NotApplicable;
        RequireSuccess("GetPresentUnits_2", model.GetPresentUnits_2(ref force, ref length, ref temperature));
    }

    private static void RequireSuccessOrNotAssigned(string function, int returnCode)
    {
        if (returnCode is not (0 or 1))
        {
            RequireSuccess(function, returnCode);
            return;
        }

        TelemetryContext.Current?.RecordNativeOapiCall();
    }

    private static void RequireSuccessOrNoRecords(string function, int returnCode)
    {
        if (returnCode is not (0 or -100))
        {
            RequireSuccess(function, returnCode);
            return;
        }

        TelemetryContext.Current?.RecordNativeOapiCall();
    }

    private static void RequireResultSuccess(string function, int returnCode)
    {
        if (returnCode == 1)
        {
            TelemetryContext.Current?.RecordNativeOapiCall();
            throw new EtabsMcpException(ErrorCode.NoResults, $"ETABS returned no applicable records from {function} for the selected output cases.");
        }
        RequireSuccess(function, returnCode);
    }

    /// <summary>
    /// The authoritative native result-row guard. Pure and static so unit tests can drive every
    /// boundary with synthetic counts instead of allocating real result arrays.
    ///
    /// It must run AFTER the native ETABS return code has been validated (so that ETABS'
    /// own "no applicable records" signal still surfaces as NO_RESULTS) and BEFORE any managed
    /// row is projected. <see cref="ProjectResultRows{TRow}(string, int, int, Func{int, TRow})"/>
    /// enforces that ordering structurally.
    /// </summary>
    internal static void DemandResultRowBudget(string function, int actualRows, int maximumRows)
    {
        if (actualRows > maximumRows)
        {
            throw new EtabsMcpException(
                ErrorCode.ResponseTooLarge,
                $"{function} returned {actualRows} rows, exceeding the native result limit of {maximumRows}. " +
                "Narrow the request by selecting fewer load cases or combinations, targeting a specific object, or applying a tighter filter.");
        }
    }

    /// <summary>
    /// Applies the native row budget and only then projects the native ETABS arrays into managed
    /// rows. Projection is unreachable unless the guard passes, so a result reader cannot
    /// materialize an over-limit managed array by forgetting to call the guard first: the guard
    /// and the projection are the same call.
    ///
    /// A zero row count yields an empty array without invoking <paramref name="projectRow"/>,
    /// preserving the existing zero-result behaviour.
    /// </summary>
    internal static TRow[] ProjectResultRows<TRow>(string function, int count, int maximumRows, Func<int, TRow> projectRow)
    {
        DemandResultRowBudget(function, count, maximumRows);
        return Enumerable.Range(0, count).Select(projectRow).ToArray();
    }

    private TRow[] ProjectResultRows<TRow>(string function, int count, Func<int, TRow> projectRow) =>
        ProjectResultRows(function, count, maxNativeResultRows, projectRow);

    private static void RequireAlignedResultArrays(string function, int count, params Array?[] values)
    {
        if (count == 0)
        {
            throw new EtabsMcpException(ErrorCode.NoResults, "ETABS returned no design summary records for the requested frame.");
        }

        if (count < 0 || values.Any(value => value is null || value.Length != count))
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"{function} returned non-aligned result arrays.");
        }
    }

    private delegate int GetNameListDelegate(ref int count, ref string[] names);

    private static string[] ReadNames(GetNameListDelegate getNames, string function)
    {
        var count = 0;
        string[] names = [];
        RequireSuccess(function, getNames(ref count, ref names));
        return names.Take(count).ToArray();
    }

    private static ResponseComboState? GetResponseCombo(string comboName, cSapModel model)
    {
        var count = 0; eCNameType[] types = []; string[] names = []; double[] factors = []; var code = model.RespCombo.GetCaseList(comboName, ref count, ref types, ref names, ref factors);
        return code == 0 ? new ResponseComboState(types.Take(count).Select(type => type.ToString()).ToArray(), names.Take(count).ToArray(), factors.Take(count).ToArray()) : null;
    }

    private static string MapCombinationType(int type) => type switch
    {
        0 => "LinearAdditive",
        1 => "Envelope",
        2 => "AbsoluteAdditive",
        3 => "SRSS",
        4 => "RangeAdditive",
        _ => $"Unknown({type})"
    };

    private static string? Optional(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : ModelTextSanitizer.Sanitize(value);

    private static IReadOnlyDictionary<string, CanonicalValue> Components(params (string Name, CanonicalValue Value)[] values) =>
        values.ToDictionary(item => item.Name, item => item.Value, StringComparer.Ordinal);


    private void ReleaseApi()
    {
        if (api is not null && OperatingSystem.IsWindows() && Marshal.IsComObject(api))
        {
            try
            {
                Marshal.FinalReleaseComObject(api);
            }
            catch (COMException)
            {
                // Ignore COM release failures when the ETABS process has already terminated.
            }
            catch (InvalidComObjectException)
            {
                // Already separated from underlying RCW.
            }
        }

        api = null;
        startedByGateway = false;
        attachedProcessId = null;
        attachedProcessStartTimeUtc = null;
    }

    /// <summary>
    /// Safely releases a temporary helper/factory reference without blindly invoking
    /// <see cref="Marshal.FinalReleaseComObject"/>. In CSI ETABS 22.7, <see cref="Helper"/>
    /// is a pure managed wrapper (<c>Marshal.IsComObject == false</c>); calling
    /// <c>FinalReleaseComObject</c> on it would throw <see cref="ArgumentException"/>, and
    /// calling <c>FinalReleaseComObject</c> on a shared RCW would invalidate other holders.
    /// If a future interop version returns a COM RCW or <see cref="IDisposable"/>, this method
    /// releases only our local reference safely.
    /// </summary>
    internal static void ReleaseTemporaryComReference(object? instance)
    {
        if (instance is null)
        {
            return;
        }

        if (instance is IDisposable disposable)
        {
            disposable.Dispose();
            return;
        }

        if (OperatingSystem.IsWindows() && Marshal.IsComObject(instance))
        {
            try
            {
                Marshal.ReleaseComObject(instance);
            }
            catch (COMException)
            {
            }
            catch (InvalidComObjectException)
            {
            }
        }
    }

    private static EngineeringUnit MapLength(eLength unit) => unit switch
    {
        eLength.inch => EngineeringUnit.Inch,
        eLength.ft => EngineeringUnit.Foot,
        eLength.micron => EngineeringUnit.Micron,
        eLength.mm => EngineeringUnit.Millimeter,
        eLength.cm => EngineeringUnit.Centimeter,
        eLength.m => EngineeringUnit.Meter,
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS length unit: {unit}.")
    };

    private static string MapLengthSymbol(eLength unit) => MapLength(unit).ToSymbol();

    private static string MapForce(eForce unit) => unit switch
    {
        eForce.lb => "lb",
        eForce.kip => "kip",
        eForce.N => "N",
        eForce.kN => "kN",
        eForce.kgf => "kgf",
        eForce.tonf => "tonf",
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS force unit: {unit}.")
    };

    private static string MapTemperature(eTemperature unit) => unit switch
    {
        eTemperature.F => "F",
        eTemperature.C => "C",
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS temperature unit: {unit}.")
    };
}
