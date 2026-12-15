using System.Collections.Concurrent;
using System.Diagnostics;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Etabs.Threading;

public sealed class EtabsOperationQueue : IAsyncDisposable
{
    /// <summary>
    /// Upper bound on operations awaiting the single ETABS API worker thread.
    /// Without this bound a client that issues many concurrent tool calls can
    /// grow the pending-work backlog without limit while each caller blocks up
    /// to its own timeout; this mirrors the fixed caps already applied to
    /// confirmation grants and change-set plans.
    /// </summary>
    public const int MaxQueuedOperations = 64;

    public static readonly TimeSpan DefaultShutdownJoinTimeout = TimeSpan.FromSeconds(5);

    private readonly BlockingCollection<IWorkItem> workItems = new(MaxQueuedOperations);
    private readonly Thread worker;
    private readonly TimeSpan shutdownJoinTimeout;
    private readonly Action<EtabsOperationKind>? onAbandonedMutation;
    private IWorkItem? activeItem;
    private int disposedFlag;

    public QueueDisposalDiagnostics? LastDisposal { get; private set; }

    public bool HasActiveWork => Volatile.Read(ref activeItem) is not null;

    public EtabsOperationQueue(
        Action<EtabsOperationKind>? onAbandonedMutation = null,
        TimeSpan? shutdownJoinTimeout = null)
    {
        this.onAbandonedMutation = onAbandonedMutation;
        this.shutdownJoinTimeout = shutdownJoinTimeout ?? DefaultShutdownJoinTimeout;
        if (this.shutdownJoinTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(shutdownJoinTimeout));
        }

        worker = new Thread(Run)
        {
            IsBackground = true,
            Name = "ETABS API Gateway"
        };

        if (OperatingSystem.IsWindows())
        {
            worker.SetApartmentState(ApartmentState.STA);
        }

