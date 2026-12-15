using EtabsMcp.Application.Session;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.Application.Gateway;

public sealed class ConnectionService(IEtabsGateway gateway, SessionStateMachine session, PathAllowlist? paths = null, CloseConfirmationService? closeConfirmations = null)
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly CloseConfirmationService closeConfirmations = closeConfirmations ?? new CloseConfirmationService();
    public async Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default)
    {
        var connection = await gateway.StartAsync(cancellationToken).ConfigureAwait(false);
        if (!IsSupported(connection.Version))
        {
            await gateway.CloseAsync(false, cancellationToken).ConfigureAwait(false);
            throw UnsupportedVersion(connection.Version);
        }

        TrackConnection(connection, ConnectionOwnership.StartedByServer);
        return connection;
    }

    public Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) =>
        AttachAsync(null, null, cancellationToken);

    public async Task<EtabsConnectionInfo> AttachAsync(int? processId, DateTimeOffset? expectedStartTimeUtc = null, CancellationToken cancellationToken = default)
    {
        if (processId.HasValue && processId.Value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.AttachFailed, "Process ID must be a positive integer.");
        }

        if (expectedStartTimeUtc.HasValue && !processId.HasValue)
        {
            throw new EtabsMcpException(ErrorCode.AttachFailed, "expectedStartTimeUtc requires an explicit processId.");
        }

        var connection = processId.HasValue
            ? await gateway.AttachAsync(processId, expectedStartTimeUtc, cancellationToken).ConfigureAwait(false)
            : await gateway.AttachAsync(cancellationToken).ConfigureAwait(false);
        if (!IsSupported(connection.Version))
        {
            await gateway.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            throw UnsupportedVersion(connection.Version);
        }

        TrackConnection(connection, ConnectionOwnership.Attached);
        return connection;
    }

    public async Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default)
    {
        var alive = await gateway.HeartbeatAsync(cancellationToken).ConfigureAwait(false);
        if (!alive)
        {
            session.MarkConnectionLost();
        }
        // A successful heartbeat proves only that the ETABS process responded on the STA
        // thread; it does NOT prove whether an abandoned COM mutation succeeded, partially
        // applied, or failed. Do not auto-clear MutationStateUncertain here — require
        // explicit reconciliation (restore_backup, open_model, disconnect, or close).

        return alive;
    }

    public async Task OpenModelAsync(string path, CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (paths is null || !paths.IsAllowed(path))
            {
                throw new EtabsMcpException(ErrorCode.PathNotAllowed, "Model path is outside the configured allowlisted roots.");
            }

            var canonicalPath = Path.GetFullPath(path);
            if (!string.Equals(Path.GetExtension(canonicalPath), ".edb", StringComparison.OrdinalIgnoreCase) || !File.Exists(canonicalPath))
            {
                throw new EtabsMcpException(ErrorCode.InvalidModelFile, "Model path must identify an existing .EDB file.");
            }

            if (session.Snapshot.State is not (SessionConnectionState.Connected or SessionConnectionState.ModelOpen))
            {
                throw new EtabsMcpException(ErrorCode.InvalidSessionState, "Opening a model requires an active ETABS connection.");
            }

            await gateway.OpenModelAsync(canonicalPath, cancellationToken).ConfigureAwait(false);
            session.OpenModel(canonicalPath);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await gateway.DisconnectAsync(cancellationToken).ConfigureAwait(false);
        session.Disconnect();
    }

    public async Task CloseAsync(bool save, string? confirmationToken = null, CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = session.Snapshot;
            if (snapshot.State == SessionConnectionState.Connected && snapshot.ModelPath is null)
                CloseSafetyPolicy.DemandSafeUnconfirmedClose(snapshot);
            else
                closeConfirmations.Consume(snapshot, confirmationToken, save);

            await gateway.CloseAsync(save, cancellationToken).ConfigureAwait(false);
            session.Disconnect();
        }
        finally
        {
            lifecycle.Release();
        }
    }

    public async Task<(string Token, DateTimeOffset ExpiresAt)> PrepareCloseAsync(bool save = false, CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return closeConfirmations.Prepare(session.Snapshot, save);
        }
        finally
        {
            lifecycle.Release();
        }
    }

    private void TrackConnection(EtabsConnectionInfo connection, ConnectionOwnership ownership)
    {
        session.Connect(ownership, connection.ProcessId, connection.ProcessStartTimeUtc);
        if (!string.IsNullOrWhiteSpace(connection.ModelPath))
        {
            session.OpenModel(connection.ModelPath);
        }
    }

    private static bool IsSupported(string version) =>
        Version.TryParse(version, out var parsed) && parsed.Major == 22;

    private static EtabsMcpException UnsupportedVersion(string version) => new(
        ErrorCode.EtabsVersionUnsupported,
        $"ETABS version {version} is unsupported. This server supports ETABS 22.x only.");
}
