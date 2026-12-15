namespace EtabsMcp.Domain.Inspection;

public sealed record DesignPreferencesInfo(
    string ConcreteCode,
    string SteelCode,
    string CompositeBeamCode,
    string CompositeColumnCode);
