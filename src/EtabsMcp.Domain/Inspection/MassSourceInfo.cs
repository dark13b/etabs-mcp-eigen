namespace EtabsMcp.Domain.Inspection;

public sealed record MassSourceInfo(
    bool IncludeElementSelfMass,
    bool IncludeAdditionalMass,
    bool IncludeLoadPatterns,
    IReadOnlyList<MassSourcePattern> LoadPatterns);

public sealed record MassSourcePattern(string Name, double Multiplier);
