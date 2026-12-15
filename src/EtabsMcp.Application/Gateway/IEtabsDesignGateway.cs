using EtabsMcp.Domain.Analysis;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsDesignGateway
{
    Task RunDesignAsync(string designType, CancellationToken cancellationToken = default);
    Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default);
}
