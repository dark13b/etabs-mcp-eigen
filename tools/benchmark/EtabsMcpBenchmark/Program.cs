using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using EtabsMcpBenchmark;

// Performance and token-accounting harness for the ETABS MCP server (v2).
//
// Modes:
//   --self-test          : Deterministic non-ETABS self-test of stats, compact/legacy
//                          extraction, audit correlation, scale workload generation,
//                          and real tiktoken tokenization.
//   --probe-only         : ETABS-free stdio benchmark comparing LegacyFull vs Optimized
//                          catalog profiles, startup timing, warm latency P50/P95,
//                          memory/CPU usage, and real tiktoken token counts.
//   --scale-tiers <list> : Live ETABS scale benchmark across object tiers (e.g.
//                          100,1000,5000,20000) using a dedicated disposable ETABS
//                          instance via start_etabs (never attaches to user sessions).
//   (default live attach): Live ETABS benchmark against an already-open disposable
//                          ETABS model (comparing baseline vs optimized read, cache,
//                          multi-object result extraction, and optional --run-analysis).

var options = ParseArgs(args);

if (options.SelfTest)
{
    return RunSelfTests(options.RequireRealTokenizer);
}

if (options.ServerPath is null)
{
    Console.Error.WriteLine("error: --server <path to EtabsMcp.Server.exe or .dll> is required (unless --self-test is used).");
    return 1;
}

if (!File.Exists(options.ServerPath))
{
    Console.Error.WriteLine($"error: server binary not found: {options.ServerPath}");
    return 1;
}

var runWorkDir = string.IsNullOrWhiteSpace(options.WorkDir)
    ? Path.Combine(Path.GetTempPath(), "EtabsMcpBenchmark", $"run-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}")
    : Path.GetFullPath(options.WorkDir);
Directory.CreateDirectory(runWorkDir);

var operations = new List<RawOperationSample>();
var latencyDistributions = new Dictionary<string, LatencyDistribution>();
var catalogProbes = new List<CatalogProfileProbeSummary>();
var tierSummaries = new List<TierBenchmarkSummary>();

string? primaryProtocolVersion = null;
InitializeCapture? primaryInitCapture = null;
ListToolsCapture? primaryListToolsCapture = null;
string? liveEtabsVersion = null;
string? liveSessionId = null;

async Task<ToolCallCapture?> RecordAsync(
    StdioJsonRpcSession session,
    string label,
    string tool,
    string pathKind,
    int? tier,
    Dictionary<string, object?>? arguments = null,
    string notes = "",
    bool expectError = false)
{
    try
    {
        var capture = await session.CallToolAsync(tool, arguments);
        var isError = capture.Result.IsError == true;
        var status = expectError
            ? (isError ? "expected-error" : "UNEXPECTED-OK")
            : (isError ? "ERROR" : "ok");

        var noteText = notes;
        if (isError && !expectError)
        {
            noteText = string.IsNullOrEmpty(noteText)
                ? $"[isError=true: {Truncate(capture.ModelVisibleText, 160)}]"
                : $"{noteText} [isError=true: {Truncate(capture.ModelVisibleText, 160)}]";
        }

        operations.Add(new RawOperationSample(
            label,
            tool,
            pathKind,
            tier,
            capture.ElapsedMs,
            capture.MetaDurationMs,
            isError,
            capture.WireJson,
            capture.ModelVisibleText,
            capture.MetaSessionId,
            capture.MetaModelRevision,
            capture.MetaUnitsSystem,
            capture.Audit,
            noteText));

        var comInfo = capture.Audit?.ComDurationMs is not null
            ? $"com={capture.Audit.ComDurationMs}ms q={capture.Audit.QueueWaitMs ?? 0}ms"
            : "com=n/a";
        Console.WriteLine($"{label,-46} {capture.ElapsedMs,9:F2} ms  {status,-14} {comInfo,-18} text={Encoding.UTF8.GetByteCount(capture.ModelVisibleText),6}B");
        return capture;
    }
    catch (Exception exception)
    {
        operations.Add(new RawOperationSample(
            label,
            tool,
            pathKind,
            tier,
            -1,
            null,
            true,
            string.Empty,
            string.Empty,
            null,
            null,
            null,
            null,
            $"EXCEPTION: {exception.Message}"));
        Console.WriteLine($"{label,-46} {"n/a",9}     EXCEPTION: {exception.Message}");
        return null;
    }
}

async Task<CatalogProfileProbeSummary> RunCatalogAndStartupProbeAsync(string profile, string mode, int startupRuns)
{
    var startupSamples = new double[startupRuns];
    InitializeCapture? lastInit = null;
    ListToolsCapture? lastList = null;
    ProcessResourceDelta? lastResource = null;

    for (var i = 0; i < startupRuns; i++)
    {
        var auditPath = Path.Combine(runWorkDir, $"audit-startup-{profile}-{mode}-{i}.jsonl");
        var wallSw = Stopwatch.StartNew();
        await using var s = StdioJsonRpcSession.Start(options.ServerPath!, mode, profile, auditPath, runWorkDir);
        var resBefore = s.SampleResources();
        lastInit = await s.InitializeAsync();
        startupSamples[i] = lastInit.ElapsedMs;
        if (i == startupRuns - 1)
        {
            lastList = await s.ListToolsAsync();
            var resAfter = s.SampleResources();
            wallSw.Stop();
            lastResource = BenchmarkStats.ComputeResourceDelta(resBefore, resAfter, wallSw.Elapsed.TotalMilliseconds);
        }
    }

    var dist = BenchmarkStats.ComputeDistribution(startupSamples);
    var instructionsText = lastInit!.Result.Instructions ?? string.Empty;
    var (desc, inSchemas, _) = ResponseExtractor.ExtractCatalogSegments(lastList!.ResultRawJson);
    var tok = TokenizerRunner.TokenizeBatch(
        [lastList.WireJson, lastList.ResultRawJson, instructionsText, desc, inSchemas],
        options.RequireRealTokenizer);

    return new CatalogProfileProbeSummary(
        profile,
        mode,
        lastList.Result.Tools?.Count ?? 0,
        dist.MeanMs,
        dist.P50Ms,
        dist.P95Ms,
        Math.Round(lastList.ElapsedMs, 3),
        Encoding.UTF8.GetByteCount(lastList.WireJson),
        tok.Counts[0].Cl100k,
        tok.Counts[0].O200k,
        Encoding.UTF8.GetByteCount(lastList.ResultRawJson),
        tok.Counts[1].Cl100k,
        tok.Counts[1].O200k,
        Encoding.UTF8.GetByteCount(instructionsText),
        tok.Counts[2].Cl100k,
        tok.Counts[2].O200k,
        tok.Counts[3].Cl100k,
        tok.Counts[4].Cl100k,
        lastResource!);
}

