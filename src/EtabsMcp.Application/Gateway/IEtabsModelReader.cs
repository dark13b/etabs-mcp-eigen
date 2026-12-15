using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsModelReader
{
    Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default);
}
