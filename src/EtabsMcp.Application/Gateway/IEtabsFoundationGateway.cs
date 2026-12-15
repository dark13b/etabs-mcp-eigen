using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

/// <summary>
/// Phase IV gateway contract for soil-structure interaction (area &amp; point springs),
/// area auto-mesh configuration via DatabaseTables, planar area openings, and
/// detailed slab/deck/wall section property inspection.
/// </summary>
public interface IEtabsFoundationGateway
{
    // P0-02: Area Spring Properties & Assignments
    Task<IReadOnlyList<AreaSpringPropertyInfo>> ReadAreaSpringPropertiesAsync(CancellationToken cancellationToken = default);
    Task<AreaSpringPropertyInfo> ReadAreaSpringPropertyAsync(string name, CancellationToken cancellationToken = default);
    Task<AreaSpringPropertyInfo> SetAreaSpringPropertyAsync(AreaSpringPropertyRequest request, CancellationToken cancellationToken = default);
    Task DeleteAreaSpringPropertyAsync(string name, CancellationToken cancellationToken = default);

    Task<AreaSpringAssignmentInfo> ReadAreaSpringAssignmentAsync(string areaName, CancellationToken cancellationToken = default);
    Task<AreaSpringAssignmentInfo> SetAreaSpringAssignmentAsync(string areaName, string springPropertyName, CancellationToken cancellationToken = default);
    Task DeleteAreaSpringAssignmentAsync(string areaName, CancellationToken cancellationToken = default);

    // P0-02: Point Spring Properties & Assignments
    Task<IReadOnlyList<PointSpringPropertyInfo>> ReadPointSpringPropertiesAsync(CancellationToken cancellationToken = default);
    Task<PointSpringPropertyInfo> ReadPointSpringPropertyAsync(string name, CancellationToken cancellationToken = default);
    Task<PointSpringPropertyInfo> SetPointSpringPropertyAsync(PointSpringPropertyRequest request, CancellationToken cancellationToken = default);
    Task DeletePointSpringPropertyAsync(string name, CancellationToken cancellationToken = default);

    Task<PointSpringAssignmentInfo> ReadPointSpringAssignmentAsync(string pointName, CancellationToken cancellationToken = default);
    Task<PointSpringAssignmentInfo> SetPointSpringAssignmentAsync(string pointName, string springPropertyName, CancellationToken cancellationToken = default);
    Task<PointSpringAssignmentInfo> SetDirectPointSpringAsync(DirectPointSpringRequest request, CancellationToken cancellationToken = default);
    Task DeletePointSpringAssignmentAsync(string pointName, CancellationToken cancellationToken = default);

    // P0-02: Area Auto-Mesh (DatabaseTables)
    Task<IReadOnlyList<FloorAutoMeshOption>> ReadFloorAutoMeshOptionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FloorAutoMeshOption>> SetFloorAutoMeshOptionsAsync(IReadOnlyList<FloorAutoMeshOption> options, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WallAutoMeshOption>> ReadWallAutoMeshOptionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WallAutoMeshOption>> SetWallAutoMeshOptionsAsync(IReadOnlyList<WallAutoMeshOption> options, CancellationToken cancellationToken = default);
    Task<GlobalFloorAutoMeshSettings> ReadGlobalFloorAutoMeshSettingsAsync(CancellationToken cancellationToken = default);
    Task<GlobalFloorAutoMeshSettings> SetGlobalFloorAutoMeshSettingsAsync(GlobalFloorAutoMeshSettings settings, CancellationToken cancellationToken = default);

    // P0-04: Area Openings
    Task<IReadOnlyList<AreaOpeningInfo>> ReadAreaOpeningsAsync(CancellationToken cancellationToken = default);
    Task<AreaOpeningInfo> ReadAreaOpeningAsync(string areaName, CancellationToken cancellationToken = default);
    Task<AreaOpeningInfo> CreateAreaOpeningByCoordsAsync(CreateOpeningByCoordsRequest request, CancellationToken cancellationToken = default);
    Task<AreaOpeningInfo> CreateAreaOpeningByPointsAsync(CreateOpeningByPointsRequest request, CancellationToken cancellationToken = default);
    Task<AreaOpeningInfo> SetAreaOpeningAsync(string areaName, bool isOpening, CancellationToken cancellationToken = default);
    Task DeleteAreaOpeningAsync(string areaName, bool allowNonOpeningDelete = false, CancellationToken cancellationToken = default);

    // GAP-12 & GAP-13: Detailed Slab/Deck & Wall Section Inspection
    Task<IReadOnlyList<SlabSectionDetails>> ReadSlabSectionDetailsAsync(CancellationToken cancellationToken = default);
    Task<SlabSectionDetails> ReadSlabSectionDetailAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WallSectionDetails>> ReadWallSectionDetailsAsync(CancellationToken cancellationToken = default);
    Task<WallSectionDetails> ReadWallSectionDetailAsync(string sectionName, CancellationToken cancellationToken = default);

    // Phase VI: Single-STA-dispatch bulk area enrichment (opening + spring + modifiers)
    async Task<IReadOnlyDictionary<string, AreaBulkEnrichment>> ReadAreaEnrichmentsBatchAsync(
        IReadOnlyList<string> areaNames,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, AreaBulkEnrichment>(areaNames.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var areaName in areaNames)
        {
            bool? isOpening = null;
            string? spring = null;
            try { isOpening = (await ReadAreaOpeningAsync(areaName, cancellationToken).ConfigureAwait(false)).IsOpening; }
            catch (EtabsMcp.Domain.Errors.EtabsMcpException) { }
            try { spring = (await ReadAreaSpringAssignmentAsync(areaName, cancellationToken).ConfigureAwait(false)).SpringPropertyName; }
            catch (EtabsMcp.Domain.Errors.EtabsMcpException) { }
            result[areaName] = new AreaBulkEnrichment(isOpening, spring, null);
        }

        return result;
    }
}

public sealed record AreaBulkEnrichment(
    bool? IsOpening,
    string? SpringAssignment,
    AreaStiffnessModifiers? Modifiers);