if (options.ProbeOnly)
{
    Console.WriteLine($"Running ETABS-free probe mode (startup_iterations={options.StartupIterations}, warm_iterations={options.Iterations})...");
    foreach (var profile in new[] { "LegacyFull", "Optimized" })
    {
        var probe = await RunCatalogAndStartupProbeAsync(profile, options.Mode, options.StartupIterations);
        catalogProbes.Add(probe);
        Console.WriteLine($"Catalog[{profile}/{options.Mode}]: tools={probe.ToolCount}, startup_p50={probe.StartupToInitializeP50Ms:F1}ms, result_cl100k={probe.ResultCl100kTokens}, ws={probe.ResourceUsage.WorkingSetMb:F1}MB");
    }

    var auditPath = Path.Combine(runWorkDir, "audit-probe.jsonl");
    await using var session = StdioJsonRpcSession.Start(options.ServerPath, options.Mode, options.CatalogProfile, auditPath, runWorkDir, options.ReadStrategy);
    primaryInitCapture = await session.InitializeAsync();
    primaryProtocolVersion = primaryInitCapture.Result.ProtocolVersion ?? "unknown";
    primaryListToolsCapture = await session.ListToolsAsync();

    await RecordAsync(session, "get_session_info (disconnected)", "get_session_info", "probe", null);
    await RecordAsync(session, "get_etabs_status (disconnected)", "get_etabs_status", "probe", null);
    await RecordAsync(session, "get_model_summary (no_model_open)", "get_model_summary", "probe", null,
        notes: "expected NO_MODEL_OPEN without attached ETABS", expectError: true);
    await RecordAsync(session, "get_result_page (result_not_found)", "get_result_page", "probe", null,
        new Dictionary<string, object?> { ["resultId"] = "res-nonexistent" },
        notes: "expected RESULT_NOT_FOUND probe", expectError: true);

    foreach (var toolName in new[] { "get_session_info", "get_etabs_status" })
    {
        var samples = new double[options.Iterations];
        for (var i = 0; i < options.Iterations; i++)
        {
            var capture = await session.CallToolAsync(toolName);
            samples[i] = capture.ElapsedMs;
        }

        var dist = BenchmarkStats.ComputeDistribution(samples);
        latencyDistributions[toolName] = dist;
        Console.WriteLine($"latency[{toolName}, n={dist.Count}]: mean={dist.MeanMs:F3}ms, p50={dist.P50Ms:F3}ms, p95={dist.P95Ms:F3}ms");
    }
}
else if (options.ScaleTiers.Length > 0)
{
    Console.WriteLine($"Running LIVE ETABS scale-tier benchmark (tiers={string.Join(",", options.ScaleTiers)}, run_analysis={options.RunAnalysis})...");
    foreach (var profile in new[] { "LegacyFull", "Optimized" })
    {
        var probe = await RunCatalogAndStartupProbeAsync(profile, "EditWithConfirmation", Math.Min(options.StartupIterations, 3));
        catalogProbes.Add(probe);
    }

    var auditPath = Path.Combine(runWorkDir, "audit-live-scale.jsonl");
    await using var session = StdioJsonRpcSession.Start(options.ServerPath, "EditWithConfirmation", "LegacyFull", auditPath, runWorkDir, options.ReadStrategy);
    primaryInitCapture = await session.InitializeAsync();
    primaryProtocolVersion = primaryInitCapture.Result.ProtocolVersion ?? "unknown";
    primaryListToolsCapture = await session.ListToolsAsync();

    var startCapture = await RecordAsync(session, "start_etabs (dedicated disposable)", "start_etabs", "lifecycle", null);
    if (startCapture is null || startCapture.Result.IsError == true)
    {
        Console.Error.WriteLine("FATAL: start_etabs failed; aborting live scale benchmark.");
        return 2;
    }

    liveSessionId = startCapture.MetaSessionId;
    var statusCap = await RecordAsync(session, "get_etabs_status", "get_etabs_status", "lifecycle", null);
    if (statusCap is not null)
    {
        liveEtabsVersion = ResponseExtractor.TryExtractStringProperty(statusCap.ModelVisibleText, "etabs_version");
    }

    try
    {
        foreach (var tier in options.ScaleTiers)
        {
            Console.WriteLine($"\n=== SCALE TIER ~{tier} OBJECTS ===");
            var tierStartRes = session.SampleResources();
            var tierSw = Stopwatch.StartNew();
            var opsStartIdx = operations.Count;

            var baselineCap = options.FullBaselineCreate ? int.MaxValue : options.BaselineCreateCap;
            var plan = ScaleModelWorkloadGenerator.BuildPlan(tier, baselineCap);
            var baselineWasSubset = baselineCap < plan.TotalObjects;

            // 1) Baseline single-item creation
            await RecordAsync(session, $"tier{tier}:create_model (baseline)", "create_model", "baseline", tier,
                new Dictionary<string, object?> { ["units"] = "kN-m-C" });

            var baseCreateSw = Stopwatch.StartNew();
            var baseToolCalls = 0;
            var baseComCalls = 0;
            foreach (var (tool, callArgs) in plan.BaselineCalls)
            {
                var cap = await session.CallToolAsync(tool, callArgs);
                baseToolCalls++;
                baseComCalls += cap.Audit?.ComCallCount ?? 1;
            }
            baseCreateSw.Stop();
            var baseActualObjects = Math.Min(plan.TotalObjects, baselineCap);
            var baseOpsPerSec = baseCreateSw.Elapsed.TotalSeconds > 0
                ? Math.Round(baseActualObjects / baseCreateSw.Elapsed.TotalSeconds, 2)
                : 0;
            Console.WriteLine($"  Baseline single-item create ({baseActualObjects} objs, subset={baselineWasSubset}): {baseCreateSw.Elapsed.TotalMilliseconds:F1}ms ({baseOpsPerSec:F1} obj/s, {baseToolCalls} tool calls)");

            // 2) Optimized batch creation (full tier!)
            await RecordAsync(session, $"tier{tier}:create_model (optimized)", "create_model", "optimized", tier,
                new Dictionary<string, object?> { ["units"] = "kN-m-C" });

            var chunks = ScaleModelWorkloadGenerator.ChunkBatchOperations(plan.BatchOperations);
            var optCreateSw = Stopwatch.StartNew();
            var optToolCalls = 0;
            var optComCalls = 0;
            for (var c = 0; c < chunks.Count; c++)
            {
                var cap = await RecordAsync(session, $"tier{tier}:create_model_batch[{c + 1}/{chunks.Count}]", "create_model_batch", "optimized", tier,
                    new Dictionary<string, object?> { ["operations"] = chunks[c] });
                optToolCalls++;
                optComCalls += cap?.Audit?.ComCallCount ?? chunks[c].Length;
            }
            optCreateSw.Stop();
            var optOpsPerSec = optCreateSw.Elapsed.TotalSeconds > 0
                ? Math.Round(plan.TotalObjects / optCreateSw.Elapsed.TotalSeconds, 2)
                : 0;
            var createSpeedup = baseOpsPerSec > 0 ? Math.Round(optOpsPerSec / baseOpsPerSec, 2) : 0;
            Console.WriteLine($"  Optimized batch create ({plan.TotalObjects} objs in {chunks.Count} batches): {optCreateSw.Elapsed.TotalMilliseconds:F1}ms ({optOpsPerSec:F1} obj/s, speedup={createSpeedup:F2}x)");

            var creationComp = new BatchCreationComparison(
                tier,
                plan.PointCount,
                plan.FrameCount,
                plan.TotalObjects,
                baseActualObjects,
                baselineWasSubset,
                baseToolCalls,
                baseComCalls,
                Math.Round(baseCreateSw.Elapsed.TotalMilliseconds, 3),
                baseOpsPerSec,
                optToolCalls,
                optComCalls,
                Math.Round(optCreateSw.Elapsed.TotalMilliseconds, 3),
                optOpsPerSec,
                createSpeedup);

            // Save disposable model to isolated runWorkDir so analysis can run cleanly
            var modelPath = Path.Combine(runWorkDir, $"scale_tier_{tier}.EDB");
            await RecordAsync(session, $"tier{tier}:save_model_as", "save_model_as", "lifecycle", tier,
                new Dictionary<string, object?> { ["path"] = modelPath });

            // 3) Inspection, cache, and baseline-vs-optimized read comparison
            var tierResult = await RunLiveModelInspectionAndResultsAsync(
                session, tier, creationComp, tierStartRes, tierSw, opsStartIdx);
            tierSummaries.Add(tierResult);
        }
    }
    finally
    {
        var prep = await RecordAsync(session, "prepare_close_etabs", "prepare_close_etabs", "lifecycle", null);
        var token = prep is not null ? ResponseExtractor.TryExtractStringProperty(prep.ModelVisibleText, "confirmation_token") : null;
        if (!string.IsNullOrEmpty(token))
        {
            await RecordAsync(session, "close_etabs", "close_etabs", "lifecycle", null,
                new Dictionary<string, object?> { ["confirmationToken"] = token });
        }
        else
        {
            await RecordAsync(session, "disconnect", "disconnect", "lifecycle", null);
        }
    }
}
else
{
    Console.WriteLine("Running LIVE ETABS attach benchmark against an already-open disposable model...");
    var auditPath = Path.Combine(runWorkDir, "audit-live-attach.jsonl");
    var mode = options.RunAnalysis ? "Analysis" : options.Mode;
    await using var session = StdioJsonRpcSession.Start(options.ServerPath, mode, options.CatalogProfile, auditPath, runWorkDir, options.ReadStrategy);
    primaryInitCapture = await session.InitializeAsync();
    primaryProtocolVersion = primaryInitCapture.Result.ProtocolVersion ?? "unknown";
    primaryListToolsCapture = await session.ListToolsAsync();

    var startRes = session.SampleResources();
    var sw = Stopwatch.StartNew();
    var opsStartIdx = operations.Count;

    var attachCap = await RecordAsync(session, "attach_to_etabs", "attach_to_etabs", "lifecycle", null);
    liveSessionId = attachCap?.MetaSessionId;
    var statusCap = await RecordAsync(session, "get_etabs_status", "get_etabs_status", "lifecycle", null);
    if (statusCap is not null)
    {
        liveEtabsVersion = ResponseExtractor.TryExtractStringProperty(statusCap.ModelVisibleText, "etabs_version");
    }

    var tierResult = await RunLiveModelInspectionAndResultsAsync(session, 0, null, startRes, sw, opsStartIdx);
    tierSummaries.Add(tierResult);

    await RecordAsync(session, "disconnect", "disconnect", "lifecycle", null);
}

