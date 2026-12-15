using EtabsMcp.Domain.Analysis;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsAnalysisGateway
{
    Task<AnalysisValidationInfo> ValidateAnalysisAsync(CancellationToken cancellationToken = default);
    Task RunAnalysisAsync(CancellationToken cancellationToken = default);
}
