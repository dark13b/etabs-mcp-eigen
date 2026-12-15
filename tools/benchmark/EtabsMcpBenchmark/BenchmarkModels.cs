using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;

namespace EtabsMcpBenchmark;

internal sealed record BenchmarkOptions(
    string? ServerPath,
    string? OutputPath,
    string? JsonOutputPath,
    string? PrimaryCase,
    string? SecondaryCase,
    bool RunAnalysis,
    bool ProbeOnly,
    bool SelfTest,
    bool RequireRealTokenizer,
    bool FullBaselineCreate,
    int Iterations,
    int StartupIterations,
    int[] ScaleTiers,
    int BaselineCreateCap,
    int MultiObjectSampleSize,
    string Mode,
    string CatalogProfile,
    string? WorkDir,
    string? ReadStrategy = null);

internal sealed record InitializeCapture(
    InitializeResult Result,
    string WireJson,
    string ResultRawJson,
    double ElapsedMs);

internal sealed record ListToolsCapture(
    ListToolsResult Result,
    string WireJson,
    string ResultRawJson,
    double ElapsedMs);

internal sealed record AuditTelemetryEntry(
    string? Operation,
    bool Success,
    string? ErrorCode,
    long DurationMs,
    int? ResponseBytes,
    long? QueueWaitMs,
    long? ComDurationMs,
    int? ComCallCount,
    bool? CacheHit,
    int? FullSnapshotCount,
    int? TargetedReadCount,
    int? ResultStoreHits,
    int? ResultStoreMisses,
    int? ResultStoreEntries,
    string? CompletionState,
    int? NativeOapiCallCount = null,
    long? SerializationDurationMs = null,
    string? ReadStrategy = null);

internal sealed record ProcessResourceSnapshot(
    double WorkingSetMb,
    double PrivateMemoryMb,
    double PeakWorkingSetMb,
    double TotalProcessorTimeMs);

internal sealed record ProcessResourceDelta(
    double WorkingSetMb,
    double PrivateMemoryMb,
    double PeakWorkingSetMb,
    double CpuTimeDeltaMs,
    double WallElapsedMs,
    double AvgCpuPercent);

internal sealed record ToolCallCapture(
    CallToolResult Result,
    string WireJson,
    string ModelVisibleText,
    long? MetaDurationMs,
    string? MetaSessionId,
    string? MetaModelRevision,
    string? MetaUnitsSystem,
    double ElapsedMs,
    AuditTelemetryEntry? Audit);

internal sealed record RawOperationSample(
    string Operation,
    string Tool,
    string PathKind,
    int? ObjectTier,
    double ElapsedMs,
    long? ServerDurationMs,
    bool IsError,
    string WireJson,
    string ModelVisibleText,
    string? MetaSessionId,
    string? MetaModelRevision,
    string? MetaUnitsSystem,
    AuditTelemetryEntry? Audit,
    string Notes);

internal sealed record FinalizedOperationSample(
    string Operation,
    string Tool,
    string PathKind,
    int? ObjectTier,
    double ElapsedMs,
    long? ServerDurationMs,
    long? QueueWaitMs,
    long? ComDurationMs,
    double? McpOverheadMs,
    int? StaDispatchCount,
    int? NativeOapiCallCount,
    long? SerializationDurationMs,
    string? ReadStrategy,
    bool? CacheHit,
    int? FullSnapshotCount,
    int? TargetedReadCount,
    int? ResultStoreHits,
    int? ResultStoreMisses,
    int? ResultStoreEntries,
    bool IsError,
    int WireBytes,
    int WireCl100kTokens,
    int WireO200kTokens,
    int TextBytes,
    int TextCl100kTokens,
    int TextO200kTokens,
    string? MetaSessionId,
    string? MetaModelRevision,
    string? MetaUnitsSystem,
    string Notes);

internal sealed record LatencyDistribution(
    int Count,
    double MeanMs,
    double P50Ms,
    double P95Ms,
    double MinMs,
    double MaxMs);

internal sealed record TokenCounts(int Cl100k, int O200k);

