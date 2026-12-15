using EtabsMcp.Application.Concurrency;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Pagination;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Pagination;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Analysis;

public sealed class AnalysisResultsService(
    IEtabsResultsGateway gateway,
    SessionStateMachine session,
    EtabsMcpConfiguration? configuration = null,
    IResultStore? resultStore = null)
{
    public const int MaxMultiObjectNames = 50;
    private readonly IResultStore store = resultStore ?? new InMemoryResultStore(ResultStoreOptions.Default);
    private readonly SingleFlightCoalescer inFlight = new();

    public async Task<PageResult<BaseReactionResult>> GetBaseReactionsAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetBaseReactionsResultAsync(cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<BaseReactionResult>> GetBaseReactionsResultAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        return await ReadOrReuseAsync<BaseReactionResult>(
            ResultFamily.BaseReactions, snapshot, $"base:{selection.Key}",
            ct => gateway.ReadBaseReactionsAsync(selection.Cases, selection.Combinations, ct),
            "base reaction", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<JointDisplacementResult>> GetJointDisplacementsAsync(
        string pointName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetJointDisplacementsResultAsync(pointName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<JointDisplacementResult>> GetJointDisplacementsResultAsync(
        string pointName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default) =>
        await GetJointDisplacementsResultAsync(pointName, null, cases, combinations, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<JointDisplacementResult>> GetJointDisplacementsResultAsync(
        string? pointName, IReadOnlyList<string>? objectNames, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var names = ValidateObjectNames(pointName, objectNames, "point");
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        if (names.Length == 1)
        {
            var pageKey = $"point:{names[0]}|{selection.Key}";
            return await ReadOrReuseAsync<JointDisplacementResult>(
                ResultFamily.JointDisplacements, snapshot, pageKey,
                ct => gateway.ReadJointDisplacementsAsync(names[0], selection.Cases, selection.Combinations, ct),
                "joint displacement", cancellationToken).ConfigureAwait(false);
        }

        var multiKey = $"points:{string.Join(',', names)}|{selection.Key}";
        return await ReadOrReuseAsync<JointDisplacementResult>(
            ResultFamily.JointDisplacements, snapshot, multiKey,
            ct => ReadMultiObjectAsync(
                names,
                name => gateway.ReadJointDisplacementsAsync(name, selection.Cases, selection.Combinations, ct),
                "joint displacement",
                rows => rows
                    .OrderByDescending(r => Resultant(r.U1.Value, r.U2.Value, r.U3.Value))
                    .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Case, StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            "joint displacement", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<JointReactionResult>> GetJointReactionsAsync(
        string pointName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetJointReactionsResultAsync(pointName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<JointReactionResult>> GetJointReactionsResultAsync(
        string pointName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default) =>
        await GetJointReactionsResultAsync(pointName, null, cases, combinations, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<JointReactionResult>> GetJointReactionsResultAsync(
        string? pointName, IReadOnlyList<string>? objectNames, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var names = ValidateObjectNames(pointName, objectNames, "point");
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        if (names.Length == 1)
        {
            var pageKey = $"point:{names[0]}|{selection.Key}";
            return await ReadOrReuseAsync(
                ResultFamily.JointReactions, snapshot, pageKey,
                ct => gateway.ReadJointReactionsAsync(names[0], selection.Cases, selection.Combinations, ct),
                "joint reaction", cancellationToken).ConfigureAwait(false);
        }

        var multiKey = $"points:{string.Join(',', names)}|{selection.Key}";
        return await ReadOrReuseAsync<JointReactionResult>(
            ResultFamily.JointReactions, snapshot, multiKey,
            ct => ReadMultiObjectAsync(
                names,
                name => gateway.ReadJointReactionsAsync(name, selection.Cases, selection.Combinations, ct),
                "joint reaction",
                rows => rows
                    .OrderByDescending(r => Resultant(r.F1.Value, r.F2.Value, r.F3.Value))
                    .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Case, StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            "joint reaction", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<FrameForceResult>> GetFrameForcesAsync(
        string frameName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetFrameForcesResultAsync(frameName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<FrameForceResult>> GetFrameForcesResultAsync(
        string frameName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default) =>
        await GetFrameForcesResultAsync(frameName, null, cases, combinations, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<FrameForceResult>> GetFrameForcesResultAsync(
        string? frameName, IReadOnlyList<string>? frameNames, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var names = ValidateObjectNames(frameName, frameNames, "frame");
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        if (names.Length == 1)
        {
            var pageKey = $"frame:{names[0]}|{selection.Key}";
            return await ReadOrReuseAsync(
                ResultFamily.FrameForces, snapshot, pageKey,
                ct => gateway.ReadFrameForcesAsync(names[0], selection.Cases, selection.Combinations, ct),
                "frame force", cancellationToken).ConfigureAwait(false);
        }

        var multiKey = $"frames:{string.Join(',', names)}|{selection.Key}";
        return await ReadOrReuseAsync<FrameForceResult>(
            ResultFamily.FrameForces, snapshot, multiKey,
            ct => ReadMultiObjectAsync(
                names,
                name => gateway.ReadFrameForcesAsync(name, selection.Cases, selection.Combinations, ct),
                "frame force",
                rows => rows
                    .OrderByDescending(r => MaxAbs(r.M3.Value, r.M2.Value, r.V2.Value, r.V3.Value, r.P.Value, r.T.Value))
                    .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Case, StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            "frame force", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<AreaForceResult>> GetAreaForcesAsync(
        string areaName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetAreaForcesResultAsync(areaName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<AreaForceResult>> GetAreaForcesResultAsync(
        string areaName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default) =>
        await GetAreaForcesResultAsync(areaName, null, cases, combinations, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<AreaForceResult>> GetAreaForcesResultAsync(
        string? areaName, IReadOnlyList<string>? objectNames, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var names = ValidateObjectNames(areaName, objectNames, "area");
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        if (names.Length == 1)
        {
            var pageKey = $"area:{names[0]}|{selection.Key}";
            return await ReadOrReuseAsync(
                ResultFamily.AreaForces, snapshot, pageKey,
                ct => gateway.ReadAreaForcesAsync(names[0], selection.Cases, selection.Combinations, ct),
                "area force", cancellationToken).ConfigureAwait(false);
        }

        var multiKey = $"areas:{string.Join(',', names)}|{selection.Key}";
        return await ReadOrReuseAsync<AreaForceResult>(
            ResultFamily.AreaForces, snapshot, multiKey,
            ct => ReadMultiObjectAsync(
                names,
                name => gateway.ReadAreaForcesAsync(name, selection.Cases, selection.Combinations, ct),
                "area force",
                rows => rows
                    .OrderByDescending(r => MaxAbs(r.MMax.Value, r.FMax.Value, r.VMax.Value))
                    .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Case, StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            "area force", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<ShellStressResult>> GetShellStressesAsync(
        string areaName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetShellStressesResultAsync(areaName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<ShellStressResult>> GetShellStressesResultAsync(
        string areaName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default) =>
        await GetShellStressesResultAsync(areaName, null, cases, combinations, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<ShellStressResult>> GetShellStressesResultAsync(
        string? areaName, IReadOnlyList<string>? objectNames, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var names = ValidateObjectNames(areaName, objectNames, "area");
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        if (names.Length == 1)
        {
            var pageKey = $"area:{names[0]}|{selection.Key}";
            return await ReadOrReuseAsync(
                ResultFamily.ShellStresses, snapshot, pageKey,
                ct => gateway.ReadShellStressesAsync(names[0], selection.Cases, selection.Combinations, ct),
                "shell stress", cancellationToken).ConfigureAwait(false);
        }

        var multiKey = $"areas:{string.Join(',', names)}|{selection.Key}";
        return await ReadOrReuseAsync<ShellStressResult>(
            ResultFamily.ShellStresses, snapshot, multiKey,
            ct => ReadMultiObjectAsync(
                names,
                name => gateway.ReadShellStressesAsync(name, selection.Cases, selection.Combinations, ct),
                "shell stress",
                rows => rows
                    .OrderByDescending(r => MaxAbs(r.SVmTop.Value, r.SVmBottom.Value, r.SMaxAverage.Value))
                    .ThenBy(r => r.ObjectName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Case, StringComparer.OrdinalIgnoreCase)
                    .ToArray()),
            "shell stress", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<PierForceResult>> GetPierForcesAsync(
        string labelName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetPierForcesResultAsync(labelName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<PierForceResult>> GetPierForcesResultAsync(
        string labelName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var label = ValidateName(labelName);
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        var pageKey = $"pier:{label}|{selection.Key}";
        return await ReadOrReuseAsync<PierForceResult>(
            ResultFamily.PierForces, snapshot, pageKey,
            async ct => (await gateway.ReadPierForcesAsync(selection.Cases, selection.Combinations, ct).ConfigureAwait(false))
                .Where(item => string.Equals(item.Label, label, StringComparison.OrdinalIgnoreCase)).ToArray(),
            "pier", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<SpandrelForceResult>> GetSpandrelForcesAsync(
        string labelName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetSpandrelForcesResultAsync(labelName, cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<SpandrelForceResult>> GetSpandrelForcesResultAsync(
        string labelName, IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var label = ValidateName(labelName);
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        var pageKey = $"spandrel:{label}|{selection.Key}";
        return await ReadOrReuseAsync<SpandrelForceResult>(
            ResultFamily.SpandrelForces, snapshot, pageKey,
            async ct => (await gateway.ReadSpandrelForcesAsync(selection.Cases, selection.Combinations, ct).ConfigureAwait(false))
                .Where(item => string.Equals(item.Label, label, StringComparison.OrdinalIgnoreCase)).ToArray(),
            "spandrel", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<StoryDriftResult>> GetStoryDriftsAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetStoryDriftsResultAsync(cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<StoryDriftResult>> GetStoryDriftsResultAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        return await ReadOrReuseAsync(
            ResultFamily.StoryDrifts, snapshot, selection.Key,
            ct => gateway.ReadStoryDriftsAsync(selection.Cases, selection.Combinations, ct),
            "story drift", cancellationToken).ConfigureAwait(false);
    }

    public async Task<PageResult<ModalParticipationResult>> GetModalParticipationAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, string? cursor, int limit, CancellationToken cancellationToken = default)
    {
        var stored = await GetModalParticipationResultAsync(cases, combinations, cancellationToken).ConfigureAwait(false);
        return CursorPaginator.Page(stored.Rows, cursor, limit, stored.Binding.ModelRevision, stored.QueryKey, stored.Binding.AnalysisGeneration ?? 0);
    }

    public async Task<StoredResult<ModalParticipationResult>> GetModalParticipationResultAsync(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations, CancellationToken cancellationToken = default)
    {
        var selection = ValidateSelection(cases, combinations);
        var snapshot = DemandFreshResults();
        return await ReadOrReuseAsync(
            ResultFamily.ModalParticipation, snapshot, selection.Key,
            ct => gateway.ReadModalParticipationAsync(selection.Cases, selection.Combinations, ct),
            "modal participation", cancellationToken).ConfigureAwait(false);
    }

    private Task<StoredResult<T>> ReadOrReuseAsync<T>(
        ResultFamily family,
        SessionSnapshot snapshot,
        string queryKey,
        Func<CancellationToken, Task<IReadOnlyList<T>>> read,
        string resultType,
        CancellationToken cancellationToken)
    {
        var binding = CreateBinding(snapshot, family);
        // Process ownership (StartedByServer) does NOT guarantee exclusive control of ETABS
        // model state because ETABS runs an interactive desktop GUI where an engineer can
        // edit and re-run analysis without changing internal MCP revision counters.
        // Always read fresh from ETABS on originating result queries in both Attached and
        // StartedByServer sessions, while still coalescing concurrent identical in-flight calls.
        var flightKey = $"{family}|{binding.ModelInstanceId}|{binding.ModelRevision}|{binding.AnalysisGeneration}|{queryKey}";
        return inFlight.ExecuteAsync(
            flightKey,
            sharedToken => ReadAndStoreAsync(binding, queryKey, () => read(sharedToken), resultType, canReuseCache: false),
            cancellationToken);
    }

    private async Task<StoredResult<T>> ReadAndStoreAsync<T>(
        ResultBinding binding, string queryKey, Func<Task<IReadOnlyList<T>>> read, string resultType, bool canReuseCache)
    {
        if (canReuseCache && store.TryGetByQuery(binding, queryKey, out StoredResult<T>? cached))
        {
            return cached!;
        }

        var source = await read().ConfigureAwait(false);
        DemandResultBudget(source.Count, resultType);
        var canonical = Array.AsReadOnly(source.ToArray());
        try
        {
            return store.Store(binding, queryKey, canonical);
        }
        catch (EtabsMcpException exception) when (exception.Code == ErrorCode.ResultTooLarge)
        {
            throw new EtabsMcpException(ErrorCode.ResultTooLarge,
                $"The {resultType} result cannot be exposed through the bounded result handle store; use a narrower selection.");
        }
    }

    private SessionSnapshot DemandFreshResults()
    {
        var snapshot = session.Snapshot;
        if (snapshot.State != SessionConnectionState.ModelOpen || string.IsNullOrWhiteSpace(snapshot.ModelInstanceId))
        {
            throw new EtabsMcpException(ErrorCode.NoModelOpen, "An open model is required to read analysis results.");
        }

        if (snapshot.MutationStateUncertain)
        {
            throw new EtabsMcpException(ErrorCode.UncertainMutationState, "A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state before reading analysis results.");
        }

        if (!snapshot.ResultsFresh)
        {
            throw new EtabsMcpException(ErrorCode.ResultsStale, "Analysis results are absent or stale for the current model revision. Run analysis first.");
        }

        return snapshot;
    }

    private void DemandResultBudget(int count, string resultType)
    {
        var maxRows = configuration?.MaxNativeResultRows ?? EtabsMcpConfiguration.DefaultMaxNativeResultRows;
        if (count > maxRows)
        {
            throw new EtabsMcpException(
                ErrorCode.ResponseTooLarge,
                $"The selected {resultType} result set has {count} rows, exceeding the native result limit of {maxRows}.");
        }
    }

    private static ResultBinding CreateBinding(SessionSnapshot snapshot, ResultFamily family) =>
        new(snapshot.ModelInstanceId!, snapshot.ModelRevision, family, snapshot.AnalysisGeneration);

    private static (string[] Cases, string[] Combinations, string Key) ValidateSelection(
        IReadOnlyList<string>? cases, IReadOnlyList<string>? combinations)
    {
        var selectedCases = (cases ?? []).Select(ValidateName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value).ToArray();
        var selectedCombinations = (combinations ?? []).Select(ValidateName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value).ToArray();
        if (selectedCases.Length + selectedCombinations.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "At least one analysis case or combination must be selected explicitly.");
        }

        return (selectedCases, selectedCombinations, $"cases:{string.Join(',', selectedCases)}|combos:{string.Join(',', selectedCombinations)}");
    }

    private async Task<IReadOnlyList<T>> ReadMultiObjectAsync<T>(
        IReadOnlyList<string> objectNames,
        Func<string, Task<IReadOnlyList<T>>> readSingle,
        string resultType,
        Func<List<T>, IReadOnlyList<T>> orderGoverningFirst)
    {
        var combined = new List<T>();
        foreach (var objectName in objectNames)
        {
            var chunk = await readSingle(objectName).ConfigureAwait(false);
            combined.AddRange(chunk);
            DemandResultBudget(combined.Count, resultType);
        }

        return orderGoverningFirst(combined);
    }

    private static string[] ValidateObjectNames(string? singleName, IReadOnlyList<string>? multipleNames, string objectKind)
    {
        var list = new List<string>();
        if (singleName is not null)
        {
            list.Add(ValidateName(singleName));
        }

        if (multipleNames is not null)
        {
            foreach (var name in multipleNames)
            {
                list.Add(ValidateName(name));
            }
        }

        var distinct = list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (distinct.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"At least one exact non-empty {objectKind} name is required.");
        }

        if (distinct.Length > MaxMultiObjectNames)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"At most {MaxMultiObjectNames} {objectKind} names may be requested in a single call.");
        }

        return distinct;
    }

    private static double Resultant(double a, double b, double c)
    {
        var va = double.IsFinite(a) ? a : 0;
        var vb = double.IsFinite(b) ? b : 0;
        var vc = double.IsFinite(c) ? c : 0;
        return Math.Sqrt((va * va) + (vb * vb) + (vc * vc));
    }

    private static double MaxAbs(params double[] values)
    {
        var max = -1.0;
        foreach (var value in values)
        {
            if (double.IsFinite(value))
            {
                var abs = Math.Abs(value);
                if (abs > max)
                {
                    max = abs;
                }
            }
        }

        return max;
    }

    private static string ValidateName(string value)
    {
        var normalized = ModelNameFilter.Normalize(value);
        if (normalized.Length == 0 || normalized.Contains('*') || normalized.Contains('?'))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Result case, combination, and object names must be exact non-empty names.");
        }

        return value.Trim();
    }
}