        worker.Start();
    }

    public Task<T> InvokeAsync<T>(
        Func<T> operation,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(operation, timeout, EtabsOperationKind.ReadOnly, cancellationToken, cancelOnlyWhileQueued: false);

    public Task<T> InvokeAsync<T>(
        Func<T> operation,
        TimeSpan timeout,
        EtabsOperationKind kind,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(operation, timeout, kind, cancellationToken, cancelOnlyWhileQueued: false);

    public async Task<T> InvokeAsync<T>(
        Func<T> operation,
        TimeSpan timeout,
        EtabsOperationKind kind,
        CancellationToken cancellationToken,
        bool cancelOnlyWhileQueued)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposedFlag) != 0, this);
        ArgumentNullException.ThrowIfNull(operation);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var timeoutMs = (long)Math.Min(Math.Ceiling(timeout.TotalMilliseconds), int.MaxValue);
        var deadlineTicks = Environment.TickCount64 + timeoutMs;
        var telemetry = TelemetryContext.Current;
        var enqueuedAt = Stopwatch.GetTimestamp();
        var item = new WorkItem<T>(operation, kind, timeout, deadlineTicks, cancellationToken, telemetry, enqueuedAt);

        bool added;
        try
        {
            added = workItems.TryAdd(item, 0, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            throw new ObjectDisposedException(nameof(EtabsOperationQueue));
        }

        if (!added)
        {
            throw new EtabsMcpException(
                ErrorCode.QueueCapacityExceeded,
                $"At most {MaxQueuedOperations} queued ETABS operations are allowed at once; retry once an earlier call completes.");
        }

        // When cancelOnlyWhileQueued is true (e.g. ETABS 22 RunAnalysis where COM cannot be stopped),
        // cancellation may only abort the item while still Queued; once Running in COM, the caller
        // continues awaiting the solver to completion without abandoning or corrupting session state.
        using var queuedCancelRegistration = cancelOnlyWhileQueued && cancellationToken.CanBeCanceled
            ? cancellationToken.Register(static state => ((IWorkItem)state!).TryCancelBeforeExecution(), item)
            : default;

        try
        {
            var waitTask = cancelOnlyWhileQueued
                ? item.Completion.Task.WaitAsync(timeout)
                : item.Completion.Task.WaitAsync(timeout, cancellationToken);
            return await waitTask.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            if (item.TryExpireBeforeExecution())
            {
                throw CreateQueuedTimeoutException(timeout);
            }

            if (item.TryTransition(WorkItemState.Running, WorkItemState.RunningCallerAbandoned))
            {
                if (kind != EtabsOperationKind.ReadOnly)
                {
                    onAbandonedMutation?.Invoke(kind);
                    throw new EtabsMcpException(
                        ErrorCode.UncertainMutationState,
                        $"The mutating ETABS API call exceeded the {timeout.TotalSeconds:0.###} second timeout while executing inside COM. Its completion state is indeterminate; reconcile model state before retrying.");
                }

                throw new EtabsMcpException(
                    ErrorCode.OperationTimeout,
                    $"The ETABS API call exceeded the {timeout.TotalSeconds:0.###} second timeout while executing inside COM. Check the ETABS window for a modal dialog.");
            }

            if (item.State == WorkItemState.ExpiredBeforeExecution)
            {
                throw CreateQueuedTimeoutException(timeout);
            }

            if (item.State == WorkItemState.Completed)
            {
                return await item.Completion.Task.ConfigureAwait(false);
            }

            throw new EtabsMcpException(
                ErrorCode.OperationTimeout,
                $"The ETABS API call exceeded the {timeout.TotalSeconds:0.###} second timeout. Check the ETABS window for a modal dialog.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (item.TryCancelBeforeExecution() || item.State == WorkItemState.CancelledBeforeExecution)
            {
                throw;
            }

            if (!cancelOnlyWhileQueued
                && item.TryTransition(WorkItemState.Running, WorkItemState.RunningCallerAbandoned)
                && kind != EtabsOperationKind.ReadOnly)
            {
                onAbandonedMutation?.Invoke(kind);
                throw new EtabsMcpException(
                    ErrorCode.UncertainMutationState,
                    "The mutating ETABS API call was cancelled while executing inside COM. Its completion state is indeterminate; reconcile model state before retrying.");
            }

            throw;
        }
        catch (OperationCanceledException) when (item.State == WorkItemState.ExpiredBeforeExecution)
        {
            throw CreateQueuedTimeoutException(timeout);
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposedFlag, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        workItems.CompleteAdding();

        var cancelledQueued = 0;
        while (workItems.TryTake(out var queuedItem))
        {
            if (queuedItem.TryCancelBeforeExecution())
            {
                cancelledQueued++;
            }
        }

        if (worker.Join(shutdownJoinTimeout))
        {
            workItems.Dispose();
            LastDisposal = new QueueDisposalDiagnostics(QueueDisposalOutcome.Clean, cancelledQueued, null);
        }
        else
        {
            // Never call Thread.Abort, never release COM off-thread, and never dispose workItems
            // while the STA worker thread may still touch it upon returning from a blocked COM call.
            LastDisposal = new QueueDisposalDiagnostics(
                QueueDisposalOutcome.WorkerStillBlockedInCom,
                cancelledQueued,
                Volatile.Read(ref activeItem)?.State);
        }

        return ValueTask.CompletedTask;
    }

    private void Run()
    {
        foreach (var item in workItems.GetConsumingEnumerable())
        {
            if (Volatile.Read(ref disposedFlag) != 0 || item.IsCancellationRequested)
            {
                item.TryCancelBeforeExecution();
                continue;
            }

            if (item.IsExpired(Environment.TickCount64))
            {
                item.TryExpireBeforeExecution();
                continue;
            }

            if (!item.TryStart())
            {
                continue;
            }

            Volatile.Write(ref activeItem, item);
            try
            {
                item.Execute();
            }
            finally
            {
                Volatile.Write(ref activeItem, null);
            }
        }
    }

    private static EtabsMcpException CreateQueuedTimeoutException(TimeSpan timeout) => new(
        ErrorCode.OperationTimeout,
        $"The queued ETABS API call expired after {timeout.TotalSeconds:0.###} seconds before execution and was cancelled.");

    private interface IWorkItem
    {
        WorkItemState State { get; }
        bool IsCancellationRequested { get; }
        bool IsExpired(long nowTicks);
        bool TryStart();
        bool TryCancelBeforeExecution();
        bool TryExpireBeforeExecution();
        void Execute();
    }

    private sealed class WorkItem<T>(
        Func<T> operation,
        EtabsOperationKind kind,
        TimeSpan timeout,
        long deadlineTicks,
        CancellationToken cancellationToken,
        TelemetryScope? telemetry,
        long enqueuedAt) : IWorkItem
    {
        private int state = (int)WorkItemState.Queued;

        public WorkItemState State => (WorkItemState)Volatile.Read(ref state);
        public EtabsOperationKind Kind => kind;
        public bool IsCancellationRequested => cancellationToken.IsCancellationRequested;
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool IsExpired(long nowTicks) => nowTicks >= deadlineTicks;

        public bool TryTransition(WorkItemState expected, WorkItemState next) =>
            Interlocked.CompareExchange(ref state, (int)next, (int)expected) == (int)expected;

        public bool TryStart() => TryTransition(WorkItemState.Queued, WorkItemState.Running);

        public bool TryCancelBeforeExecution()
        {
            if (!TryTransition(WorkItemState.Queued, WorkItemState.CancelledBeforeExecution))
            {
                return false;
            }

            Completion.TrySetCanceled(cancellationToken);
            return true;
        }

        public bool TryExpireBeforeExecution()
        {
            if (!TryTransition(WorkItemState.Queued, WorkItemState.ExpiredBeforeExecution))
            {
                return false;
            }

            Completion.TrySetException(CreateQueuedTimeoutException(timeout));
            return true;
        }

        public void Execute()
        {
            var startedAt = Stopwatch.GetTimestamp();
            telemetry?.RecordQueueWait((long)Stopwatch.GetElapsedTime(enqueuedAt, startedAt).TotalMilliseconds);
            try
            {
                using var _ = TelemetryContext.PushExistingScope(telemetry);
                var result = operation();
                telemetry?.RecordComCall((long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                if (TryTransition(WorkItemState.Running, WorkItemState.Completed))
                {
                    Completion.TrySetResult(result);
                }
                else
                {
                    TryTransition(WorkItemState.RunningCallerAbandoned, WorkItemState.UnknownCompletion);
                    Completion.TrySetResult(result);
                }
            }
            catch (Exception exception)
            {
                telemetry?.RecordComCall((long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                if (TryTransition(WorkItemState.Running, WorkItemState.Failed))
                {
                    Completion.TrySetException(exception);
                }
                else
                {
                    TryTransition(WorkItemState.RunningCallerAbandoned, WorkItemState.UnknownCompletion);
                }
            }
        }
    }
}
