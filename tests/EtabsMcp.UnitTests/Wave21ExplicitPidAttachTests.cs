using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Results;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Wave 21 Phase A unit tests for safe explicit PID attachment, process identity verification,
/// PID-reuse / termination / permission-mismatch guards, and historical result handle isolation.
/// </summary>
public sealed class Wave21ExplicitPidAttachTests
{
    [Fact]
    public void Valid_explicit_ETABS_pid_and_matching_start_time_succeeds()
    {
        var startTime = DateTimeOffset.Parse("2026-12-14T08:00:00Z");
        var target = EtabsGateway.ValidateExplicitAttachTarget(
            4242,
            startTime.AddMilliseconds(500),
            pid => pid == 4242
                ? new EtabsGateway.RunningEtabsProcess(4242, "ETABS Ultimate 22.7.0 - Tower.edb", startTime, "ETABS")
                : null);

        Assert.Equal(4242, target.ProcessId);
        Assert.Equal("ETABS", target.ProcessName);
        Assert.Equal(startTime, target.StartTimeUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-9999)]
    public void Non_positive_pid_is_rejected_with_AttachFailed(int invalidPid)
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(invalidPid, null, _ => null));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
    }

    [Fact]
    public void Missing_or_incorrect_pid_is_rejected_with_AttachFailed()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(99999, null, _ => null));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
        Assert.Contains("99999", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_ETABS_process_pid_is_rejected_with_AttachFailed()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(
                5555,
                null,
                pid => new EtabsGateway.RunningEtabsProcess(pid, "Untitled - Notepad", DateTimeOffset.UtcNow, "notepad")));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
        Assert.Contains("notepad", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Terminated_ETABS_process_is_rejected_with_AttachFailed()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(
                5555,
                null,
                pid => new EtabsGateway.RunningEtabsProcess(pid, null, null, "ETABS", HasExited: true)));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
        Assert.Contains("terminated", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Permission_mismatch_access_denied_is_rejected_with_AttachFailed()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(
                5555,
                null,
                pid => new EtabsGateway.RunningEtabsProcess(pid, null, null, "ETABS", HasExited: false, AccessDenied: true)));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
        Assert.Contains("Permission mismatch", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Pid_reuse_detected_via_start_time_mismatch_is_rejected_with_AttachFailed()
    {
        var expectedStart = DateTimeOffset.Parse("2026-12-14T08:00:00Z");
        var reusedStart = DateTimeOffset.Parse("2026-12-14T09:15:00Z");

        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(
                7777,
                expectedStart,
                pid => new EtabsGateway.RunningEtabsProcess(pid, "ETABS 22.7.0 - Other.edb", reusedStart, "ETABS")));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
        Assert.Contains("PID reuse", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Missing_start_time_when_expectedStartTimeUtc_is_provided_fails_closed()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ValidateExplicitAttachTarget(
                7777,
                DateTimeOffset.UtcNow,
                pid => new EtabsGateway.RunningEtabsProcess(pid, "ETABS", StartTimeUtc: null, "ETABS")));

        Assert.Equal(ErrorCode.AttachFailed, error.Code);
    }

    [Fact]
    public void VerifyAttachedProcessIdentity_catches_toctou_termination_and_pid_reuse()
    {
        var startTime = DateTimeOffset.Parse("2026-12-14T08:00:00Z");

        // Alive and matching -> passes
        EtabsGateway.VerifyAttachedProcessIdentity(
            1234,
            startTime,
            pid => new EtabsGateway.RunningEtabsProcess(pid, "ETABS", startTime, "ETABS"));

        // Terminated during attach -> throws AttachFailed
        var terminated = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.VerifyAttachedProcessIdentity(1234, startTime, _ => null));
        Assert.Equal(ErrorCode.AttachFailed, terminated.Code);

        // Reused by another ETABS process with a different start time -> throws AttachFailed
        var reused = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.VerifyAttachedProcessIdentity(
                1234,
                startTime,
                pid => new EtabsGateway.RunningEtabsProcess(pid, "ETABS", startTime.AddMinutes(5), "ETABS")));
        Assert.Equal(ErrorCode.AttachFailed, reused.Code);

        // Heartbeat liveness helper returns false on termination, permission mismatch, or non-ETABS reuse
        Assert.False(EtabsGateway.IsTrackedProcessStillAlive(1234, startTime, _ => null));
        Assert.False(EtabsGateway.IsTrackedProcessStillAlive(1234, startTime, pid => new EtabsGateway.RunningEtabsProcess(pid, null, startTime, "ETABS", AccessDenied: true)));
        Assert.False(EtabsGateway.IsTrackedProcessStillAlive(1234, startTime, pid => new EtabsGateway.RunningEtabsProcess(pid, null, startTime, "cmd")));
    }

    [Fact]
    public async Task ConnectionService_rejects_invalid_pid_or_orphan_start_time_before_calling_gateway()
    {
        var gateway = new SpyPidGateway();
        var session = new SessionStateMachine();
        var service = new ConnectionService(gateway, session);

        var badPid = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AttachAsync(processId: 0));
        Assert.Equal(ErrorCode.AttachFailed, badPid.Code);
        Assert.Equal(0, gateway.AttachCalls);

        var orphanStart = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.AttachAsync(processId: null, expectedStartTimeUtc: DateTimeOffset.UtcNow));
        Assert.Equal(ErrorCode.AttachFailed, orphanStart.Code);
        Assert.Equal(0, gateway.AttachCalls);
    }

    [Fact]
    public async Task Explicit_pid_attach_records_process_identity_and_invalidates_prior_session_historical_result_handles()
    {
        var startA = DateTimeOffset.Parse("2026-12-14T08:00:00Z");
        var startB = DateTimeOffset.Parse("2026-12-14T08:30:00Z");
        var gateway = new SpyPidGateway();
        var session = new SessionStateMachine();
        var service = new ConnectionService(gateway, session);
        var store = new InMemoryResultStore();

        // Attach to PID 1001
        gateway.NextInfo = new EtabsConnectionInfo("22.7.0", @"C:\Models\A.edb", 1001, startA);
        var infoA = await service.AttachAsync(processId: 1001, expectedStartTimeUtc: startA);
        Assert.Equal(1001, infoA.ProcessId);
        Assert.Equal(1001, session.Snapshot.AttachedProcessId);
        Assert.Equal(startA, session.Snapshot.AttachedProcessStartTimeUtc);
        var firstInstanceId = session.Snapshot.ModelInstanceId!;

        // Store a historical result handle under PID 1001's session
        var bindingA = new ResultBinding(firstInstanceId, session.Snapshot.ModelRevision, ResultFamily.BaseReactions, session.Snapshot.AnalysisGeneration);
        var storedA = store.Store(bindingA, "base:DEAD", [CreateBaseReaction(-100)]);

        // Disconnect and re-attach to PID 2002 (or restarted ETABS on same PID)
        await service.DisconnectAsync();
        gateway.NextInfo = new EtabsConnectionInfo("22.7.0", @"C:\Models\A.edb", 2002, startB);
        await service.AttachAsync(processId: 2002, expectedStartTimeUtc: startB);
        Assert.Equal(2002, session.Snapshot.AttachedProcessId);
        Assert.NotEqual(firstInstanceId, session.Snapshot.ModelInstanceId);

        // Historical result handle from PID 1001 MUST NOT be retrievable under PID 2002's session!
        var bindingB = new ResultBinding(session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.BaseReactions, session.Snapshot.AnalysisGeneration);
        var mismatch = Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>(storedA.ResultId, ResultFamily.BaseReactions, bindingB));
        Assert.Equal(ErrorCode.ResultModelMismatch, mismatch.Code);
    }

    [Fact]
    public async Task External_reanalysis_with_different_values_evicts_historical_handle_for_pagination_consistency()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached, processId: 1001, processStartTimeUtc: DateTimeOffset.UtcNow);
        session.OpenModel(@"C:\Models\A.edb");
        var binding = new ResultBinding(session.Snapshot.ModelInstanceId!, session.Snapshot.ModelRevision, ResultFamily.BaseReactions, session.Snapshot.AnalysisGeneration);

        var store = new InMemoryResultStore();
        var first = store.Store(binding, "base:DEAD", [CreateBaseReaction(-100)]);
        // External GUI edit + reanalysis produces new Fz = -125 under the same binding
        var second = store.Store(binding, "base:DEAD", [CreateBaseReaction(-125)]);

        Assert.NotEqual(first.ResultId, second.ResultId);
        var stale = Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>(first.ResultId, ResultFamily.BaseReactions, binding));
        Assert.Equal(ErrorCode.ResultNotFound, stale.Code);

        var current = store.GetById<BaseReactionResult>(second.ResultId, ResultFamily.BaseReactions, binding);
        Assert.Equal(-125, current.Rows[0].Fz.Value);
        await Task.CompletedTask;
    }

    private static BaseReactionResult CreateBaseReaction(double fz) => new(
        "DEAD", "Static", 0,
        new(0, "kN"), new(0, "kN"), new(fz, "kN"),
        new(0, "kN-m"), new(0, "kN-m"), new(0, "kN-m"),
        new(0, "m"), new(0, "m"), new(0, "m"));

    private sealed class SpyPidGateway : IEtabsGateway
    {
        public int AttachCalls { get; private set; }
        public int? LastProcessId { get; private set; }
        public DateTimeOffset? LastExpectedStart { get; private set; }
        public EtabsConnectionInfo NextInfo { get; set; } = new("22.7.0", null);

        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(NextInfo);
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default)
        {
            AttachCalls++;
            LastProcessId = null;
            LastExpectedStart = null;
            return Task.FromResult(NextInfo);
        }
        public Task<EtabsConnectionInfo> AttachAsync(int? processId, DateTimeOffset? expectedStartTimeUtc = null, CancellationToken cancellationToken = default)
        {
            AttachCalls++;
            LastProcessId = processId;
            LastExpectedStart = expectedStartTimeUtc;
            return Task.FromResult(NextInfo);
        }
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
