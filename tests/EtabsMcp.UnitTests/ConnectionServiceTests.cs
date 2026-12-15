using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Session;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class ConnectionServiceTests
{
    [Fact]
    public async Task Start_records_server_ownership_and_the_returned_ETABS_version()
    {
        var gateway = new FakeGateway { StartResult = new("22.7.0", null) };
        var session = new SessionStateMachine();
        var service = new ConnectionService(gateway, session);

        var result = await service.StartAsync();

        Assert.Equal("22.7.0", result.Version);
        Assert.Equal(SessionConnectionState.Connected, session.Snapshot.State);
        Assert.Equal(ConnectionOwnership.StartedByServer, session.Snapshot.Ownership);
    }

    [Fact]
    public async Task Unsupported_major_version_is_closed_and_rejected()
    {
        var gateway = new FakeGateway { StartResult = new("23.0.0", null) };
        var service = new ConnectionService(gateway, new SessionStateMachine());

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.StartAsync());

        Assert.Equal(ErrorCode.EtabsVersionUnsupported, error.Code);
        Assert.True(gateway.CloseCalled);
    }

    [Fact]
    public async Task Failed_heartbeat_marks_the_session_connection_lost()
    {
        var gateway = new FakeGateway
        {
            AttachResult = new("22.7.0", @"C:\Models\building.edb"),
            HeartbeatResult = false
        };
        var session = new SessionStateMachine();
        var service = new ConnectionService(gateway, session);
        await service.AttachAsync();

        var alive = await service.HeartbeatAsync();

        Assert.False(alive);
        Assert.Equal(SessionConnectionState.ConnectionLost, session.Snapshot.State);
        Assert.Null(session.Snapshot.ModelPath);
    }

    [Fact]
    public async Task Open_model_validates_path_before_gateway_and_tracks_successful_open()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-open-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var model = Path.Combine(root, "test.edb");
        await File.WriteAllBytesAsync(model, [1]);
        try
        {
            var gateway = new FakeGateway();
            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.Attached);
            var service = new ConnectionService(gateway, session, new PathAllowlist([root]));

            await service.OpenModelAsync(model);

            Assert.Equal(Path.GetFullPath(model), gateway.OpenedPath);
            Assert.Equal(Path.GetFullPath(model), session.Snapshot.ModelPath);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Open_model_rejects_outside_allowlist_without_gateway_access()
    {
        var gateway = new FakeGateway();
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.Attached);
        var service = new ConnectionService(gateway, session, new PathAllowlist([Path.GetTempPath()]));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.OpenModelAsync(@"C:\outside\model.edb"));

        Assert.Equal(ErrorCode.PathNotAllowed, error.Code);
        Assert.Null(gateway.OpenedPath);
    }

    [Fact]
    public async Task Unconfirmed_close_waits_for_an_in_flight_open_and_is_then_refused()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-lifecycle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var model = Path.Combine(root, "test.edb");
        await File.WriteAllBytesAsync(model, [1]);
        var openStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var gateway = new FakeGateway { OpenStarted = openStarted, ReleaseOpen = releaseOpen, CloseStarted = closeStarted };
            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            var service = new ConnectionService(gateway, session, new PathAllowlist([root]));

            var open = service.OpenModelAsync(model);
            await openStarted.Task;
            var close = service.CloseAsync(false);

            Assert.False(closeStarted.Task.IsCompleted);
            releaseOpen.SetResult();
            await open;
            var error = await Assert.ThrowsAsync<EtabsMcpException>(() => close);

            Assert.Equal(ErrorCode.ConfirmationRequired, error.Code);
            Assert.False(gateway.CloseCalled);
        }
        finally
        {
            releaseOpen.TrySetResult();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Prepared_close_confirmation_allows_one_close_of_the_current_open_model()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-close-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var model = Path.Combine(root, "test.edb");
        await File.WriteAllBytesAsync(model, [1]);
        try
        {
            var gateway = new FakeGateway();
            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            var approvalGate = new InMemoryHumanApprovalGate();
            var closeConfirmations = new CloseConfirmationService(new ConfirmationTokenStore(approvalGate: approvalGate));
            var service = new ConnectionService(gateway, session, new PathAllowlist([root]), closeConfirmations);
            await service.OpenModelAsync(model);
            var confirmation = await service.PrepareCloseAsync(save: false);
            approvalGate.Approve(confirmation.Token);

            await service.CloseAsync(false, confirmation.Token);

            Assert.True(gateway.CloseCalled);
            Assert.Equal(SessionConnectionState.Disconnected, session.Snapshot.State);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class FakeGateway : IEtabsGateway
    {
        public EtabsConnectionInfo StartResult { get; init; } = new("22.7.0", null);
        public EtabsConnectionInfo AttachResult { get; init; } = new("22.7.0", null);
        public bool HeartbeatResult { get; init; } = true;
        public bool CloseCalled { get; private set; }
        public string? OpenedPath { get; private set; }
        public TaskCompletionSource? OpenStarted { get; init; }
        public TaskCompletionSource? ReleaseOpen { get; init; }
        public TaskCompletionSource? CloseStarted { get; init; }

        public Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => Task.FromResult(StartResult);
        public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => Task.FromResult(AttachResult);
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => Task.FromResult(HeartbeatResult);
        public async Task OpenModelAsync(string path, CancellationToken cancellationToken = default)
        {
            OpenedPath = path;
            OpenStarted?.TrySetResult();
            if (ReleaseOpen is not null) await ReleaseOpen.Task;
        }
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default)
        {
            CloseCalled = true;
            CloseStarted?.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
