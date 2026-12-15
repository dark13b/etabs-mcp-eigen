namespace EtabsMcp.Domain.Analysis;

public enum DesignJobState { Running, Succeeded, Failed }

public sealed record DesignJobInfo(
    string JobId,
    string DesignType,
    DesignJobState State,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    bool? ResultsAvailable,
    string? Error);
