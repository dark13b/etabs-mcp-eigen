using EtabsMcp.Domain.Gateway;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsGateway
{
    Task<EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default);
    Task<EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default);
    Task<EtabsConnectionInfo> AttachAsync(int? processId, DateTimeOffset? expectedStartTimeUtc = null, CancellationToken cancellationToken = default) =>
        AttachAsync(cancellationToken);
    Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default);
    Task OpenModelAsync(string path, CancellationToken cancellationToken = default);
    Task DisconnectAsync(CancellationToken cancellationToken = default);
    Task CloseAsync(bool save, CancellationToken cancellationToken = default);
}
