namespace EtabsMcp.Domain.Gateway;

public sealed record EtabsConnectionInfo(
    string Version,
    string? ModelPath,
    int? ProcessId = null,
    DateTimeOffset? ProcessStartTimeUtc = null);