internal sealed record TokenBatchResult(
    string TokenizerLabel,
    bool IsProxy,
    IReadOnlyList<TokenCounts> Counts);

internal sealed record CatalogProfileProbeSummary(
    string CatalogProfile,
    string OperatingMode,
    int ToolCount,
    double StartupToInitializeMeanMs,
    double StartupToInitializeP50Ms,
    double StartupToInitializeP95Ms,
    double ToolsListMs,
    int WireBytes,
    int WireCl100kTokens,
    int WireO200kTokens,
    int ResultBytes,
    int ResultCl100kTokens,
    int ResultO200kTokens,
    int ServerInstructionBytes,
    int ServerInstructionCl100kTokens,
    int ServerInstructionO200kTokens,
    int DescriptionsOnlyCl100kTokens,
    int InputSchemasOnlyCl100kTokens,
    ProcessResourceDelta ResourceUsage);

internal sealed record SolverVsMcpBreakdown(
    string Mode,
    double TotalWallMs,
    double? EtabsSolverMs,
    double? McpOrchestrationOverheadMs,
    int PollCalls,
    int BoundedWaitCalls,
    string FinalState);

internal sealed record BatchCreationComparison(
    int TargetObjects,
    int ActualPointsCreated,
    int ActualFramesCreated,
    int ActualTotalObjects,
    int BaselineSubsetObjects,
    bool BaselineWasSubset,
    int BaselineToolCalls,
    int BaselineComCalls,
    double BaselineElapsedMs,
    double BaselineObjectsPerSec,
    int OptimizedToolCalls,
    int OptimizedComCalls,
    double OptimizedElapsedMs,
    double OptimizedObjectsPerSec,
    double SpeedupFactor);

internal sealed record MultiObjectResultComparison(
    int SampledObjects,
    int BaselineToolCalls,
    int BaselineComCalls,
    double BaselineTotalElapsedMs,
    double BaselineComDurationMs,
    double BaselineMcpOverheadMs,
    int BaselineTextBytes,
    int BaselineTextCl100kTokens,
    int BaselineTextO200kTokens,
    int OptimizedToolCalls,
    int OptimizedComCalls,
    double OptimizedTotalElapsedMs,
    double OptimizedComDurationMs,
    double OptimizedMcpOverheadMs,
    int OptimizedTextBytes,
    int OptimizedTextCl100kTokens,
    int OptimizedTextO200kTokens,
    double LatencySpeedupFactor,
    double TokenReductionPct);

internal sealed record CachePerformanceSummary(
    double ColdSummaryElapsedMs,
    double WarmSummaryElapsedMs,
    bool? ColdCacheHit,
    bool? WarmCacheHit,
    int ColdTargetedReads,
    int WarmTargetedReads,
    int ColdFullSnapshots,
    int WarmFullSnapshots,
    double ColdFramesElapsedMs,
    double WarmFramesElapsedMs,
    int ResultStoreHits,
    int ResultStoreMisses);

internal sealed record TierBenchmarkSummary(
    int TargetObjectTier,
    int ObservedPoints,
    int ObservedFrames,
    int ObservedAreas,
    int ObservedTotalObjects,
    BatchCreationComparison? Creation,
    CachePerformanceSummary? CachePerformance,
    MultiObjectResultComparison? MultiObjectResults,
    SolverVsMcpBreakdown? SolverBaselinePolling,
    SolverVsMcpBreakdown? SolverOptimizedBoundedWait,
    LatencyDistribution? InspectionLatency,
    ProcessResourceDelta ResourceUsage,
    int TotalStaDispatches,
    int TotalNativeOapiCalls,
    int TotalFullSnapshots,
    int TotalTargetedReads,
    long TotalQueueWaitMs,
    long TotalComDurationMs);

internal sealed record BulkApiCandidate(
    string InterfaceName,
    string MethodSignature,
    string CurrentGatewayPattern,
    string ExpectedComCallReduction,
    string NumericalEquivalenceVerificationPlan,
    bool ConfirmedInEtabsV22Assembly);
