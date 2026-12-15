using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsLoadAssignmentReader
{
    Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(
        string? objectType = null,
        string? objectName = null,
        CancellationToken cancellationToken = default);
}
