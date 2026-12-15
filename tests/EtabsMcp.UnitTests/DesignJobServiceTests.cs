using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class DesignJobServiceTests
{
    [Fact]
    public async Task Concrete_design_runs_asynchronously_and_reports_native_result_availability()
    {
        var gateway = new FakeDesignGateway { ResultsAvailable = true };
        var service = new DesignJobService(gateway, OpenSessionWithFreshResults());

        var started = service.Start("concrete");

        Assert.Equal("concrete", started.DesignType);
        Assert.Equal(DesignJobState.Running, started.State);
        Assert.Null(started.ResultsAvailable);

        gateway.Complete();
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Succeeded);

        Assert.True(service.Get(started.JobId).ResultsAvailable);
    }

    [Fact]
    public async Task Steel_design_keeps_completed_job_honest_when_native_results_are_unavailable()
    {
        var gateway = new FakeDesignGateway { ResultsAvailable = false };
        var service = new DesignJobService(gateway, OpenSessionWithFreshResults());
        var started = service.Start("steel");

        gateway.Complete();
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Succeeded);

        var status = service.Get(started.JobId);
        Assert.Equal("steel", status.DesignType);
        Assert.False(status.ResultsAvailable);
        Assert.Null(status.Error);
    }

    [Fact]
    public void Design_requires_fresh_results_and_rejects_unsupported_design_types_before_dispatch()
    {
        var gateway = new FakeDesignGateway();
        var stale = new DesignJobService(gateway, OpenSession());

        var staleError = Assert.Throws<EtabsMcpException>(() => stale.Start("concrete"));
        var typeError = Assert.Throws<EtabsMcpException>(() => new DesignJobService(gateway, OpenSessionWithFreshResults()).Start("wall"));

        Assert.Equal(ErrorCode.ResultsStale, staleError.Code);
        Assert.Equal(ErrorCode.InvalidDesignType, typeError.Code);
        Assert.Equal(0, gateway.RunCalls);
    }

    [Fact]
    public void Design_without_an_open_model_is_rejected_before_dispatch()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        var gateway = new FakeDesignGateway();

        var error = Assert.Throws<EtabsMcpException>(() => new DesignJobService(gateway, session).Start("concrete"));

        Assert.Equal(ErrorCode.NoModelOpen, error.Code);
        Assert.Equal(0, gateway.RunCalls);
    }

    [Fact]
    public void Active_design_rejects_duplicate_design_analysis_and_model_mutation_at_the_session_guard()
    {
        var session = OpenSessionWithFreshResults();
        var design = new DesignJobService(new FakeDesignGateway(), session);
        var analysis = new AnalysisJobService(new FakeAnalysisGateway(), session);

        design.Start("concrete");

        Assert.Equal(SessionConnectionState.Designing, session.Snapshot.State);
        Assert.Equal(ErrorCode.OperationInProgress, Assert.Throws<EtabsMcpException>(() => design.Start("steel")).Code);
        Assert.Equal(ErrorCode.InvalidSessionState, Assert.Throws<EtabsMcpException>(() => analysis.Start()).Code);
        Assert.Equal(ErrorCode.InvalidSessionState, Assert.Throws<EtabsMcpException>(() => session.MarkModelMutated()).Code);
    }

    [Fact]
    public async Task Native_design_failure_is_reported_as_failed_server_job_without_availability_claim()
    {
        var gateway = new FakeDesignGateway();
        var session = OpenSessionWithFreshResults();
        var service = new DesignJobService(gateway, session);
        var started = service.Start("concrete");

        gateway.Fail(new EtabsMcpException(ErrorCode.ApiCallFailed, "DesignConcrete.StartDesign failed with return code 1."));
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Failed);

        var status = service.Get(started.JobId);
        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.True(session.Snapshot.ResultsFresh);
        Assert.Null(status.ResultsAvailable);
        Assert.Contains("StartDesign failed", status.Error);
    }

    [Fact]
    public async Task Connection_loss_during_design_failure_preserves_lost_session_and_records_terminal_failed_job()
    {
        var gateway = new FakeDesignGateway();
        var session = OpenSessionWithFreshResults();
        var service = new DesignJobService(gateway, session);
        var started = service.Start("concrete");

        session.MarkConnectionLost();
        gateway.Fail(new InvalidOperationException("ETABS connection lost during design."));
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Failed);

        var status = service.Get(started.JobId);
        Assert.Equal(SessionConnectionState.ConnectionLost, session.Snapshot.State);
        Assert.Null(status.ResultsAvailable);
        Assert.Equal(EtabsMcp.Application.Security.SafeErrorMessages.GenericLocalFailure, status.Error);
        Assert.DoesNotContain("connection lost during design", status.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Reconnected_model_session_before_delayed_design_failure_still_records_terminal_failed_job()
    {
        var gateway = new FakeDesignGateway();
        var session = OpenSessionWithFreshResults();
        var service = new DesignJobService(gateway, session);
        var started = service.Start("concrete");

        session.MarkConnectionLost();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\reconnected.edb");
        gateway.Fail(new InvalidOperationException("Delayed ETABS design failure."));
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Failed);

        var status = service.Get(started.JobId);
        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.False(session.Snapshot.ResultsFresh);
        Assert.Equal(EtabsMcp.Application.Security.SafeErrorMessages.GenericLocalFailure, status.Error);
        Assert.DoesNotContain("Delayed ETABS design failure", status.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Disconnected_session_during_design_failure_records_terminal_failed_job()
    {
        var gateway = new FakeDesignGateway();
        var session = OpenSessionWithFreshResults();
        var service = new DesignJobService(gateway, session);
        var started = service.Start("steel");

        session.Disconnect();
        gateway.Fail(new InvalidOperationException("ETABS disconnected during design."));
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Failed);

        Assert.Equal(SessionConnectionState.Disconnected, session.Snapshot.State);
        Assert.Equal(EtabsMcp.Application.Security.SafeErrorMessages.GenericLocalFailure, service.Get(started.JobId).Error);
        Assert.DoesNotContain("disconnected during design", service.Get(started.JobId).Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Result_availability_failure_after_successful_start_restores_model_open_without_claiming_availability()
    {
        var gateway = new FakeDesignGateway { ResultsAvailabilityFailure = new EtabsMcpException(ErrorCode.ApiCallFailed, "DesignConcrete.GetResultsAvailable failed with return code 1.") };
        var session = OpenSessionWithFreshResults();
        var service = new DesignJobService(gateway, session);
        var started = service.Start("concrete");

        gateway.Complete();
        await WaitUntilAsync(() => service.Get(started.JobId).State == DesignJobState.Failed);

        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.True(session.Snapshot.ResultsFresh);
        Assert.Null(service.Get(started.JobId).ResultsAvailable);
        Assert.Contains("GetResultsAvailable failed", service.Get(started.JobId).Error);
    }

    private static SessionStateMachine OpenSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\test.edb");
        return session;
    }

    private static SessionStateMachine OpenSessionWithFreshResults()
    {
        var session = OpenSession();
        session.StartAnalysis();
        session.CompleteAnalysis();
        return session;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var index = 0; index < 100 && !condition(); index++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    private sealed class FakeDesignGateway : IEtabsDesignGateway
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ResultsAvailable { get; set; }
        public Exception? ResultsAvailabilityFailure { get; set; }
        public int RunCalls { get; private set; }

        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default)
        {
            RunCalls++;
            return completion.Task;
        }

        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) =>
            ResultsAvailabilityFailure is null ? Task.FromResult(ResultsAvailable) : Task.FromException<bool>(ResultsAvailabilityFailure);

        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);

        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);

        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);

        public void Complete() => completion.TrySetResult();
        public void Fail(Exception exception) => completion.TrySetException(exception);
    }

    private sealed class FakeAnalysisGateway : IEtabsAnalysisGateway
    {
        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, [], [], []));

        public Task RunAnalysisAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
