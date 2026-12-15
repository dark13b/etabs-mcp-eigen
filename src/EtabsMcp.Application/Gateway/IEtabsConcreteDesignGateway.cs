using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

/// <summary>
/// Phase IV gateway contract for concrete beam/column rebar classification (P0-07),
/// detailed frame section inspection (GAP-11), and shear-wall / slab punching design capabilities (GAP-21).
/// </summary>
public interface IEtabsConcreteDesignGateway
{
    // P0-07: Rebar discovery, beam/column rebar definitions, and native design classification readback
    Task<IReadOnlyList<RebarBarDefinition>> ReadAvailableRebarSizesAsync(CancellationToken cancellationToken = default);
    Task<ConcreteBeamRebarReadback> SetConcreteBeamRebarAsync(ConcreteBeamRebarDefinition definition, CancellationToken cancellationToken = default);
    Task<ConcreteBeamRebarReadback> ReadConcreteBeamRebarAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<ConcreteColumnRebarReadback> SetConcreteColumnRebarAsync(ConcreteColumnRebarDefinition definition, CancellationToken cancellationToken = default);
    Task<ConcreteColumnRebarReadback> ReadConcreteColumnRebarAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<ConcreteRebarDesignType> ReadSectionRebarTypeAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<FrameDesignClassificationInfo> ReadFrameDesignClassificationAsync(string frameName, CancellationToken cancellationToken = default);
    Task<FrameDesignClassificationInfo> SetFrameDesignProcedureAsync(string frameName, FrameDesignProcedure procedure, CancellationToken cancellationToken = default);

    // P0-07: Design codes, strength combinations, preferences, and overwrites
    Task<ConcreteDesignCodeInfo> ReadDesignCodeAsync(ConcreteDesignDomain domain, CancellationToken cancellationToken = default);
    Task<ConcreteDesignCodeInfo> SetDesignCodeAsync(ConcreteDesignDomain domain, string codeName, CancellationToken cancellationToken = default);
    Task<DesignStrengthComboSelection> ReadDesignStrengthCombosAsync(ConcreteDesignDomain domain, CancellationToken cancellationToken = default);
    Task SetDesignStrengthComboAsync(ConcreteDesignDomain domain, string comboName, bool selected, CancellationToken cancellationToken = default);
    Task<ConcreteDesignOverwriteInfo> ReadConcreteDesignOverwriteAsync(string frameName, int item, CancellationToken cancellationToken = default);
    Task<ConcreteDesignOverwriteInfo> SetConcreteDesignOverwriteAsync(string frameName, int item, double value, CancellationToken cancellationToken = default);
    Task<ConcreteDesignPreferenceInfo> ReadConcreteDesignPreferenceAsync(int item, CancellationToken cancellationToken = default);
    Task<ConcreteDesignPreferenceInfo> SetConcreteDesignPreferenceAsync(int item, double value, CancellationToken cancellationToken = default);

    // Phase V (GAP-25): Full concrete design preferences, per-frame/bulk overwrites, and reset-to-default
    Task<ConcreteDesignPreferencesReport> ReadAllConcreteDesignPreferencesAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("ReadAllConcreteDesignPreferencesAsync is not implemented by this gateway.");
    Task<ConcreteDesignFrameOverwritesReport> ReadConcreteDesignFrameOverwritesAsync(string frameName, IReadOnlyList<int>? items = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("ReadConcreteDesignFrameOverwritesAsync is not implemented by this gateway.");
    async Task<IReadOnlyList<ConcreteDesignFrameOverwritesReport>> ReadConcreteDesignFrameOverwritesBatchAsync(
        IReadOnlyList<string> frameNames,
        IReadOnlyList<int>? items = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ConcreteDesignFrameOverwritesReport>(frameNames.Count);
        foreach (var name in frameNames)
        {
            results.Add(await ReadConcreteDesignFrameOverwritesAsync(name, items, cancellationToken).ConfigureAwait(false));
        }

        return results;
    }
    Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwritesBulkAsync(IReadOnlyList<string> frameNames, int item, double value, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("SetConcreteDesignOverwritesBulkAsync is not implemented by this gateway.");
    Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwriteByGroupAsync(string groupName, int item, double value, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("SetConcreteDesignOverwriteByGroupAsync is not implemented by this gateway.");
    Task<ConcreteDesignOverwriteItemInfo> ResetConcreteDesignOverwriteAsync(string frameName, int item, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("ResetConcreteDesignOverwriteAsync is not implemented by this gateway.");
    Task<ConcreteDesignBulkOverwriteResult> ResetConcreteDesignOverwriteByGroupAsync(string groupName, int item, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("ResetConcreteDesignOverwriteByGroupAsync is not implemented by this gateway.");

    // GAP-11: Detailed frame section geometry, properties, rebar, and stiffness modifiers
    Task<IReadOnlyList<DetailedFrameSectionInfo>> ReadDetailedFrameSectionsAsync(string? sectionNameFilter = null, CancellationToken cancellationToken = default);
    Task<DetailedFrameSectionInfo> ReadDetailedFrameSectionAsync(string sectionName, CancellationToken cancellationToken = default);

    // GAP-21: Shear-wall and concrete slab / punching shear design
    Task<DesignCapabilityStatusResult> RunShearWallDesignAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShearWallPierDesignSummary>> ReadShearWallPierSummaryAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ShearWallSpandrelDesignSummary>> ReadShearWallSpandrelSummaryAsync(CancellationToken cancellationToken = default);
    Task RunConcreteSlabDesignAsync(CancellationToken cancellationToken = default);
    Task<SlabPunchingShearReport> ReadSlabPunchingShearAsync(string groupName = "", CancellationToken cancellationToken = default);
}
