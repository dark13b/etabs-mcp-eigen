namespace EtabsMcp.Domain.Inspection;

public sealed record NamedTypeInfo(string Name, string Type, int? Subtype = null);