async Task<TierBenchmarkSummary> RunLiveModelInspectionAndResultsAsync(
    StdioJsonRpcSession session,
    int tier,
    BatchCreationComparison? creationComp,
    ProcessResourceSnapshot tierStartRes,
    Stopwatch tierSw,
    int opsStartIdx)
{
    var prefix = tier > 0 ? $"tier{tier}:" : "";

    // Cold vs warm summary
    var coldSummary = await RecordAsync(session, $"{prefix}get_model_summary (cold)", "get_model_summary", "optimized", tier,
        new Dictionary<string, object?> { ["refresh"] = true });
    var warmSummary = await RecordAsync(session, $"{prefix}get_model_summary (warm)", "get_model_summary", "optimized", tier);

    var (obsPts, obsFrms, obsAreas) = coldSummary is not null
        ? ResponseExtractor.TryExtractObjectCounts(coldSummary.ModelVisibleText)
        : (0, 0, 0);

    // Inspection: baseline full vs optimized compact + projection + countOnly
    await RecordAsync(session, $"{prefix}list_frames (baseline detail=full, refresh=true)", "list_frames", "baseline", tier,
        new Dictionary<string, object?> { ["limit"] = 100, ["detail"] = "full", ["refresh"] = true });
    var coldFrames = await RecordAsync(session, $"{prefix}list_frames (optimized compact, cold)", "list_frames", "optimized", tier,
        new Dictionary<string, object?> { ["limit"] = 100, ["detail"] = "compact", ["refresh"] = true });
    var warmFrames = await RecordAsync(session, $"{prefix}list_frames (optimized compact, warm)", "list_frames", "optimized", tier,
        new Dictionary<string, object?> { ["limit"] = 100, ["detail"] = "compact" });
    await RecordAsync(session, $"{prefix}list_frames (optimized countOnly)", "list_frames", "optimized", tier,
        new Dictionary<string, object?> { ["countOnly"] = true });

    var pointsCap = await RecordAsync(session, $"{prefix}list_points (optimized compact)", "list_points", "optimized", tier,
        new Dictionary<string, object?> { ["limit"] = 100, ["detail"] = "compact" });

    // Sample inspection latency distribution (P50 & P95) over repeated warm calls
    var inspSamples = new List<double>();
    var sampleCount = Math.Min(options.Iterations, 20);
    for (var i = 0; i < sampleCount; i++)
    {
        var c = await session.CallToolAsync("get_model_summary");
        inspSamples.Add(c.ElapsedMs);
    }
    var inspDist = BenchmarkStats.ComputeDistribution(inspSamples.ToArray());

    var frameNames = coldFrames is not null
        ? ResponseExtractor.ExtractItemNames(coldFrames.ModelVisibleText, options.MultiObjectSampleSize)
        : [];
    var pointNames = pointsCap is not null
        ? ResponseExtractor.ExtractItemNames(pointsCap.ModelVisibleText, options.MultiObjectSampleSize)
        : [];

    string? primaryCase = options.PrimaryCase;
    if (primaryCase is null)
    {
        var casesCap = await RecordAsync(session, $"{prefix}list_load_cases", "list_load_cases", "optimized", tier,
            new Dictionary<string, object?> { ["limit"] = 10 });
        if (casesCap is not null && casesCap.Result.IsError != true)
        {
            primaryCase = ResponseExtractor.TryExtractFirstItemName(casesCap.ModelVisibleText);
        }
    }

    SolverVsMcpBreakdown? solverBaseline = null;
    SolverVsMcpBreakdown? solverOptimized = null;

    if (options.RunAnalysis)
    {
        // Optimized bounded-wait solve (explicitly separates ETABS solver time from MCP overhead)
        var optWallSw = Stopwatch.StartNew();
        var runCap = await RecordAsync(session, $"{prefix}run_analysis (optimized waitSeconds=60)", "run_analysis", "optimized", tier,
            new Dictionary<string, object?> { ["waitSeconds"] = 60 });
        var jobId = runCap is not null ? ResponseExtractor.TryExtractStringProperty(runCap.ModelVisibleText, "job_id") : null;
        var state = runCap is not null ? ResponseExtractor.TryExtractStringProperty(runCap.ModelVisibleText, "state") ?? "unknown" : "failed";
        var boundedWaits = 1;
        string lastJobJson = runCap?.ModelVisibleText ?? string.Empty;

        while (string.Equals(state, "running", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(jobId))
        {
            var waitCap = await RecordAsync(session, $"{prefix}get_analysis_status (bounded waitSeconds=60)", "get_analysis_status", "optimized", tier,
                new Dictionary<string, object?> { ["jobId"] = jobId, ["waitSeconds"] = 60 });
            boundedWaits++;
            lastJobJson = waitCap?.ModelVisibleText ?? string.Empty;
            state = ResponseExtractor.TryExtractStringProperty(lastJobJson, "state") ?? "unknown";
        }
        optWallSw.Stop();

        var solverMs = ResponseExtractor.TryExtractSolverDurationMs(lastJobJson);
        var mcpOverheadMs = solverMs.HasValue
            ? Math.Round(Math.Max(0.0, optWallSw.Elapsed.TotalMilliseconds - solverMs.Value), 3)
            : (double?)null;
        solverOptimized = new SolverVsMcpBreakdown(
            "bounded_wait",
            Math.Round(optWallSw.Elapsed.TotalMilliseconds, 3),
            solverMs,
            mcpOverheadMs,
            0,
            boundedWaits,
            state);
        Console.WriteLine($"  Solver (bounded_wait): wall={solverOptimized.TotalWallMs:F1}ms, etabs_solver={solverMs?.ToString("F1") ?? "n/a"}ms, mcp_overhead={mcpOverheadMs?.ToString("F1") ?? "n/a"}ms, state={state}");
    }

    // Multi-object result extraction: Baseline per-object loop (detail=full) vs Optimized batched array (detail=summary + get_result_page)
    MultiObjectResultComparison? multiObjComp = null;
    if (frameNames.Count > 0 && primaryCase is not null)
    {
        var baseTexts = new List<string>();
        var baseWallMs = 0.0;
        var baseComMs = 0.0;
        var baseComCalls = 0;

        foreach (var fn in frameNames)
        {
            var cap = await RecordAsync(session, $"{prefix}get_frame_forces (baseline single {fn})", "get_frame_forces", "baseline", tier,
                new Dictionary<string, object?>
                {
                    ["frameName"] = fn,
                    ["cases"] = new[] { primaryCase },
                    ["detail"] = "full",
                    ["limit"] = 25
                });
            if (cap is not null)
            {
                baseWallMs += cap.ElapsedMs;
                baseComMs += cap.Audit?.ComDurationMs ?? 0;
                baseComCalls += cap.Audit?.ComCallCount ?? 1;
                baseTexts.Add(cap.ModelVisibleText);
            }
        }

        var optTexts = new List<string>();
        var optWallMs = 0.0;
        var optComMs = 0.0;
        var optComCalls = 0;

        var batchCap = await RecordAsync(session, $"{prefix}get_frame_forces (optimized batch n={frameNames.Count})", "get_frame_forces", "optimized", tier,
            new Dictionary<string, object?>
            {
                ["frameNames"] = frameNames.ToArray(),
                ["cases"] = new[] { primaryCase },
                ["detail"] = "summary",
                ["limit"] = 25
            });
        if (batchCap is not null)
        {
            optWallMs += batchCap.ElapsedMs;
            optComMs += batchCap.Audit?.ComDurationMs ?? 0;
            optComCalls += batchCap.Audit?.ComCallCount ?? 1;
            optTexts.Add(batchCap.ModelVisibleText);

            var resultId = ResponseExtractor.TryExtractStringProperty(batchCap.ModelVisibleText, "result_id");
            if (!string.IsNullOrEmpty(resultId))
            {
                var pageCap = await RecordAsync(session, $"{prefix}get_result_page (optimized top-10)", "get_result_page", "optimized", tier,
                    new Dictionary<string, object?>
                    {
                        ["resultId"] = resultId,
                        ["detail"] = "compact",
                        ["limit"] = 10
                    });
                if (pageCap is not null)
                {
                    optWallMs += pageCap.ElapsedMs;
                    optComMs += pageCap.Audit?.ComDurationMs ?? 0;
                    optComCalls += pageCap.Audit?.ComCallCount ?? 0;
                    optTexts.Add(pageCap.ModelVisibleText);
                }
            }
        }

        var joinedBase = string.Join("\n", baseTexts);
        var joinedOpt = string.Join("\n", optTexts);
        var tok = TokenizerRunner.TokenizeBatch([joinedBase, joinedOpt], options.RequireRealTokenizer);

        var tokenRedPct = tok.Counts[0].Cl100k > 0
            ? Math.Round((1.0 - (double)tok.Counts[1].Cl100k / tok.Counts[0].Cl100k) * 100.0, 2)
            : 0.0;
        var latSpeedup = optWallMs > 0 ? Math.Round(baseWallMs / optWallMs, 2) : 0.0;

        multiObjComp = new MultiObjectResultComparison(
            frameNames.Count,
            frameNames.Count,
            baseComCalls,
            Math.Round(baseWallMs, 3),
            Math.Round(baseComMs, 3),
            Math.Round(Math.Max(0.0, baseWallMs - baseComMs), 3),
            Encoding.UTF8.GetByteCount(joinedBase),
            tok.Counts[0].Cl100k,
            tok.Counts[0].O200k,
            optTexts.Count,
            optComCalls,
            Math.Round(optWallMs, 3),
            Math.Round(optComMs, 3),
            Math.Round(Math.Max(0.0, optWallMs - optComMs), 3),
            Encoding.UTF8.GetByteCount(joinedOpt),
            tok.Counts[1].Cl100k,
            tok.Counts[1].O200k,
            latSpeedup,
            tokenRedPct);
    }

    // Global table read: get_story_drifts
    if (primaryCase is not null)
    {
        await RecordAsync(session, $"{prefix}get_story_drifts (summary)", "get_story_drifts", "optimized", tier,
            new Dictionary<string, object?> { ["cases"] = new[] { primaryCase }, ["detail"] = "summary", ["limit"] = 25 });
    }

    tierSw.Stop();
    var tierEndRes = session.SampleResources();
    var tierResDelta = BenchmarkStats.ComputeResourceDelta(tierStartRes, tierEndRes, tierSw.Elapsed.TotalMilliseconds);

    // Aggregate telemetry across this tier's recorded operations
    var totalComCalls = 0;
    var totalNativeOapiCalls = 0;
    var totalFullSnapshots = 0;
    var totalTargetedReads = 0;
    long totalQueueWaitMs = 0;
    long totalComDurMs = 0;
    var rsHits = 0;
    var rsMisses = 0;

    for (var i = opsStartIdx; i < operations.Count; i++)
    {
        var a = operations[i].Audit;
        if (a is null) continue;
        totalComCalls += a.ComCallCount ?? 0;
        totalNativeOapiCalls += a.NativeOapiCallCount ?? 0;
        totalFullSnapshots += a.FullSnapshotCount ?? 0;
        totalTargetedReads += a.TargetedReadCount ?? 0;
        totalQueueWaitMs += a.QueueWaitMs ?? 0;
        totalComDurMs += a.ComDurationMs ?? 0;
        rsHits += a.ResultStoreHits ?? 0;
        rsMisses += a.ResultStoreMisses ?? 0;
    }

    var cachePerf = new CachePerformanceSummary(
        Math.Round(coldSummary?.ElapsedMs ?? -1, 3),
        Math.Round(warmSummary?.ElapsedMs ?? -1, 3),
        coldSummary?.Audit?.CacheHit,
        warmSummary?.Audit?.CacheHit,
        coldSummary?.Audit?.TargetedReadCount ?? 0,
        warmSummary?.Audit?.TargetedReadCount ?? 0,
        coldSummary?.Audit?.FullSnapshotCount ?? 0,
        warmSummary?.Audit?.FullSnapshotCount ?? 0,
        Math.Round(coldFrames?.ElapsedMs ?? -1, 3),
        Math.Round(warmFrames?.ElapsedMs ?? -1, 3),
        rsHits,
        rsMisses);

    return new TierBenchmarkSummary(
        tier > 0 ? tier : obsPts + obsFrms + obsAreas,
        obsPts,
        obsFrms,
        obsAreas,
        obsPts + obsFrms + obsAreas,
        creationComp,
        cachePerf,
        multiObjComp,
        solverBaseline,
        solverOptimized,
        inspDist,
        tierResDelta,
        totalComCalls,
        totalNativeOapiCalls,
        totalFullSnapshots,
        totalTargetedReads,
        totalQueueWaitMs,
        totalComDurMs);
}

// Tokenize all recorded operations in one real tiktoken batch
var instructionsStr = primaryInitCapture?.Result.Instructions ?? string.Empty;
var listRawJson = primaryListToolsCapture?.ResultRawJson ?? "{}";
var (descriptionsJoined, inputSchemasJoined, outputSchemasJoined) = ResponseExtractor.ExtractCatalogSegments(listRawJson);

var textsToTokenize = new List<string>
{
    primaryInitCapture?.WireJson ?? string.Empty,
    instructionsStr,
    primaryListToolsCapture?.WireJson ?? string.Empty,
    listRawJson,
    descriptionsJoined,
    inputSchemasJoined,
    outputSchemasJoined
};

foreach (var op in operations)
{
    textsToTokenize.Add(op.WireJson);
    textsToTokenize.Add(op.ModelVisibleText);
}

var tokenBatch = TokenizerRunner.TokenizeBatch(textsToTokenize, options.RequireRealTokenizer);
Console.WriteLine($"\nTokenizer: {tokenBatch.TokenizerLabel} (is_proxy={tokenBatch.IsProxy})");

var finalizedOps = new List<FinalizedOperationSample>(operations.Count);
var offset = 7;
foreach (var op in operations)
{
    var wireTok = tokenBatch.Counts[offset++];
    var textTok = tokenBatch.Counts[offset++];
    finalizedOps.Add(new FinalizedOperationSample(
        op.Operation,
        op.Tool,
        op.PathKind,
        op.ObjectTier,
        Math.Round(op.ElapsedMs, 3),
        op.ServerDurationMs,
        op.Audit?.QueueWaitMs,
        op.Audit?.ComDurationMs,
        BenchmarkStats.ComputeMcpOverheadMs(op.ElapsedMs, op.Audit),
        op.Audit?.ComCallCount,
        op.Audit?.NativeOapiCallCount,
        op.Audit?.SerializationDurationMs,
        op.Audit?.ReadStrategy,
        op.Audit?.CacheHit,
        op.Audit?.FullSnapshotCount,
        op.Audit?.TargetedReadCount,
        op.Audit?.ResultStoreHits,
        op.Audit?.ResultStoreMisses,
        op.Audit?.ResultStoreEntries,
        op.IsError,
        Encoding.UTF8.GetByteCount(op.WireJson),
        wireTok.Cl100k,
        wireTok.O200k,
        Encoding.UTF8.GetByteCount(op.ModelVisibleText),
        textTok.Cl100k,
        textTok.O200k,
        op.MetaSessionId,
        op.MetaModelRevision,
        op.MetaUnitsSystem,
        op.Notes));
}

if (options.OutputPath is not null)
{
    var dir = Path.GetDirectoryName(Path.GetFullPath(options.OutputPath));
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

    await using var writer = new StreamWriter(options.OutputPath, append: false, new UTF8Encoding(false));
    await writer.WriteLineAsync("operation,tool,path_kind,object_tier,elapsed_ms,server_duration_ms,queue_wait_ms,com_duration_ms,serialization_duration_ms,mcp_overhead_ms,sta_dispatch_count,native_oapi_call_count,read_strategy,cache_hit,full_snapshot_count,targeted_read_count,is_error,wire_bytes,wire_cl100k_tokens,wire_o200k_tokens,text_bytes,text_cl100k_tokens,text_o200k_tokens,tokenizer,notes");
    foreach (var row in finalizedOps)
    {
        var notes = row.Notes.Replace('"', '\'');
        await writer.WriteLineAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"\"{row.Operation}\",\"{row.Tool}\",\"{row.PathKind}\",{row.ObjectTier?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.ElapsedMs:F3},{row.ServerDurationMs?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.QueueWaitMs?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.ComDurationMs?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.SerializationDurationMs?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.McpOverheadMs?.ToString("F3", CultureInfo.InvariantCulture) ?? ""},{row.StaDispatchCount?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.NativeOapiCallCount?.ToString(CultureInfo.InvariantCulture) ?? ""},\"{row.ReadStrategy ?? ""}\",{row.CacheHit?.ToString() ?? ""},{row.FullSnapshotCount?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.TargetedReadCount?.ToString(CultureInfo.InvariantCulture) ?? ""},{row.IsError},{row.WireBytes},{row.WireCl100kTokens},{row.WireO200kTokens},{row.TextBytes},{row.TextCl100kTokens},{row.TextO200kTokens},\"{tokenBatch.TokenizerLabel}\",\"{notes}\""));
    }

    Console.WriteLine($"Wrote {finalizedOps.Count} CSV rows to {options.OutputPath}");
}

