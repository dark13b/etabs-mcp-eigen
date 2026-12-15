namespace EtabsMcp.Domain.Editing;

public sealed record ChangeSetOperation(
    string Type,
    string OperationId,
    string ObjectName,
    string? Section = null,
    bool[]? DegreesOfFreedom = null,
    bool[]? ReleasesStart = null,
    bool[]? ReleasesEnd = null,
    double[]? PartialFixityStart = null,
    double[]? PartialFixityEnd = null,
    bool? AutomaticEndOffsets = null,
    double? EndOffsetStartMeters = null,
    double? EndOffsetEndMeters = null,
    double? RigidZoneFactor = null,
    string[]? LoadTypes = null,
    string[]? LoadNames = null,
    double[]? LoadScaleFactors = null,
    string[]? CombinationTermTypes = null,
    string[]? CombinationTermNames = null,
    double[]? CombinationScaleFactors = null,
    string? ObjectType = null,
    string? NewName = null,
    int? DesignItem = null,
    string? DesignKey = null,
    double? DesignValue = null);
public sealed record FrameReleaseState(bool[] Start, bool[] End, double[] PartialStart, double[] PartialEnd);
public sealed record FrameEndOffsetState(bool Automatic, double StartMeters, double EndMeters, double RigidZoneFactor);
public sealed record StaticLoadCaseState(string[] Types, string[] Names, double[] ScaleFactors);
public sealed record ResponseComboState(string[] TermTypes, string[] TermNames, double[] ScaleFactors);
public sealed record ChangeSetAffectedObjects(
    IReadOnlyList<string> Items,
    int TotalCount,
    int ReturnedCount,
    bool Truncated);

public sealed record ChangeSetPreview(
    string ChangeSetId,
    string ModelRevision,
    int OperationCount,
    ChangeSetAffectedObjects AffectedObjects,
    IReadOnlyList<string> MaterialChanges,
    bool MaterialChangesTruncated,
    string ValidationStatus,
    IReadOnlyList<string> Warnings,
    string PayloadDigest,
    string ApprovalRequiredNote,
    string ConfirmationToken,
    DateTimeOffset ExpiresAt);
public sealed record ChangeSetApplyResult(string ChangeSetId, string BackupPath, string SavedPath, string ModelRevision, IReadOnlyList<string> AppliedOperationIds);
