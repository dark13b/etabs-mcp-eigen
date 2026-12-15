using System.Text.Json.Serialization;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Analysis;

public sealed class AnalysisJobService(IEtabsAnalysisGateway gateway, SessionStateMachine session)
{
    public const int MaxWaitSeconds = 60;
    private static readonly TimeSpan QueuedCancelSettleWindow = TimeSpan.FromMilliseconds(50);

    private readonly object sync = new();
    private AnalysisJobInfo? current;
    private CancellationTokenSource? currentCts;
    private Task? currentExecution;
    private TaskCompletionSource<AnalysisJobInfo>? currentCompletion;

    public Task<AnalysisValidationInfo> ValidateAsync(CancellationToken cancellationToken = default) =>
        gateway.ValidateAnalysisAsync(cancellationToken);

    public AnalysisJobInfo Start()
    {
        lock (sync)
        {
            if (session.Snapshot.MutationStateUncertain)
            {
                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    "A previous mutating ETABS call timed out or was cancelled while executing in COM. Reconcile model state before running analysis.");
            }

            if (current?.State == AnalysisJobState.Running)
            {
                throw new EtabsMcpException(ErrorCode.OperationInProgress, $"Analysis job {current.JobId} is already running.");
            }

            session.StartAnalysis();
            currentCts?.Dispose();
            var cts = new CancellationTokenSource();
            var completion = new TaskCompletionSource<AnalysisJobInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            currentCts = cts;
            currentCompletion = completion;
            current = new AnalysisJobInfo($"analysis-{Guid.NewGuid():N}", AnalysisJobState.Running, DateTimeOffset.UtcNow, null, null);
            currentExecution = ExecuteAsync(current.JobId, cts, completion);
            return current;
        }
    }

    public async Task<AnalysisJobWaitResult> StartAndWaitAsync(int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        ValidateWaitSeconds(waitSeconds);
        var started = Start();
        if (waitSeconds == 0)
        {
            return AnalysisJobWaitResult.From(started, timedOutWaiting: false);
        }

        return await WaitAsync(started.JobId, TimeSpan.FromSeconds(waitSeconds), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AnalysisJobWaitResult> GetAndWaitAsync(string jobId, int waitSeconds = 0, CancellationToken cancellationToken = default)
    {
        ValidateWaitSeconds(waitSeconds);
        if (waitSeconds == 0)
        {
            return AnalysisJobWaitResult.From(Get(jobId), timedOutWaiting: false);
        }

        return await WaitAsync(jobId, TimeSpan.FromSeconds(waitSeconds), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AnalysisJobWaitResult> WaitAsync(string jobId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (timeout < TimeSpan.Zero || timeout > TimeSpan.FromSeconds(MaxWaitSeconds))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"waitSeconds must be between 0 and {MaxWaitSeconds}.");
        }

        Task<AnalysisJobInfo>? completionTask = null;
        AnalysisJobInfo snapshot;
        lock (sync)
        {
            if (current is null || !string.Equals(current.JobId, jobId, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.JobNotFound, $"Analysis job '{jobId}' was not found.");
            }

            snapshot = current;
            if (snapshot.State == AnalysisJobState.Running)
            {
                completionTask = currentCompletion?.Task;
            }
        }

        if (snapshot.State != AnalysisJobState.Running || completionTask is null || timeout == TimeSpan.Zero)
        {
            return AnalysisJobWaitResult.From(snapshot, timedOutWaiting: false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            var completed = await completionTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return AnalysisJobWaitResult.From(completed, timedOutWaiting: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var latest = Get(jobId);
            return AnalysisJobWaitResult.From(latest, timedOutWaiting: latest.State == AnalysisJobState.Running);
        }
    }

    private static void ValidateWaitSeconds(int waitSeconds)
    {
        if (waitSeconds < 0 || waitSeconds > MaxWaitSeconds)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"waitSeconds must be between 0 and {MaxWaitSeconds}.");
        }
    }

    public AnalysisJobInfo Get(string jobId)
    {
        lock (sync)
        {
            if (current is null || !string.Equals(current.JobId, jobId, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.JobNotFound, $"Analysis job '{jobId}' was not found.");
            }

            return current;
        }
    }

    public object GetCancellationStatus(string jobId) => Cancel(jobId);

    public object Cancel(string jobId) => CancelAsync(jobId).GetAwaiter().GetResult();

    public async Task<object> CancelAsync(string jobId)
    {
        CancellationTokenSource? ctsToCancel = null;
        Task? executionTask = null;
        AnalysisJobInfo snapshot;
        lock (sync)
        {
            if (current is null || !string.Equals(current.JobId, jobId, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.JobNotFound, $"Analysis job '{jobId}' was not found.");
            }

            snapshot = current;
            if (snapshot.State == AnalysisJobState.Running)
            {
                ctsToCancel = currentCts;
                executionTask = currentExecution;
            }
        }

        if (snapshot.State != AnalysisJobState.Running)
        {
            return new
            {
                job_id = snapshot.JobId,
                state = snapshot.State.ToString(),
                cancellation_supported = false,
                cancelled = snapshot.State == AnalysisJobState.Cancelled,
                reason = $"Analysis job is already in terminal state {snapshot.State}."
            };
        }

        try
        {
            ctsToCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Job already completed concurrently.
        }

        // Allow an already-cancelled queued item's async continuation to settle deterministically
        // without blocking on a running ETABS COM solver (which ignores cancellation and runs to completion).
        if (executionTask is not null)
        {
            await Task.WhenAny(executionTask, Task.Delay(QueuedCancelSettleWindow)).ConfigureAwait(false);
        }

        var updated = Get(jobId);
        if (updated.State == AnalysisJobState.Cancelled)
        {
            return new
            {
                job_id = updated.JobId,
                state = updated.State.ToString(),
                cancellation_supported = true,
                cancelled = true,
                reason = "Queued analysis job was cancelled before entering ETABS COM."
            };
        }

        return new
        {
            job_id = updated.JobId,
            state = updated.State.ToString(),
            cancellation_supported = false,
            cancelled = false,
            reason = "ETABS 22 exposes no stop-analysis API; the submitted solver operation continues to completion."
        };
    }

    private async Task ExecuteAsync(string jobId, CancellationTokenSource cts, TaskCompletionSource<AnalysisJobInfo> completion)
    {
        try
        {
            await gateway.RunAnalysisAsync(cts.Token).ConfigureAwait(false);
            session.CompleteAnalysis();
            Complete(jobId, AnalysisJobState.Succeeded, null, cts, completion);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            try
            {
                RestoreSessionAfterFailure();
            }
            finally
            {
                Complete(jobId, AnalysisJobState.Cancelled, SafeErrorMessages.CancelledBeforeExecutionMessage, cts, completion);
            }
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
                Complete(jobId, AnalysisJobState.Failed, safeMessage, cts, completion);
            }
        }
    }

    private void RestoreSessionAfterFailure()
    {
        if (session.Snapshot.State != SessionConnectionState.Analyzing)
        {
            return;
        }

        try
        {
            session.FailAnalysis();
        }
        catch (EtabsMcpException)
        {
            // A concurrent lifecycle transition owns the session state; the job still becomes terminal.
        }
    }

    private void Complete(string jobId, AnalysisJobState state, string? error, CancellationTokenSource cts, TaskCompletionSource<AnalysisJobInfo> completion)
    {
        AnalysisJobInfo? completedInfo = null;
        lock (sync)
        {
            if (current?.JobId == jobId)
            {
                current = current with { State = state, CompletedUtc = DateTimeOffset.UtcNow, Error = error };
                completedInfo = current;
            }

            if (ReferenceEquals(currentCts, cts))
            {
                currentCts = null;
                currentExecution = null;
                currentCompletion = null;
            }
        }

        cts.Dispose();
        if (completedInfo is not null)
        {
            completion.TrySetResult(completedInfo);
        }
    }
}

public sealed record AnalysisJobWaitResult(
    string JobId,
    AnalysisJobState State,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    string? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool TimedOutWaiting = false)
{
    public static AnalysisJobWaitResult From(AnalysisJobInfo info, bool timedOutWaiting) =>
        new(info.JobId, info.State, info.StartedUtc, info.CompletedUtc, info.Error, timedOutWaiting);
}
