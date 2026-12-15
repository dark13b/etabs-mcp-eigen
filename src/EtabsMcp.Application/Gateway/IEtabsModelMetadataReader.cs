using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Application.Gateway;

public sealed record ModelLightProbe(
    string ModelPath,
    bool IsLocked,
    long? FileSizeBytes,
    DateTimeOffset? LastWriteTimeUtc,
    ModelObjectCounts Counts);

public interface IEtabsModelMetadataReader
{
    Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken cancellationToken = default);
    Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken cancellationToken = default);
    Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken cancellationToken = default);
    Task<ModelObjectCounts> ReadCountsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken cancellationToken = default);
    Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken cancellationToken = default);
    Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken cancellationToken = default);
}
