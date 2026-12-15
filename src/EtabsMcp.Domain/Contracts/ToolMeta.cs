namespace EtabsMcp.Domain.Contracts;

public sealed record ToolMeta(
    string SessionId,
    string ModelRevision,
    long DurationMs,
    IReadOnlyList<string> Warnings)
{
    public string UnitsSystem { get; init; } = "kN-m-C";
}
