using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

/// <summary>
/// Gateway contract for Phase IV structural stiffness modifiers (P0-01),
/// frame local-axis orientation &amp; I/J connectivity (P0-05),
/// and full engineering material property read/write (P0-08).
/// All physical quantities use canonical SI units (<c>kN, m, C</c>).
/// </summary>
public interface IEtabsStiffnessGateway
{
    // P0-01: Frame stiffness modifiers (section property & per-object assignment)
    Task<FrameStiffnessModifiers> ReadFrameSectionModifiersAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<FrameStiffnessModifierWriteResult> SetFrameSectionModifiersAsync(string sectionName, FrameStiffnessModifiers modifiers, CancellationToken cancellationToken = default);
    Task<FrameStiffnessModifiers> ReadFrameObjectModifiersAsync(string frameName, CancellationToken cancellationToken = default);
    Task<FrameStiffnessModifierWriteResult> SetFrameObjectModifiersAsync(string frameName, FrameStiffnessModifiers modifiers, CancellationToken cancellationToken = default);
    Task<FrameStiffnessModifierDeleteResult> DeleteFrameObjectModifiersAsync(string frameName, CancellationToken cancellationToken = default);
    Task<EffectiveFrameStiffnessModifiers> ReadEffectiveFrameModifiersAsync(string frameName, CancellationToken cancellationToken = default);

    // P0-01: Area stiffness modifiers (section property & per-object assignment)
    Task<AreaStiffnessModifiers> ReadAreaSectionModifiersAsync(string sectionName, CancellationToken cancellationToken = default);
    Task<AreaStiffnessModifierWriteResult> SetAreaSectionModifiersAsync(string sectionName, AreaStiffnessModifiers modifiers, CancellationToken cancellationToken = default);
    Task<AreaStiffnessModifiers> ReadAreaObjectModifiersAsync(string areaName, CancellationToken cancellationToken = default);
    Task<AreaStiffnessModifierWriteResult> SetAreaObjectModifiersAsync(string areaName, AreaStiffnessModifiers modifiers, CancellationToken cancellationToken = default);
    Task<AreaStiffnessModifierDeleteResult> DeleteAreaObjectModifiersAsync(string areaName, CancellationToken cancellationToken = default);
    Task<EffectiveAreaStiffnessModifiers> ReadEffectiveAreaModifiersAsync(string areaName, CancellationToken cancellationToken = default);

    // P0-05: Frame local axes & I/J connectivity reconciliation
    Task<FrameLocalAxesInfo> ReadFrameLocalAxesAsync(string frameName, CancellationToken cancellationToken = default);
    Task<FrameLocalAxesWriteResult> SetFrameLocalAxesAsync(
        string frameName,
        double angleDegrees,
        string? expectedPointI = null,
        string? expectedPointJ = null,
        CancellationToken cancellationToken = default);

    // P0-08: Material engineering properties (canonical SI: kN, m, C)
    Task<MaterialEngineeringProperties> ReadMaterialEngineeringPropertiesAsync(string materialName, CancellationToken cancellationToken = default);
    async Task<IReadOnlyDictionary<string, MaterialEngineeringProperties>> ReadMaterialEngineeringPropertiesBatchAsync(
        IReadOnlyList<string> materialNames,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, MaterialEngineeringProperties>(materialNames.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var name in materialNames)
        {
            try
            {
                result[name] = await ReadMaterialEngineeringPropertiesAsync(name, cancellationToken).ConfigureAwait(false);
            }
            catch (EtabsMcp.Domain.Errors.EtabsMcpException)
            {
            }
        }

        return result;
    }
    Task<MaterialEngineeringWriteResult> WriteMaterialEngineeringPropertiesAsync(MaterialEngineeringWriteRequest request, CancellationToken cancellationToken = default);
}
