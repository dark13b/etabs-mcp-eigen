namespace EtabsMcp.Domain.Inspection;

public sealed record ModelFileInfo(
    string Path,
    bool IsLocked,
    long? SizeBytes,
    DateTimeOffset? LastModifiedUtc,
    string Fingerprint = "");
