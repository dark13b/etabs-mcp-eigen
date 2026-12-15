using System.ComponentModel;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class ResultHandleTools(
    IResultStore store,
    SessionStateMachine session,
    ResultPresentationService presentation,
    PermissionPolicy permissions,
    ToolExecutor executor,
    IEtabsModelMetadataReader? metadataReader = null)
{
    public const string HistoricalSnapshotScope = "historical_snapshot_re_query_to_verify_current";

    [McpServerTool(Name = "get_result_page", ReadOnly = true, OpenWorld = false)]
    [Description("Read or filter stored analysis/design results by column, value range, or governing rank.")]
    public Task<CallToolResult> GetResultPage(
        string resultId, ResultDetail detail = ResultDetail.Compact, string? cursor = null, int limit = 25,
        string[]? columns = null, ResultFilter? filter = null, string? rankBy = null,
        ResultRank rank = ResultRank.Natural, int? top = null,
        CancellationToken cancellationToken = default) =>
        executor.ExecuteAsync("get_result_page", async token =>
        {
            // Enforce authorization BEFORE inspecting store descriptors so InspectOnly
            // callers cannot probe whether a result handle exists (AUD-04).
            permissions.Demand(PermissionOperation.ReadAnalysisResults);

            if (!ResultId.IsValid(resultId) || !store.TryGetDescriptor(resultId, out var descriptor) || descriptor is null)
            {
                throw new EtabsMcpException(ErrorCode.ResultNotFound,
                    "The requested result is not available. Run the originating result query again.");
            }

            var current = DemandCurrentSession(descriptor.Family);
            if (current.MutationStateUncertain)
            {
                throw new EtabsMcpException(ErrorCode.ResultStale,
                    "Model state is uncertain after an abandoned mutation; historical result handles cannot be presented as current results.");
            }

            var binding = CreateCurrentBinding(current, descriptor.Family);
            if (!current.ResultsFresh
                && string.Equals(descriptor.Binding.ModelInstanceId, current.ModelInstanceId, StringComparison.Ordinal)
                && string.Equals(descriptor.Binding.ModelRevision, current.ModelRevision, StringComparison.Ordinal)
                && (IsAnalysisFamily(descriptor.Family)
                    ? descriptor.Binding.AnalysisGeneration == current.AnalysisGeneration
                    : descriptor.Binding.DesignGeneration == current.DesignGeneration))
            {
                throw new EtabsMcpException(ErrorCode.ResultsStale,
                    "Analysis or design results are absent or stale; the result handle is not current.");
            }

            if (metadataReader is not null)
            {
                var probe = await metadataReader.ReadLightProbeAsync(token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(current.ModelPath)
                    && !string.IsNullOrWhiteSpace(probe.ModelPath)
                    && !string.Equals(Path.GetFullPath(current.ModelPath), Path.GetFullPath(probe.ModelPath), StringComparison.OrdinalIgnoreCase))
                {
                    throw new EtabsMcpException(ErrorCode.ResultModelMismatch,
                        "The open ETABS model changed externally; the historical result handle is no longer valid.");
                }

                if (!probe.IsLocked)
                {
                    throw new EtabsMcpException(ErrorCode.ResultsStale,
                        "The ETABS model is currently unlocked (likely modified externally in the GUI); historical result handles cannot be presented as verified current results. Re-run analysis/design and query fresh results.");
                }
            }

            var presented = ReadAndPresent(descriptor.Family, resultId, binding, detail, cursor, limit, columns, filter, rankBy, rank, top);
            return (object)(presented with { ResultSnapshotScope = HistoricalSnapshotScope });
        }, cancellationToken);

    private ResultResponse ReadAndPresent(
        ResultFamily family,
        string resultId,
        ResultBinding binding,
        ResultDetail detail,
        string? cursor,
        int limit,
        IReadOnlyList<string>? columns,
        ResultFilter? filter,
        string? rankBy,
        ResultRank rank,
        int? top) => family switch
        {
            ResultFamily.BaseReactions => presentation.Present(store.GetById<BaseReactionResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.JointDisplacements => presentation.Present(store.GetById<JointDisplacementResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.JointReactions => presentation.Present(store.GetById<JointReactionResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.FrameForces => presentation.Present(store.GetById<FrameForceResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.AreaForces => presentation.Present(store.GetById<AreaForceResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ShellStresses => presentation.Present(store.GetById<ShellStressResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.PierForces => presentation.Present(store.GetById<PierForceResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.SpandrelForces => presentation.Present(store.GetById<SpandrelForceResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.StoryDrifts => presentation.Present(store.GetById<StoryDriftResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ModalParticipation => presentation.Present(store.GetById<ModalParticipationResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.SteelDesign => presentation.Present(store.GetById<SteelDesignSummary>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ConcreteBeamDesign => presentation.Present(store.GetById<ConcreteBeamDesignSummary>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ConcreteColumnDesign => presentation.Present(store.GetById<ConcreteColumnDesignSummary>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ShearWallPierDesign => presentation.Present(store.GetById<ShearWallPierDesignSummary>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.ShearWallSpandrelDesign => presentation.Present(store.GetById<ShearWallSpandrelDesignSummary>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            ResultFamily.SlabPunchingShear => presentation.Present(store.GetById<SlabPunchingShearResult>(resultId, family, binding), detail, cursor, limit, columns, filter, rankBy, rank, top),
            _ => throw new EtabsMcpException(ErrorCode.ResultTypeMismatch, "The requested result family is not supported.")
        };

    private void DemandPermission(ResultFamily family)
    {
        permissions.Demand(PermissionOperation.ReadAnalysisResults);
    }

    private SessionSnapshot DemandCurrentSession(ResultFamily family)
    {
        var current = session.Snapshot;
        if (current.State == SessionConnectionState.Designing)
        {
            throw new EtabsMcpException(ErrorCode.OperationInProgress, "Design is running; wait for it to finish before reading a result handle.");
        }

        if (current.State != SessionConnectionState.ModelOpen || string.IsNullOrWhiteSpace(current.ModelInstanceId))
        {
            throw new EtabsMcpException(ErrorCode.NoModelOpen, "An open model is required to read a result handle.");
        }

        return current;
    }

    private static ResultBinding CreateCurrentBinding(SessionSnapshot snapshot, ResultFamily family) =>
        new(snapshot.ModelInstanceId!, snapshot.ModelRevision, family,
            IsAnalysisFamily(family) ? snapshot.AnalysisGeneration : null,
            IsDesignFamily(family) ? snapshot.DesignGeneration : null);

    private static bool IsAnalysisFamily(ResultFamily family) => family is
        ResultFamily.BaseReactions or ResultFamily.JointDisplacements or ResultFamily.JointReactions or
        ResultFamily.FrameForces or ResultFamily.AreaForces or ResultFamily.ShellStresses or
        ResultFamily.PierForces or ResultFamily.SpandrelForces or ResultFamily.StoryDrifts or
        ResultFamily.ModalParticipation;

    private static bool IsDesignFamily(ResultFamily family) => family is
        ResultFamily.SteelDesign or ResultFamily.ConcreteBeamDesign or ResultFamily.ConcreteColumnDesign
        or ResultFamily.ShearWallPierDesign or ResultFamily.ShearWallSpandrelDesign or ResultFamily.SlabPunchingShear;
}
