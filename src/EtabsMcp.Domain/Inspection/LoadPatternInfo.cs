namespace EtabsMcp.Domain.Inspection;

/// <summary>
/// A load-pattern definition. <paramref name="AutoLateral"/> is populated only for
/// auto-lateral-capable pattern types (the Quake and Wind families) that actually carry
/// a program-generated definition; it stays <c>null</c> for every other pattern type and
/// for capable-but-undefined ones. See <see cref="AutoLateralInfo"/>.
/// </summary>
public sealed record LoadPatternInfo(string Name, string Type, AutoLateralInfo? AutoLateral = null);
