namespace EtabsMcp.Domain.Contracts;

public sealed record ToolError(
    string Code,
    string Message,
    bool Recoverable,
    string SuggestedAction,
    int? EtabsReturnCode = null,
    string? EtabsFunction = null,
    string? Operation = null,
    string? OperationId = null);
