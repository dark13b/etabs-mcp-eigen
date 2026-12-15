namespace EtabsMcp.Domain.Analysis;

public enum AnalysisJobState { Running, Succeeded, Failed, Cancelled }

public sealed record AnalysisJobInfo(
    string JobId,
    AnalysisJobState State,
    DateTimeOffset StartedUtc,
    DateTimeOffset? CompletedUtc,
    string? Error);

public sealed record AnalysisValidationInfo(
    bool IsModelLocked,
    IReadOnlyList<string> SelectedCases,
    IReadOnlyList<string> AvailableCases,
    IReadOnlyList<string> Warnings);
