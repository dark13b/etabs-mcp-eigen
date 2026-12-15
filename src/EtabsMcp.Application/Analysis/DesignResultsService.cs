using System.Text.Json.Serialization;
using EtabsMcp.Application.Concurrency;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Analysis;

public sealed record FrameDesignSummaryAggregate(
    [property: JsonPropertyName("frame_name")] string FrameName,
    [property: JsonPropertyName("station_count")] int StationCount,
    [property: JsonPropertyName("max_pmm_ratio"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxPmmRatio,
    [property: JsonPropertyName("max_shear_ratio"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxShearRatio,
    [property: JsonPropertyName("max_rebar_area"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxRebarArea,
    [property: JsonPropertyName("max_rho"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxRho,
    [property: JsonPropertyName("errors")] IReadOnlyList<string> Errors,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings);

public sealed record DesignSummaryAggregationPage(
    [property: JsonPropertyName("total_frames")] int TotalFrames,
    [property: JsonPropertyName("total_rows")] int TotalRows,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("limit")] int Limit,
    [property: JsonPropertyName("has_more")] bool HasMore,
    [property: JsonPropertyName("max_pmm_ratio"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxPmmRatio,
    [property: JsonPropertyName("max_rho"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? MaxRho,
    [property: JsonPropertyName("frames_with_errors")] int FramesWithErrors,
    [property: JsonPropertyName("frames_with_warnings")] int FramesWithWarnings,
    [property: JsonPropertyName("errors")] IReadOnlyList<string> Errors,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
    [property: JsonPropertyName("frames")] IReadOnlyList<FrameDesignSummaryAggregate> Frames);

public sealed class DesignResultsService(
    IEtabsDesignGateway gateway,
    SessionStateMachine session,
    IResultStore? resultStore = null,
    EtabsMcpConfiguration? configuration = null,
    IEtabsConcreteDesignGateway? concreteDesignGateway = null)
{
    public const int DefaultPageSize = 25;
    private readonly IResultStore store = resultStore ?? new InMemoryResultStore(ResultStoreOptions.Default);
    private readonly int maxNativeResultRows = configuration?.MaxNativeResultRows ?? EtabsMcpConfiguration.DefaultMaxNativeResultRows;
    private readonly IEtabsConcreteDesignGateway? concreteDesign = concreteDesignGateway ?? gateway as IEtabsConcreteDesignGateway;
    private readonly SingleFlightCoalescer inFlight = new();

    public async Task<IReadOnlyList<SteelDesignSummary>> GetSteelSummaryAsync(string frameName, CancellationToken cancellationToken = default)
    {
        return (await GetSteelSummaryResultAsync(frameName, cancellationToken).ConfigureAwait(false)).Rows;
    }

    public async Task<StoredResult<SteelDesignSummary>> GetSteelSummaryResultAsync(
        string frameName, CancellationToken cancellationToken = default) =>
        await GetSteelSummaryResultAsync(frameName, null, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<SteelDesignSummary>> GetSteelSummaryResultAsync(
        string? frameName, IReadOnlyList<string>? frameNames, CancellationToken cancellationToken = default)
    {
        var names = ValidateFrameNames(frameName, frameNames);
        var snapshot = DemandModelOpen("steel");
        if (names.Length == 0)
        {
            return await ReadOrReuseAsync<SteelDesignSummary>(
                ResultFamily.SteelDesign, snapshot, "frames:all",
                async ct => OrderSteelGoverningFirst(
                    (await gateway.ReadSteelDesignSummaryAsync(string.Empty, ct).ConfigureAwait(false))
                        .Select(summary => summary with { RequiresEngineerReview = true })),
                cancellationToken).ConfigureAwait(false);
        }

        if (names.Length == 1)
        {
            return await ReadOrReuseAsync<SteelDesignSummary>(
                ResultFamily.SteelDesign, snapshot, $"frame:{names[0]}",
                async ct => (IReadOnlyList<SteelDesignSummary>)(await gateway.ReadSteelDesignSummaryAsync(names[0], ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }

        return await ReadOrReuseAsync<SteelDesignSummary>(
            ResultFamily.SteelDesign, snapshot, $"frames:{string.Join(',', names)}",
            ct => ReadMultiFrameAsync(
                names,
                async name => (IReadOnlyList<SteelDesignSummary>)(await gateway.ReadSteelDesignSummaryAsync(name, ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                rows => OrderSteelGoverningFirst(rows)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConcreteBeamDesignSummary>> GetConcreteBeamSummaryAsync(string frameName, CancellationToken cancellationToken = default)
    {
        return (await GetConcreteBeamSummaryResultAsync(frameName, cancellationToken).ConfigureAwait(false)).Rows;
    }

    public async Task<StoredResult<ConcreteBeamDesignSummary>> GetConcreteBeamSummaryResultAsync(
        string frameName, CancellationToken cancellationToken = default) =>
        await GetConcreteBeamSummaryResultAsync(frameName, null, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<ConcreteBeamDesignSummary>> GetConcreteBeamSummaryResultAsync(
        string? frameName, IReadOnlyList<string>? frameNames, CancellationToken cancellationToken = default)
    {
        var names = ValidateFrameNames(frameName, frameNames);
        var snapshot = DemandModelOpen("concrete");
        if (names.Length == 0)
        {
            return await ReadOrReuseAsync<ConcreteBeamDesignSummary>(
                ResultFamily.ConcreteBeamDesign, snapshot, "frames:all",
                async ct => OrderConcreteBeamGoverningFirst(
                    (await gateway.ReadConcreteBeamDesignSummaryAsync(string.Empty, ct).ConfigureAwait(false))
                        .Select(summary => summary with { RequiresEngineerReview = true })),
                cancellationToken).ConfigureAwait(false);
        }

        if (names.Length == 1)
        {
            return await ReadOrReuseAsync<ConcreteBeamDesignSummary>(
                ResultFamily.ConcreteBeamDesign, snapshot, $"frame:{names[0]}",
                async ct => (IReadOnlyList<ConcreteBeamDesignSummary>)(await gateway.ReadConcreteBeamDesignSummaryAsync(names[0], ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }

        return await ReadOrReuseAsync<ConcreteBeamDesignSummary>(
            ResultFamily.ConcreteBeamDesign, snapshot, $"frames:{string.Join(',', names)}",
            ct => ReadMultiFrameAsync(
                names,
                async name => (IReadOnlyList<ConcreteBeamDesignSummary>)(await gateway.ReadConcreteBeamDesignSummaryAsync(name, ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                rows => OrderConcreteBeamGoverningFirst(rows)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConcreteColumnDesignSummary>> GetConcreteColumnSummaryAsync(string frameName, CancellationToken cancellationToken = default)
    {
        return (await GetConcreteColumnSummaryResultAsync(frameName, cancellationToken).ConfigureAwait(false)).Rows;
    }

    public async Task<StoredResult<ConcreteColumnDesignSummary>> GetConcreteColumnSummaryResultAsync(
        string frameName, CancellationToken cancellationToken = default) =>
        await GetConcreteColumnSummaryResultAsync(frameName, null, cancellationToken).ConfigureAwait(false);

    public async Task<StoredResult<ConcreteColumnDesignSummary>> GetConcreteColumnSummaryResultAsync(
        string? frameName, IReadOnlyList<string>? frameNames, CancellationToken cancellationToken = default)
    {
        var names = ValidateFrameNames(frameName, frameNames);
        var snapshot = DemandModelOpen("concrete");
        if (names.Length == 0)
        {
            return await ReadOrReuseAsync<ConcreteColumnDesignSummary>(
                ResultFamily.ConcreteColumnDesign, snapshot, "frames:all",
                async ct => OrderConcreteColumnGoverningFirst(
                    (await gateway.ReadConcreteColumnDesignSummaryAsync(string.Empty, ct).ConfigureAwait(false))
                        .Select(summary => summary with { RequiresEngineerReview = true })),
                cancellationToken).ConfigureAwait(false);
        }

        if (names.Length == 1)
        {
            return await ReadOrReuseAsync<ConcreteColumnDesignSummary>(
                ResultFamily.ConcreteColumnDesign, snapshot, $"frame:{names[0]}",
                async ct => (IReadOnlyList<ConcreteColumnDesignSummary>)(await gateway.ReadConcreteColumnDesignSummaryAsync(names[0], ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                cancellationToken).ConfigureAwait(false);
        }

        return await ReadOrReuseAsync<ConcreteColumnDesignSummary>(
            ResultFamily.ConcreteColumnDesign, snapshot, $"frames:{string.Join(',', names)}",
            ct => ReadMultiFrameAsync(
                names,
                async name => (IReadOnlyList<ConcreteColumnDesignSummary>)(await gateway.ReadConcreteColumnDesignSummaryAsync(name, ct).ConfigureAwait(false))
                    .Select(summary => summary with { RequiresEngineerReview = true }).ToArray(),
                rows => OrderConcreteColumnGoverningFirst(rows)),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredResult<ShearWallPierDesignSummary>> GetShearWallPierSummaryResultAsync(
        IReadOnlyList<string>? pierLabels = null,
        CancellationToken cancellationToken = default)
    {
        var gw = concreteDesign ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Shear wall pier design queries require IEtabsConcreteDesignGateway.");
        var snapshot = DemandModelOpen("shear_wall_pier");
        var filterLabels = pierLabels?.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var queryKey = filterLabels.Length == 0 ? "piers:all" : $"piers:{string.Join(',', filterLabels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}";
        return await ReadOrReuseAsync<ShearWallPierDesignSummary>(
            ResultFamily.ShearWallPierDesign,
            snapshot,
            queryKey,
            async ct =>
            {
                var rows = await gw.ReadShearWallPierSummaryAsync(ct).ConfigureAwait(false);
                if (filterLabels.Length > 0)
                {
                    var set = new HashSet<string>(filterLabels, StringComparer.OrdinalIgnoreCase);
                    rows = rows.Where(r => set.Contains(r.PierLabel)).ToArray();
                }

                return rows
                    .OrderByDescending(r => SafeAbs(r.DemandCapacityRatio))
                    .ThenBy(r => r.PierLabel, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredResult<ShearWallSpandrelDesignSummary>> GetShearWallSpandrelSummaryResultAsync(
        IReadOnlyList<string>? spandrelLabels = null,
        CancellationToken cancellationToken = default)
    {
        var gw = concreteDesign ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Shear wall spandrel design queries require IEtabsConcreteDesignGateway.");
        var snapshot = DemandModelOpen("shear_wall_spandrel");
        var filterLabels = spandrelLabels?.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var queryKey = filterLabels.Length == 0 ? "spandrels:all" : $"spandrels:{string.Join(',', filterLabels.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}";
        return await ReadOrReuseAsync<ShearWallSpandrelDesignSummary>(
            ResultFamily.ShearWallSpandrelDesign,
            snapshot,
            queryKey,
            async ct =>
            {
                var rows = await gw.ReadShearWallSpandrelSummaryAsync(ct).ConfigureAwait(false);
                if (filterLabels.Length > 0)
                {
                    var set = new HashSet<string>(filterLabels, StringComparer.OrdinalIgnoreCase);
                    rows = rows.Where(r => set.Contains(r.SpandrelLabel)).ToArray();
                }

                return rows
                    .OrderByDescending(r => Math.Max(SafeAbs(r.TopRebarArea.Value), SafeAbs(r.BottomRebarArea.Value)))
                    .ThenBy(r => r.SpandrelLabel, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<StoredResult<SlabPunchingShearResult>> GetSlabPunchingShearResultAsync(
        IReadOnlyList<string>? pointNames = null,
        CancellationToken cancellationToken = default)
    {
        var gw = concreteDesign ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, "Slab punching shear queries require IEtabsConcreteDesignGateway.");
        var snapshot = DemandModelOpen("slab_punching");
        var filterPoints = pointNames?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        var queryKey = filterPoints.Length == 0 ? "points:all" : $"points:{string.Join(',', filterPoints.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}";
        return await ReadOrReuseAsync<SlabPunchingShearResult>(
            ResultFamily.SlabPunchingShear,
            snapshot,
            queryKey,
            async ct =>
            {
                var report = await gw.ReadSlabPunchingShearAsync(string.Empty, ct).ConfigureAwait(false);
                var rows = report.Results;
                if (filterPoints.Length > 0)
                {
                    var set = new HashSet<string>(filterPoints, StringComparer.OrdinalIgnoreCase);
                    rows = rows.Where(r => set.Contains(r.PointName)).ToArray();
                }

                return rows
                    .OrderByDescending(r => r.DemandCapacityRatio.HasValue ? SafeAbs(r.DemandCapacityRatio.Value) : -1.0)
                    .ThenBy(r => r.PointName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            },
            cancellationToken).ConfigureAwait(false);
    }

    public static DesignSummaryAggregationPage AggregateSteelSummaries(
        IReadOnlyList<SteelDesignSummary> rows,
        int offset = 0,
        int limit = DefaultPageSize)
    {
        ValidatePagination(offset, limit);
        var grouped = rows
            .GroupBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var maxPmm = MaxFinite(g.Select(r => r.PmmRatio.Value));
                var maxShear = MaxFinite(g.SelectMany(r => new[] { r.MajorShearRatio.Value, r.MinorShearRatio.Value }));
                var warnings = g
                    .Where(r => !string.IsNullOrWhiteSpace(r.Status) && !string.Equals(r.Status, "No Messages", StringComparison.OrdinalIgnoreCase))
                    .Select(r => r.Status.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return new FrameDesignSummaryAggregate(
                    g.First().FrameName,
                    g.Count(),
                    maxPmm,
                    maxShear,
                    MaxRebarArea: null,
                    MaxRho: null,
                    Errors: [],
                    Warnings: warnings);
            })
            .OrderByDescending(f => f.MaxPmmRatio ?? -1.0)
            .ThenByDescending(f => f.MaxShearRatio ?? -1.0)
            .ThenBy(f => f.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return BuildAggregationPage(grouped, rows.Count, offset, limit);
    }

    public static DesignSummaryAggregationPage AggregateConcreteBeamSummaries(
        IReadOnlyList<ConcreteBeamDesignSummary> rows,
        int offset = 0,
        int limit = DefaultPageSize)
    {
        ValidatePagination(offset, limit);
        var grouped = rows
            .GroupBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var maxArea = MaxFinite(g.SelectMany(r => new[] { r.TopAreaRequired.Value, r.BottomAreaRequired.Value }));
                var errors = ExtractMessages(g.Select(r => r.ErrorSummary));
                var warnings = ExtractMessages(g.Select(r => r.WarningSummary));
                return new FrameDesignSummaryAggregate(
                    g.First().FrameName,
                    g.Count(),
                    MaxPmmRatio: null,
                    MaxShearRatio: null,
                    MaxRebarArea: maxArea,
                    MaxRho: null,
                    Errors: errors,
                    Warnings: warnings);
            })
            .OrderByDescending(f => f.MaxRebarArea ?? -1.0)
            .ThenBy(f => f.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return BuildAggregationPage(grouped, rows.Count, offset, limit);
    }

    public static DesignSummaryAggregationPage AggregateConcreteColumnSummaries(
        IReadOnlyList<ConcreteColumnDesignSummary> rows,
        int offset = 0,
        int limit = DefaultPageSize,
        IReadOnlyDictionary<string, double>? grossSectionAreaM2ByFrame = null)
    {
        ValidatePagination(offset, limit);
        var grouped = rows
            .GroupBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var frameName = g.First().FrameName;
                // Exclude zero-valued placeholder PMM ratios in Design mode (DesignOption == 2).
                var validRatios = g
                    .Where(r => !(r.DesignOption == 2 && r.PmmRatio.Value == 0.0))
                    .Select(r => r.PmmRatio.Value);
                var maxPmm = MaxFinite(validRatios);
                var maxArea = MaxFinite(g.Select(r => r.PmmArea.Value));
                double? maxRho = null;
                if (maxArea.HasValue
                    && grossSectionAreaM2ByFrame is not null
                    && grossSectionAreaM2ByFrame.TryGetValue(frameName, out var ag)
                    && double.IsFinite(ag)
                    && ag > 0)
                {
                    maxRho = maxArea.Value / ag;
                }

                var errors = ExtractMessages(g.Select(r => r.ErrorSummary));
                var warnings = ExtractMessages(g.Select(r => r.WarningSummary));
                return new FrameDesignSummaryAggregate(
                    frameName,
                    g.Count(),
                    maxPmm,
                    MaxShearRatio: null,
                    MaxRebarArea: maxArea,
                    MaxRho: maxRho,
                    Errors: errors,
                    Warnings: warnings);
            })
            .OrderByDescending(f => f.MaxPmmRatio ?? -1.0)
            .ThenByDescending(f => f.MaxRebarArea ?? -1.0)
            .ThenBy(f => f.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return BuildAggregationPage(grouped, rows.Count, offset, limit);
    }

    private static DesignSummaryAggregationPage BuildAggregationPage(
        FrameDesignSummaryAggregate[] allFrames,
        int totalRows,
        int offset,
        int limit)
    {
        var page = allFrames.Skip(offset).Take(limit).ToArray();
        var allErrors = allFrames.SelectMany(f => f.Errors).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var allWarnings = allFrames.SelectMany(f => f.Warnings).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new DesignSummaryAggregationPage(
            TotalFrames: allFrames.Length,
            TotalRows: totalRows,
            Offset: offset,
            Limit: limit,
            HasMore: offset + page.Length < allFrames.Length,
            MaxPmmRatio: MaxFinite(allFrames.Where(f => f.MaxPmmRatio.HasValue).Select(f => f.MaxPmmRatio!.Value)),
            MaxRho: MaxFinite(allFrames.Where(f => f.MaxRho.HasValue).Select(f => f.MaxRho!.Value)),
            FramesWithErrors: allFrames.Count(f => f.Errors.Count > 0),
            FramesWithWarnings: allFrames.Count(f => f.Warnings.Count > 0),
            Errors: allErrors,
            Warnings: allWarnings,
            Frames: page);
    }

    private static void ValidatePagination(int offset, int limit)
    {
        if (offset < 0 || limit <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidPagination, "Pagination requires offset >= 0 and limit > 0.");
        }
    }

    private static double? MaxFinite(IEnumerable<double> values)
    {
        double? best = null;
        foreach (var v in values)
        {
            if (double.IsFinite(v) && (!best.HasValue || v > best.Value))
            {
                best = v;
            }
        }

        return best;
    }

    private static string[] ExtractMessages(IEnumerable<string> rawMessages) =>
        rawMessages
            .Where(m => !string.IsNullOrWhiteSpace(m)
                && !string.Equals(m.Trim(), "No Messages", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(m.Trim(), "None", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<SteelDesignSummary> OrderSteelGoverningFirst(IEnumerable<SteelDesignSummary> rows) =>
        rows
            .OrderByDescending(r => SafeAbs(r.PmmRatio.Value))
            .ThenByDescending(r => Math.Max(SafeAbs(r.MajorShearRatio.Value), SafeAbs(r.MinorShearRatio.Value)))
            .ThenBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<ConcreteBeamDesignSummary> OrderConcreteBeamGoverningFirst(IEnumerable<ConcreteBeamDesignSummary> rows) =>
        rows
            .OrderByDescending(r => Math.Max(SafeAbs(r.TopAreaRequired.Value), SafeAbs(r.BottomAreaRequired.Value)))
            .ThenByDescending(r => SafeAbs(r.MajorShearAreaRequired.Value))
            .ThenBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<ConcreteColumnDesignSummary> OrderConcreteColumnGoverningFirst(IEnumerable<ConcreteColumnDesignSummary> rows) =>
        rows
            .OrderByDescending(r => SafeAbs(r.PmmRatio.Value))
            .ThenByDescending(r => SafeAbs(r.PmmArea.Value))
            .ThenBy(r => r.FrameName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private async Task<IReadOnlyList<T>> ReadMultiFrameAsync<T>(
        IReadOnlyList<string> frameNames,
        Func<string, Task<IReadOnlyList<T>>> readSingle,
        Func<List<T>, IReadOnlyList<T>> orderGoverningFirst)
    {
        var combined = new List<T>();
        foreach (var frameName in frameNames)
        {
            var chunk = await readSingle(frameName).ConfigureAwait(false);
            combined.AddRange(chunk);
            if (combined.Count > maxNativeResultRows)
            {
                throw new EtabsMcpException(
                    ErrorCode.ResponseTooLarge,
                    $"The design result set has {combined.Count} rows, exceeding the native result limit of {maxNativeResultRows}.");
            }
        }

        return orderGoverningFirst(combined);
    }

    private static string[] ValidateFrameNames(string? singleName, IReadOnlyList<string>? multipleNames)
    {
        var list = new List<string>();
        if (singleName is not null)
        {
            list.Add(ValidateFrameName(singleName));
        }

        if (multipleNames is not null)
        {
            foreach (var name in multipleNames)
            {
                list.Add(ValidateFrameName(name));
            }
        }

        var distinct = list
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return distinct;
    }

    private static double SafeAbs(double value) => double.IsFinite(value) ? Math.Abs(value) : -1.0;

    private Task<StoredResult<T>> ReadOrReuseAsync<T>(
        ResultFamily family,
        SessionSnapshot snapshot,
        string queryKey,
        Func<CancellationToken, Task<IReadOnlyList<T>>> read,
        CancellationToken cancellationToken)
    {
        var binding = new ResultBinding(snapshot.ModelInstanceId!, snapshot.ModelRevision, family, null, snapshot.DesignGeneration);
        // Process ownership (StartedByServer) does NOT guarantee exclusive control of ETABS
        // model state because an engineer can edit design preferences, sections, or loads and
        // re-run design directly in the ETABS GUI. Always read fresh from ETABS on originating
        // design queries in both Attached and StartedByServer sessions.
        var flightKey = $"{family}|{binding.ModelInstanceId}|{binding.ModelRevision}|{binding.DesignGeneration}|{queryKey}";
        return inFlight.ExecuteAsync(
            flightKey,
            sharedToken => ReadAndStoreAsync(binding, queryKey, () => read(sharedToken), canReuseCache: false),
            cancellationToken);
    }

    private async Task<StoredResult<T>> ReadAndStoreAsync<T>(ResultBinding binding, string queryKey, Func<Task<IReadOnlyList<T>>> read, bool canReuseCache)
    {
        if (canReuseCache && store.TryGetByQuery(binding, queryKey, out StoredResult<T>? cached))
        {
            return cached!;
        }

        var source = await read().ConfigureAwait(false);
        if (source.Count > maxNativeResultRows)
        {
            throw new EtabsMcpException(
                ErrorCode.ResponseTooLarge,
                $"The design result set has {source.Count} rows, exceeding the native result limit of {maxNativeResultRows}.");
        }

        var canonical = Array.AsReadOnly(source.ToArray());
        try
        {
            return store.Store(binding, queryKey, canonical);
        }
        catch (EtabsMcpException exception) when (exception.Code == ErrorCode.ResultTooLarge)
        {
            throw new EtabsMcpException(ErrorCode.ResultTooLarge,
                "The design result cannot be exposed through the bounded result handle store; use a narrower selection.");
        }
    }

    private SessionSnapshot DemandModelOpen(string designType)
    {
        var snapshot = session.Snapshot;
        if (snapshot.State == SessionConnectionState.Designing)
        {
            throw new EtabsMcpException(ErrorCode.OperationInProgress, $"{designType} design is running; wait for it to finish before reading a summary.");
        }

        if (snapshot.MutationStateUncertain)
        {
            throw new EtabsMcpException(ErrorCode.UncertainMutationState, $"A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state before reading {designType} design summaries.");
        }

        if (snapshot.State != SessionConnectionState.ModelOpen || string.IsNullOrWhiteSpace(snapshot.ModelInstanceId))
        {
            throw new EtabsMcpException(ErrorCode.NoModelOpen, $"An open model is required to read {designType} design summaries.");
        }

        return snapshot;
    }

    private static string ValidateFrameName(string value)
    {
        var normalized = ModelNameFilter.Normalize(value);
        if (normalized.Length == 0 || normalized.Contains('*') || normalized.Contains('?'))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Frame names must be exact non-empty names.");
        }

        return value.Trim();
    }
}
