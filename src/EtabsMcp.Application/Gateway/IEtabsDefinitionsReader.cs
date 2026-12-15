using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsDefinitionsReader
{
    Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken cancellationToken = default);
}
