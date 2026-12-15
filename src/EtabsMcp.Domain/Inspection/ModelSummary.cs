namespace EtabsMcp.Domain.Inspection;

public sealed record ModelSummary(
    ModelFileInfo File,
    PresentUnitSystem PresentUnits,
    ModelObjectCounts Counts);
