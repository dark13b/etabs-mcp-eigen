using EtabsMcp.Domain.Auditing;

namespace EtabsMcp.Application.Auditing;

public interface IAuditLog
{
    Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default);
}