if (options.JsonOutputPath is not null)
{
    var dir = Path.GetDirectoryName(Path.GetFullPath(options.JsonOutputPath));
    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

    var report = new
    {
        schema_version = "2.0.0",
        mode = options.ProbeOnly ? "probe_only" : (options.ScaleTiers.Length > 0 ? "live_etabs_scale_tiers" : "live_etabs_attach"),
        live_etabs_executed = !options.ProbeOnly,
        captured_utc = DateTimeOffset.UtcNow.ToString("O"),
        environment = new
        {
            os = RuntimeInformation.OSDescription,
            architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            dotnet_runtime = RuntimeInformation.FrameworkDescription,
            processor_count = Environment.ProcessorCount,
            server_path = options.ServerPath,
            etabs_version = liveEtabsVersion,
            session_id = liveSessionId
        },
        tokenizer = new
        {
            label = tokenBatch.TokenizerLabel,
            is_proxy = tokenBatch.IsProxy
        },
        telemetry_granularity_note = "sta_dispatch_count reflects audit.jsonl com_call_count (1 per STA queue dispatch in EtabsOperationQueue). native_oapi_call_count reflects actual instrumented ETABS OAPI method invocations executed on the STA thread (no artificial multipliers). serialization_duration_ms measures JSON serialization in ToolExecutor.",
        initialize = new
        {
            protocol_version = primaryProtocolVersion ?? "unknown",
            startup_to_initialize_ms = Math.Round(primaryInitCapture?.ElapsedMs ?? 0, 3),
            wire_bytes = Encoding.UTF8.GetByteCount(primaryInitCapture?.WireJson ?? string.Empty),
            wire_cl100k_tokens = tokenBatch.Counts[0].Cl100k,
            wire_o200k_tokens = tokenBatch.Counts[0].O200k,
            server_instruction_bytes = Encoding.UTF8.GetByteCount(instructionsStr),
            server_instruction_cl100k_tokens = tokenBatch.Counts[1].Cl100k,
            server_instruction_o200k_tokens = tokenBatch.Counts[1].O200k
        },
        tool_catalog = new
        {
            tool_count = primaryListToolsCapture?.Result.Tools?.Count ?? 0,
            tools_list_ms = Math.Round(primaryListToolsCapture?.ElapsedMs ?? 0, 3),
            wire_bytes = Encoding.UTF8.GetByteCount(primaryListToolsCapture?.WireJson ?? string.Empty),
            wire_cl100k_tokens = tokenBatch.Counts[2].Cl100k,
            wire_o200k_tokens = tokenBatch.Counts[2].O200k,
            result_bytes = Encoding.UTF8.GetByteCount(listRawJson),
            result_cl100k_tokens = tokenBatch.Counts[3].Cl100k,
            result_o200k_tokens = tokenBatch.Counts[3].O200k,
            descriptions_only_cl100k_tokens = tokenBatch.Counts[4].Cl100k,
            input_schemas_only_cl100k_tokens = tokenBatch.Counts[5].Cl100k,
            output_schemas_only_cl100k_tokens = tokenBatch.Counts[6].Cl100k
        },
        catalog_profile_comparison = catalogProbes,
        tier_summaries = tierSummaries,
        latency_distributions = latencyDistributions,
        operations = finalizedOps,
        bulk_and_database_tables_api_assessment = ScaleModelWorkloadGenerator.GetEtabsV22BulkApiAssessment()
    };

    var jsonText = JsonSerializer.Serialize(report, new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    });
    await File.WriteAllTextAsync(options.JsonOutputPath, jsonText, new UTF8Encoding(false));
    Console.WriteLine($"Wrote JSON report to {options.JsonOutputPath}");
}

