using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class AnalysisJobServiceTests
{
    [Fact]
    public async Task Analysis_runs_asynchronously_and_marks_results_fresh_only_after_success()
    {
        var gateway = new FakeAnalysisGateway();
        var session = OpenSession();
        var service = new AnalysisJobService(gateway, session);

        var started = service.Start();

        Assert.Equal(AnalysisJobState.Running, started.State);
        Assert.Equal(SessionConnectionState.Analyzing, session.Snapshot.State);
        Assert.Throws<EtabsMcpException>(() => service.Start());

        gateway.Complete();
        await WaitUntilAsync(() => service.Get(started.JobId).State == AnalysisJobState.Succeeded);

        Assert.True(session.Snapshot.ResultsFresh);
        Assert.NotNull(service.Get(started.JobId).CompletedUtc);
    }

    [Fact]
    public async Task Analysis_failure_restores_model_open_state_without_fresh_results()
    {
        var gateway = new FakeAnalysisGateway();
        var session = OpenSession();
        var service = new AnalysisJobService(gateway, session);
        var started = service.Start();

        gateway.Fail(new InvalidOperationException("solver failed"));
        await WaitUntilAsync(() => service.Get(started.JobId).State == AnalysisJobState.Failed);

        Assert.Equal(SessionConnectionState.ModelOpen, session.Snapshot.State);
        Assert.False(session.Snapshot.ResultsFresh);
        Assert.Equal(EtabsMcp.Application.Security.SafeErrorMessages.GenericLocalFailure, service.Get(started.JobId).Error);
        Assert.DoesNotContain("solver failed", service.Get(started.JobId).Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unknown_job_is_rejected_and_submitted_job_reports_no_fake_cancellation()
    {
        var service = new AnalysisJobService(new FakeAnalysisGateway(), OpenSession());
        var started = service.Start();

        var missing = Assert.Throws<EtabsMcpException>(() => service.Get("missing"));
        var cancellation = service.GetCancellationStatus(started.JobId);

        Assert.Equal(ErrorCode.JobNotFound, missing.Code);
        Assert.Contains("cancellation_supported = False", cancellation.ToString());
    }

    private static SessionStateMachine OpenSession()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        session.OpenModel(@"C:\Models\test.edb");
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

    private sealed class FakeAnalysisGateway : IEtabsAnalysisGateway
    {
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AnalysisValidationInfo(false, ["DEAD"], ["DEAD"], []));

        public Task RunAnalysisAsync(CancellationToken cancellationToken = default) => completion.Task;
        public void Complete() => completion.TrySetResult();
        public void Fail(Exception exception) => completion.TrySetException(exception);
    }
}
