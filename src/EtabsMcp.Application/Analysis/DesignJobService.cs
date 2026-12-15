using System.Text.Json.Serialization;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Analysis;

public sealed class DesignJobService(
    IEtabsDesignGateway gateway,
    SessionStateMachine session,
    IEtabsConcreteDesignGateway? concreteDesignGateway = null)
{
    public const int MaxWaitSeconds = 60;

    private readonly IEtabsConcreteDesignGateway? concreteDesign = concreteDesignGateway ?? gateway as IEtabsConcreteDesignGateway;
    private readonly object sync = new();
    private DesignJobInfo? current;
    private TaskCompletionSource<DesignJobInfo>? currentCompletion;

    public DesignJobInfo Start(string designType)
    {
        var normalizedType = NormalizeDesignType(designType);
        if (normalizedType == "shear_wall")
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"{DesignCapabilityStatus.NativeOapiUnsupported}: ETABS 22.7 OAPI cDesignShearWall does not expose StartDesign(). Run shear wall design in the ETABS UI, then read results via query_design_summary (shear_wall_pier / shear_wall_spandrel).");
        }

        lock (sync)
        {
            if (session.Snapshot.MutationStateUncertain)
            {
                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    "A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state before running design.");
            }

            if (current?.State == DesignJobState.Running)
            {
                throw new EtabsMcpException(ErrorCode.OperationInProgress, $"Design job {current.JobId} is already running.");
            }

            DemandFreshResults();
            session.StartDesign();
            var completion = new TaskCompletionSource<DesignJobInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            currentCompletion = completion;
            current = new DesignJobInfo($"design-{Guid.NewGuid():N}", normalizedType, DesignJobState.Running, DateTimeOffset.UtcNow, null, null, null);
            _ = ExecuteAsync(current.JobId, normalizedType, completion);
            return current;
        }
    }

    public async Task<DesignJobWaitResult> StartAndWaitAsync(string designType, int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        ValidateWaitSeconds(waitSeconds);
        var started = Start(designType);
        if (waitSeconds == 0)
        {
            return DesignJobWaitResult.From(started, timedOutWaiting: false);
        }

        return await WaitAsync(started.JobId, TimeSpan.FromSeconds(waitSeconds), cancellationToken).ConfigureAwait(false);
    }

    public async Task<DesignJobWaitResult> GetAndWaitAsync(string jobId, int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        ValidateWaitSeconds(waitSeconds);
        if (waitSeconds == 0)
        {
            return DesignJobWaitResult.From(Get(jobId), timedOutWaiting: false);
        }

        return await WaitAsync(jobId, TimeSpan.FromSeconds(waitSeconds), cancellationToken).ConfigureAwait(false);
    }

    public async Task<DesignJobWaitResult> WaitAsync(string jobId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout < TimeSpan.Zero || timeout > TimeSpan.FromSeconds(MaxWaitSeconds))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"waitSeconds must be between 0 and {MaxWaitSeconds}.");
        }

        Task<DesignJobInfo>? completionTask = null;
        DesignJobInfo snapshot;
        lock (sync)
        {
            if (current is null || !string.Equals(current.JobId, jobId, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.JobNotFound, $"Design job '{jobId}' was not found.");
            }

            snapshot = current;
            if (snapshot.State == DesignJobState.Running)
            {
                completionTask = currentCompletion?.Task;
            }
        }

        if (snapshot.State != DesignJobState.Running || completionTask is null || timeout == TimeSpan.Zero)
        {
            return DesignJobWaitResult.From(snapshot, timedOutWaiting: false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var completed = await completionTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return DesignJobWaitResult.From(completed, timedOutWaiting: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var latest = Get(jobId);
            return DesignJobWaitResult.From(latest, timedOutWaiting: latest.State == DesignJobState.Running);
        }
    }

    private static void ValidateWaitSeconds(int waitSeconds)
    {
        if (waitSeconds < 0 || waitSeconds > MaxWaitSeconds)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"waitSeconds must be between 0 and {MaxWaitSeconds}.");
        }
    }

    public DesignJobInfo Get(string jobId)
    {
        lock (sync)
        {
            if (current is null || !string.Equals(current.JobId, jobId, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.JobNotFound, $"Design job '{jobId}' was not found.");
            }

            return current;
        }
    }

    private async Task ExecuteAsync(string jobId, string designType, TaskCompletionSource<DesignJobInfo> completion)
    {
        try
        {
            bool resultsAvailable;
            if (designType == "concrete_slab")
            {
                var gw = concreteDesign ?? throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    "Concrete slab design requires IEtabsConcreteDesignGateway.");
                await gw.RunConcreteSlabDesignAsync(CancellationToken.None).ConfigureAwait(false);
                var punching = await gw.ReadSlabPunchingShearAsync(string.Empty, CancellationToken.None).ConfigureAwait(false);
                resultsAvailable = punching.HasResults;
            }
            else
            {
                await gateway.RunDesignAsync(designType, CancellationToken.None).ConfigureAwait(false);
                resultsAvailable = await gateway.GetDesignResultsAvailableAsync(designType, CancellationToken.None).ConfigureAwait(false);
            }

            session.CompleteDesign();
            Complete(jobId, DesignJobState.Succeeded, resultsAvailable, null, completion);
        }
        catch (Exception exception)
        {
            var (_, safeMessage) = SafeErrorMessages.FromException(exception);
            try
            {
                RestoreSessionAfterFailure();
            }
            finally
            {
                Complete(jobId, DesignJobState.Failed, null, safeMessage, completion);
            }
        }
    }

    private void RestoreSessionAfterFailure()
    {
        if (session.Snapshot.State != SessionConnectionState.Designing)
        {
            return;
        }

        try
        {
            session.FailDesign();
        }
        catch (EtabsMcpException)
        {
            // A concurrent lifecycle transition owns the session state; the job was made terminal before cleanup.
        }
    }

    private void Complete(string jobId, DesignJobState state, bool? resultsAvailable, string? error, TaskCompletionSource<DesignJobInfo> completion)
    {
        DesignJobInfo? completedInfo = null;
        lock (sync)
        {
            if (current?.JobId == jobId)
            {
                current = current with { State = state, CompletedUtc = DateTimeOffset.UtcNow, ResultsAvailable = resultsAvailable, Error = error };
                completedInfo = current;
            }

            if (ReferenceEquals(currentCompletion, completion))
            {
                currentCompletion = null;
            }
        }

        if (completedInfo is not null)
        {
            completion.TrySetResult(completedInfo);
        }
    }

    private void DemandFreshResults()
    {
        if (session.Snapshot.State != SessionConnectionState.ModelOpen)
        {
            throw new EtabsMcpException(ErrorCode.NoModelOpen, "An open model is required to run design.");
        }

        if (!session.Snapshot.ResultsFresh)
        {
            throw new EtabsMcpException(ErrorCode.ResultsStale, "Analysis results are absent or stale for the current model revision. Run analysis first.");
        }
    }

    private static string NormalizeDesignType(string designType)
    {
        var normalized = designType?.Trim().ToLowerInvariant();
        return normalized is "concrete" or "steel" or "concrete_slab" or "shear_wall"
            ? normalized
            : throw new EtabsMcpException(ErrorCode.InvalidDesignType, "designType must be 'concrete', 'steel', 'concrete_slab', or 'shear_wall'.");
    }
}

public sealed record DesignJobWaitResult(
    string JobId,
    string DesignType,
    DesignJobState State,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    bool? ResultsAvailable,
    string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TimedOutWaiting = false)
{
    public static DesignJobWaitResult From(DesignJobInfo info, bool timedOutWaiting) =>
        new(info.JobId, info.DesignType, info.State, info.StartedUtc, info.CompletedUtc, info.ResultsAvailable, info.Error, timedOutWaiting);
}