return 0;

static int RunSelfTests(bool requireRealTokenizer)
{
    Console.WriteLine("Running EtabsMcpBenchmark non-ETABS self-tests...");
    var passed = 0;

    void Check(bool condition, string name)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"SELF-TEST FAILED: {name}");
        }

        passed++;
        Console.WriteLine($"  [PASS] {name}");
    }

    // 1) Percentile and latency distribution math
    var dist = BenchmarkStats.ComputeDistribution([10, 20, 30, 40, 50, 60, 70, 80, 90, 100]);
    Check(dist.Count == 10 && Math.Abs(dist.MeanMs - 55.0) < 0.001, "ComputeDistribution mean");
    Check(Math.Abs(dist.P50Ms - 55.0) < 0.001, "ComputeDistribution P50");
    Check(Math.Abs(dist.P95Ms - 95.5) < 0.001, "ComputeDistribution P95");

    // 2) Compact AND legacy item extraction (regression test for broken v1 extractor)
    var compactJson = """{"kind":"frames","detail":"compact","table":{"columns":["name","start_point","end_point","section"],"rows":[["F1","P1","P2","W14X22"],["F2","P2","P3","W14X22"]]}}""";
    var compactNames = ResponseExtractor.ExtractItemNames(compactJson, 5);
    Check(compactNames.Count == 2 && compactNames[0] == "F1" && compactNames[1] == "F2", "ExtractItemNames supports compact table format");

    var legacyJson = """{"items":[{"name":"B1"},{"name":"B2"}]}""";
    var legacyNames = ResponseExtractor.ExtractItemNames(legacyJson, 5);
    Check(legacyNames.Count == 2 && legacyNames[0] == "B1" && legacyNames[1] == "B2", "ExtractItemNames supports legacy items format");

    // 3) Audit log telemetry parsing & MCP overhead separation
    var auditLine = """{"operation":"get_frame_forces","success":true,"duration_ms":42,"response_bytes":512,"queue_wait_ms":3,"com_duration_ms":35,"com_call_count":2,"native_oapi_call_count":7,"serialization_duration_ms":1,"read_strategy":"hybrid","cache_hit":false,"full_snapshot_count":0,"targeted_read_count":1,"result_store_hits":1,"result_store_misses":0,"result_store_entries":4,"completion_state":"succeeded"}""";
    var parsedAudit = AuditLogReader.TryParseLine(auditLine);
    Check(parsedAudit is not null && parsedAudit.QueueWaitMs == 3 && parsedAudit.ComDurationMs == 35 && parsedAudit.ComCallCount == 2 && parsedAudit.NativeOapiCallCount == 7 && parsedAudit.SerializationDurationMs == 1 && parsedAudit.ReadStrategy == "hybrid" && parsedAudit.ResultStoreHits == 1, "AuditLogReader parses full telemetry record including native OAPI calls and serialization time");
    var overhead = BenchmarkStats.ComputeMcpOverheadMs(45.5, parsedAudit);
    Check(overhead.HasValue && Math.Abs(overhead.Value - 7.5) < 0.001, "ComputeMcpOverheadMs separates COM + queue time from total latency");

    // 4) Solver duration extraction
    var jobJson = """{"job_id":"analysis-1","state":"succeeded","started_utc":"2026-12-13T10:00:00.0000000+00:00","completed_utc":"2026-12-13T10:00:04.2500000+00:00"}""";
    var solverMs = ResponseExtractor.TryExtractSolverDurationMs(jobJson);
    Check(solverMs.HasValue && Math.Abs(solverMs.Value - 4250.0) < 0.001, "TryExtractSolverDurationMs extracts exact solver execution ms");

    // 5) Scale model workload generator across 100 / 1,000 / 5,000 / 20,000 tiers
    foreach (var (tier, minObj, maxObj) in new[] { (100, 80, 140), (1000, 850, 1200), (5000, 4500, 5600), (20000, 19000, 22000) })
    {
        var plan = ScaleModelWorkloadGenerator.BuildPlan(tier, maxBaselineObjects: 50);
        var chunks = ScaleModelWorkloadGenerator.ChunkBatchOperations(plan.BatchOperations);
        Check(plan.TotalObjects >= minObj && plan.TotalObjects <= maxObj, $"ScaleModelWorkloadGenerator tier {tier} object count ({plan.TotalObjects}) within [{minObj},{maxObj}]");
        Check(chunks.All(c => c.Length <= ScaleModelWorkloadGenerator.MaxBatchSize), $"ScaleModelWorkloadGenerator tier {tier} chunks respect MaxBatchSize=200");
    }

    // 6) Real tiktoken tokenizer verification
    var tok = TokenizerRunner.TokenizeBatch(["{\"status\":\"ok\",\"frames\":1000}", ""], requireRealTokenizer);
    Check(tok.Counts.Count == 2 && tok.Counts[0].Cl100k > 0 && tok.Counts[0].O200k > 0 && tok.Counts[1].Cl100k == 0, "TokenizerRunner counts non-empty and empty strings");
    if (requireRealTokenizer)
    {
        Check(!tok.IsProxy, "TokenizerRunner uses real tiktoken (is_proxy=false)");
    }

    // 7) Bulk & DatabaseTables API assessment catalog
    var bulkApis = ScaleModelWorkloadGenerator.GetEtabsV22BulkApiAssessment();
    Check(bulkApis.Count >= 5 && bulkApis.All(b => b.ConfirmedInEtabsV22Assembly), "ETABS v22 bulk & DatabaseTables API assessment populated");

    Console.WriteLine($"All {passed} EtabsMcpBenchmark self-tests PASSED (tokenizer={tok.TokenizerLabel}, is_proxy={tok.IsProxy}).");
    return 0;
}

