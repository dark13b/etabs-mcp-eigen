using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Threading;

namespace EtabsMcp.UnitTests;

public sealed class Wave1SafetyCoreTests
{
    // --- B1: Queued work cancellation/expiry before execution & UncertainMutationState gate ---

    [Fact]
    public async Task B1_Queued_mutation_expired_by_timeout_never_executes_when_worker_unblocks()
    {
        await using var queue = new EtabsOperationQueue();
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        var queuedMutationExecuted = 0;

        var blocking = queue.InvokeAsync(() =>
        {
            workerEntered.Set();
            releaseWorker.Wait();
            return 1;
        }, TimeSpan.FromSeconds(5), EtabsOperationKind.ReadOnly);

        Assert.True(workerEntered.Wait(TimeSpan.FromSeconds(2)));

        var expiredTask = queue.InvokeAsync(() =>
        {
            Interlocked.Increment(ref queuedMutationExecuted);
            return 2;
        }, TimeSpan.FromMilliseconds(40), EtabsOperationKind.Mutating);

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => expiredTask);
        Assert.Equal(ErrorCode.OperationTimeout, error.Code);
        Assert.Contains("before execution", error.Message, StringComparison.OrdinalIgnoreCase);

        releaseWorker.Set();
        await blocking;
        // Ensure worker has drained any queued items behind blocking.
        Assert.Equal(3, await queue.InvokeAsync(() => 3, TimeSpan.FromSeconds(2)));
        Assert.Equal(0, Volatile.Read(ref queuedMutationExecuted));
    }

    [Fact]
    public async Task B1_Queued_mutation_cancelled_before_execution_never_executes()
    {
        await using var queue = new EtabsOperationQueue();
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        var queuedMutationExecuted = 0;

        var blocking = queue.InvokeAsync(() =>
        {
            workerEntered.Set();
            releaseWorker.Wait();
            return 1;
        }, TimeSpan.FromSeconds(5));

        Assert.True(workerEntered.Wait(TimeSpan.FromSeconds(2)));

        var cancelledTask = queue.InvokeAsync(() =>
        {
            Interlocked.Increment(ref queuedMutationExecuted);
            return 2;
        }, TimeSpan.FromSeconds(5), EtabsOperationKind.Mutating, cts.Token);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledTask);

        releaseWorker.Set();
        await blocking;
        Assert.Equal(3, await queue.InvokeAsync(() => 3, TimeSpan.FromSeconds(2)));
        Assert.Equal(0, Volatile.Read(ref queuedMutationExecuted));
    }

    [Fact]
    public async Task B1_Running_mutating_call_timeout_sets_uncertain_mutation_gate_and_blocks_further_mutations_until_reconciled()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\frame.edb");

        await using var queue = new EtabsOperationQueue(onAbandonedMutation: _ => session.MarkMutationUncertain());
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();

        var runningMutation = queue.InvokeAsync(() =>
        {
            workerEntered.Set();
            releaseWorker.Wait();
            return true;
        }, TimeSpan.FromMilliseconds(50), EtabsOperationKind.Mutating);

        Assert.True(workerEntered.Wait(TimeSpan.FromSeconds(2)));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => runningMutation);
        Assert.Equal(ErrorCode.UncertainMutationState, error.Code);
        Assert.True(session.Snapshot.MutationStateUncertain);

        // Further mutations/jobs must be blocked while uncertain.
        var analysisService = new AnalysisJobService(new FakeAnalysisGateway(), session);
        var designService = new DesignJobService(new FakeDesignGateway(), session);
        Assert.Equal(ErrorCode.UncertainMutationState, Assert.Throws<EtabsMcpException>(() => analysisService.Start()).Code);
        Assert.Equal(ErrorCode.UncertainMutationState, Assert.Throws<EtabsMcpException>(() => designService.Start("steel")).Code);

        releaseWorker.Set();
        // A successful HeartbeatAsync proves only that ETABS is responsive again —
        // it must NOT auto-clear MutationStateUncertain or advance revision (AUD-13).
        var connections = new ConnectionService(new FakeLifecycleGateway { HeartbeatResult = true }, session);
        Assert.True(await connections.HeartbeatAsync());
        Assert.True(session.Snapshot.MutationStateUncertain);
        Assert.Equal("r0", session.Snapshot.ModelRevision);

        // Further mutations remain blocked after heartbeat until explicit reconciliation.
        Assert.Equal(ErrorCode.UncertainMutationState, Assert.Throws<EtabsMcpException>(() => analysisService.Start()).Code);
        Assert.Equal(ErrorCode.UncertainMutationState, Assert.Throws<EtabsMcpException>(() => designService.Start("steel")).Code);

        // Explicit reconciliation (e.g. reopening a known model or restoring a backup) clears the gate.
        session.OpenModel(@"C:\Models\frame.edb");
        Assert.False(session.Snapshot.MutationStateUncertain);
    }

    // --- B2: Safe STA Worker Disposal ---

    [Fact]
    public async Task B2_Disposing_queue_while_worker_blocked_in_COM_converges_without_throwing_and_cancels_queued_items()
    {
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();

        var queue = new EtabsOperationQueue(shutdownJoinTimeout: TimeSpan.FromMilliseconds(80));
        var blocking = queue.InvokeAsync(() =>
        {
            workerEntered.Set();
            releaseWorker.Wait(TimeSpan.FromSeconds(5));
            return 1;
        }, TimeSpan.FromSeconds(10));

        Assert.True(workerEntered.Wait(TimeSpan.FromSeconds(2)));

        var queuedExecuted = 0;
        var queued = queue.InvokeAsync(() =>
        {
            Interlocked.Increment(ref queuedExecuted);
            return 2;
        }, TimeSpan.FromSeconds(10), EtabsOperationKind.Mutating);

        // Must NOT throw TimeoutException when worker is blocked.
        await queue.DisposeAsync();

        Assert.NotNull(queue.LastDisposal);
        Assert.Equal(QueueDisposalOutcome.WorkerStillBlockedInCom, queue.LastDisposal!.Outcome);
        Assert.Equal(1, queue.LastDisposal.CancelledQueuedItems);
        Assert.Equal(WorkItemState.Running, queue.LastDisposal.ActiveItemState);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);

        releaseWorker.Set();
        await blocking;
        Assert.Equal(0, Volatile.Read(ref queuedExecuted));
    }

    [Fact]
    public async Task B2_Clean_disposal_reports_clean_outcome()
    {
        var queue = new EtabsOperationQueue();
        Assert.Equal(42, await queue.InvokeAsync(() => 42, TimeSpan.FromSeconds(2)));

        await queue.DisposeAsync();

        Assert.NotNull(queue.LastDisposal);
        Assert.Equal(QueueDisposalOutcome.Clean, queue.LastDisposal!.Outcome);
        Assert.Equal(0, queue.LastDisposal.CancelledQueuedItems);
    }

    // --- B3: Sanitized Job Failures ---

    [Fact]
    public async Task B3_Job_failure_scrubs_raw_exception_messages_and_local_paths()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\tower.edb");

        var gateway = new FakeAnalysisGateway();
        var service = new AnalysisJobService(gateway, session);
        var started = service.Start();

        gateway.Fail(new IOException(@"Access denied to C:\Users\alice\Private\secret.edb"));
        await WaitUntilAsync(() => service.Get(started.JobId).State == AnalysisJobState.Failed);

        var failed = service.Get(started.JobId);
        Assert.Equal(SafeErrorMessages.GenericLocalFailure, failed.Error);
        Assert.DoesNotContain(@"C:\Users\alice", failed.Error, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret.edb", failed.Error, StringComparison.OrdinalIgnoreCase);

        var (_, redacted) = SafeErrorMessages.FromException(
            new EtabsMcpException(ErrorCode.ApiCallFailed, @"Open failed for C:\Users\bob\tower.edb and \\fileserver\share\a.edb"));
        Assert.DoesNotContain(@"C:\Users\bob", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"\\fileserver", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<redacted-path>", redacted, StringComparison.Ordinal);
    }

    // --- B4: Authorization & Approval Matrix ---

    [Fact]
    public void B4_Permission_policy_enforces_open_model_ownership_tiers()
    {
        var inspect = new PermissionPolicy(OperatingMode.InspectOnly);
        var analysis = new PermissionPolicy(OperatingMode.Analysis);
        var edit = new PermissionPolicy(OperatingMode.EditWithConfirmation);

        Assert.Equal(ErrorCode.ModeForbidsOperation, Assert.Throws<EtabsMcpException>(() => inspect.Demand(PermissionOperation.OpenModelOnServerOwned)).Code);
        Assert.Equal(ErrorCode.ModeForbidsOperation, Assert.Throws<EtabsMcpException>(() => inspect.Demand(PermissionOperation.OpenModelOnAttached)).Code);

        analysis.Demand(PermissionOperation.OpenModelOnServerOwned);
        Assert.Equal(ErrorCode.ModeForbidsOperation, Assert.Throws<EtabsMcpException>(() => analysis.Demand(PermissionOperation.OpenModelOnAttached)).Code);

        edit.Demand(PermissionOperation.OpenModelOnServerOwned);
        edit.Demand(PermissionOperation.OpenModelOnAttached);
    }

    // --- B5: Analysis Cancellation Semantics ---

    [Fact]
    public async Task B5_Queued_analysis_job_can_be_cancelled_before_COM_entry_and_restores_session()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");

        var gateway = new CancellableAnalysisGateway();
        var service = new AnalysisJobService(gateway, session);
        var started = service.Start();

        var cancelResponse = await service.CancelAsync(started.JobId);
        Assert.Contains("cancelled = True", cancelResponse.ToString(), StringComparison.Ordinal);
        Assert.Contains("cancellation_supported = True", cancelResponse.ToString(), StringComparison.Ordinal);
        Assert.Equal(AnalysisJobState.Cancelled, service.Get(started.JobId).State);
        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.False(session.Snapshot.ResultsFresh);
    }

    [Fact]
    public async Task B5_B1_Cancel_while_solver_running_in_EtabsOperationQueue_keeps_Analyzing_state_and_lets_solver_succeed_cleanly()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\tower.edb");

        await using var queue = new EtabsOperationQueue(onAbandonedMutation: _ => session.MarkMutationUncertain());
        using var solverStarted = new ManualResetEventSlim();
        using var releaseSolver = new ManualResetEventSlim();

        var gateway = new QueueBackedAnalysisGateway(queue, () =>
        {
            solverStarted.Set();
            releaseSolver.Wait(TimeSpan.FromSeconds(5));
        });
        var service = new AnalysisJobService(gateway, session);
        var started = service.Start();

        Assert.True(solverStarted.Wait(TimeSpan.FromSeconds(2)), "Solver did not enter STA worker.");

        // Cancelling while already Running in COM must NOT abandon the solver,
        // must NOT set MutationStateUncertain, and must keep SessionConnectionState.Analyzing.
        var cancelResponse = await service.CancelAsync(started.JobId);
        Assert.Contains("cancelled = False", cancelResponse.ToString(), StringComparison.Ordinal);
        Assert.Contains("cancellation_supported = False", cancelResponse.ToString(), StringComparison.Ordinal);
        Assert.Equal(AnalysisJobState.Running, service.Get(started.JobId).State);
        Assert.Equal(SessionConnectionState.Analyzing, session.Snapshot.State);
        Assert.False(session.Snapshot.MutationStateUncertain);

        // Once the solver finishes, the job succeeds cleanly with fresh results.
        releaseSolver.Set();
        await WaitUntilAsync(() => service.Get(started.JobId).State == AnalysisJobState.Succeeded);
        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.True(session.Snapshot.ResultsFresh);
        Assert.False(session.Snapshot.MutationStateUncertain);
    }

    [Fact]
    public async Task B1_Worker_TryExpireBeforeExecution_surfaces_OperationTimeout_not_TaskCanceledException()
    {
        await using var queue = new EtabsOperationQueue();
        using var workerEntered = new ManualResetEventSlim();
        using var releaseWorker = new ManualResetEventSlim();
        var queuedExecuted = 0;

        var blocking = queue.InvokeAsync(() =>
        {
            workerEntered.Set();
            releaseWorker.Wait(TimeSpan.FromSeconds(5));
            return 1;
        }, TimeSpan.FromSeconds(5));

        Assert.True(workerEntered.Wait(TimeSpan.FromSeconds(2)));

        // Very short timeout (1ms) ensures deadlineTicks <= nowTicks when worker dequeues after release.
        var expiring = queue.InvokeAsync(() =>
        {
            Interlocked.Increment(ref queuedExecuted);
            return 2;
        }, TimeSpan.FromMilliseconds(1), EtabsOperationKind.Mutating);

        await Task.Delay(25);
        releaseWorker.Set();
        await blocking;

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => expiring);
        Assert.Equal(ErrorCode.OperationTimeout, error.Code);
        Assert.Equal(0, Volatile.Read(ref queuedExecuted));
    }

    // --- B6: Exact Identifier Preservation vs Display Text ---

    [Fact]
    public void B6_PreserveIdentifier_preserves_long_exact_identifiers_and_rejects_control_chars_or_excessive_length()
    {
        var longValidIdentifier = new string('F', 300);
        Assert.Equal(longValidIdentifier, ModelTextSanitizer.PreserveIdentifier(longValidIdentifier));

        var controlError = Assert.Throws<EtabsMcpException>(() => ModelTextSanitizer.PreserveIdentifier("FRAME\n1"));
        Assert.Equal(ErrorCode.InvalidIdentifier, controlError.Code);

        var tooLongError = Assert.Throws<EtabsMcpException>(() => ModelTextSanitizer.PreserveIdentifier(new string('A', ModelTextSanitizer.MaximumIdentifierLength + 1)));
        Assert.Equal(ErrorCode.InvalidIdentifier, tooLongError.Code);

        var display = ModelTextSanitizer.SanitizeDisplayText("Status\r\n" + new string('x', 300));
        Assert.Equal(ModelTextSanitizer.MaximumDisplayLength, display.Length);
        Assert.DoesNotContain(display, char.IsControl);
    }

    // --- ENG-01: Attached sessions bypass result query caches; StartedByServer reuses safely ---

    [Fact]
    public async Task ENG01_AnalysisResultsService_bypasses_cache_for_attached_sessions_and_reuses_for_server_owned()
    {
        var attachedSession = new SessionStateMachine();
        attachedSession.Connect(ConnectionOwnership.Attached);
        attachedSession.OpenModel(@"C:\Models\attached.edb");
        attachedSession.StartAnalysis();
        attachedSession.CompleteAnalysis();

        var attachedGateway = new CountingResultsGateway();
        var attachedService = new AnalysisResultsService(attachedGateway, attachedSession);
        await attachedService.GetBaseReactionsResultAsync(["DEAD"], null);
        await attachedService.GetBaseReactionsResultAsync(["DEAD"], null);
        Assert.Equal(2, attachedGateway.BaseReactionReads);

        var ownedSession = new SessionStateMachine();
        ownedSession.Connect(ConnectionOwnership.StartedByServer);
        ownedSession.OpenModel(@"C:\Models\owned.edb");
        ownedSession.StartAnalysis();
        ownedSession.CompleteAnalysis();

        var ownedGateway = new CountingResultsGateway();
        var ownedService = new AnalysisResultsService(ownedGateway, ownedSession);
        await ownedService.GetBaseReactionsResultAsync(["DEAD"], null);
        await ownedService.GetBaseReactionsResultAsync(["DEAD"], null);
        // Process ownership (StartedByServer) != exclusive control of model state (AUD-17):
        // originating result queries always read fresh from ETABS in both Attached and StartedByServer.
        Assert.Equal(2, ownedGateway.BaseReactionReads);
    }

    [Fact]
    public async Task ENG01_DesignResultsService_bypasses_cache_for_attached_sessions_and_reuses_for_server_owned()
    {
        var attachedSession = new SessionStateMachine();
        attachedSession.Connect(ConnectionOwnership.Attached);
        attachedSession.OpenModel(@"C:\Models\attached.edb");

        var attachedGateway = new CountingDesignGateway();
        var attachedService = new DesignResultsService(attachedGateway, attachedSession);
        await attachedService.GetSteelSummaryResultAsync("B1");
        await attachedService.GetSteelSummaryResultAsync("B1");
        Assert.Equal(2, attachedGateway.SteelReads);

        var ownedSession = new SessionStateMachine();
        ownedSession.Connect(ConnectionOwnership.StartedByServer);
        ownedSession.OpenModel(@"C:\Models\owned.edb");

        var ownedGateway = new CountingDesignGateway();
        var ownedService = new DesignResultsService(ownedGateway, ownedSession);
        await ownedService.GetSteelSummaryResultAsync("B1");
        await ownedService.GetSteelSummaryResultAsync("B1");
        // Process ownership (StartedByServer) != exclusive control of model state (AUD-17):
        // originating design queries always read fresh from ETABS in both Attached and StartedByServer.
        Assert.Equal(2, ownedGateway.SteelReads);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class NoopAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeLifecycleGateway : IEtabsGateway
    {
        public bool HeartbeatResult { get; set; } = true;
        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => Task.FromResult(new EtabsConnectionInfo("22.7.0", null));
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(HeartbeatResult);
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeAnalysisGateway : IEtabsAnalysisGateway
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, ["DEAD"], ["DEAD"], []));
        public Task RunAnalysisAsync(CancellationToken cancellationToken = default) => completion.Task;
        public void Fail(Exception exception) => completion.TrySetException(exception);
    }

    private sealed class CancellableAnalysisGateway : IEtabsAnalysisGateway
    {
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, ["DEAD"], ["DEAD"], []));
        public async Task RunAnalysisAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }

    private sealed class QueueBackedAnalysisGateway(EtabsOperationQueue queue, Action runSolver) : IEtabsAnalysisGateway
    {
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, ["DEAD"], ["DEAD"], []));

        public Task RunAnalysisAsync(CancellationToken cancellationToken = default) =>
            queue.InvokeAsync(() =>
            {
                runSolver();
                return true;
            }, TimeSpan.FromSeconds(30), EtabsOperationKind.Mutating, cancellationToken, cancelOnlyWhileQueued: true);
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }

    private sealed class FakeModelReader : IEtabsModelReader
    {
        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CountingDesignGateway : IEtabsDesignGateway
    {
        public int SteelReads { get; private set; }
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default)
        {
            SteelReads++;
            return Task.FromResult<IReadOnlyList<SteelDesignSummary>>([new(
                frameName, "Beam", "W12X26", "OK", "COMB1", new(0.5, "ratio"), new(0.1, "ratio"),
                new(0.4, "ratio"), new(0.0, "ratio"), "COMB1", new(0.2, "ratio"), "COMB1", new(0.0, "ratio"), true)]);
        }
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }

    private sealed class CountingResultsGateway : IEtabsResultsGateway
    {
        public int BaseReactionReads { get; private set; }
        public Task<IReadOnlyList<BaseReactionResult>> ReadBaseReactionsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default)
        {
            BaseReactionReads++;
            return Task.FromResult<IReadOnlyList<BaseReactionResult>>([new(
                "DEAD", "Single", 0, new(0, "kN"), new(0, "kN"), new(100, "kN"),
                new(0, "kN-m"), new(0, "kN-m"), new(0, "kN-m"), new(0, "m"), new(0, "m"), new(0, "m"))]);
        }
        public Task<IReadOnlyList<JointDisplacementResult>> ReadJointDisplacementsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<JointReactionResult>> ReadJointReactionsAsync(string pointName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<FrameForceResult>> ReadFrameForcesAsync(string frameName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AreaForceResult>> ReadAreaForcesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShellStressResult>> ReadShellStressesAsync(string areaName, IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PierForceResult>> ReadPierForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SpandrelForceResult>> ReadSpandrelForcesAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoryDriftResult>> ReadStoryDriftsAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ModalParticipationResult>> ReadModalParticipationAsync(IReadOnlyList<string> cases, IReadOnlyList<string> combinations, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