static string Truncate(string text, int maxLength) =>
    text.Length <= maxLength ? text : text[..maxLength] + "...";

static BenchmarkOptions ParseArgs(string[] args)
{
    string? server = null, output = null, jsonOutput = null, primaryCase = null, secondaryCase = null, workDir = null, readStrategy = null;
    var runAnalysis = false;
    var probeOnly = false;
    var selfTest = false;
    var requireRealTokenizer = false;
    var fullBaselineCreate = false;
    var iterations = 50;
    var startupIterations = 5;
    var baselineCreateCap = 100;
    var multiObjectSampleSize = 10;
    var mode = "InspectOnly";
    var catalogProfile = "Optimized";
    var scaleTiers = Array.Empty<int>();

    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--server": server = args[++i]; break;
            case "--output": output = args[++i]; break;
            case "--json-output": jsonOutput = args[++i]; break;
            case "--case": primaryCase = args[++i]; break;
            case "--second-case": secondaryCase = args[++i]; break;
            case "--run-analysis": runAnalysis = true; break;
            case "--probe-only": probeOnly = true; break;
            case "--self-test": selfTest = true; break;
            case "--require-real-tokenizer": requireRealTokenizer = true; break;
            case "--full-baseline-create": fullBaselineCreate = true; break;
            case "--iterations": iterations = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture)); break;
            case "--startup-iterations": startupIterations = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture)); break;
            case "--baseline-create-cap": baselineCreateCap = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture)); break;
            case "--multi-object-sample": multiObjectSampleSize = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture)); break;
            case "--mode": mode = args[++i]; break;
            case "--catalog-profile": catalogProfile = args[++i]; break;
            case "--work-dir": workDir = args[++i]; break;
            case "--read-strategy": readStrategy = args[++i]; break;
            case "--scale-tiers":
                scaleTiers = args[++i]
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => int.Parse(s, CultureInfo.InvariantCulture))
                    .ToArray();
                break;
        }
    }

    return new BenchmarkOptions(
        server,
        output,
        jsonOutput,
        primaryCase,
        secondaryCase,
        runAnalysis,
        probeOnly,
        selfTest,
        requireRealTokenizer,
        fullBaselineCreate,
        iterations,
        startupIterations,
        scaleTiers,
        baselineCreateCap,
        multiObjectSampleSize,
        mode,
        catalogProfile,
        workDir,
        readStrategy);
}
