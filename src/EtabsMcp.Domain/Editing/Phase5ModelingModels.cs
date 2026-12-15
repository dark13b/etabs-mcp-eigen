namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Result of safe dependency-checked load case deletion (GAP-26).
/// </summary>
public sealed record LoadCaseDeletionResult(
    string LoadCaseName,
    bool Deleted,
    IReadOnlyList<string> ReferencingCombos,
    string? Reason = null);

/// <summary>
/// Declarative grid line entry for Interactive Database Editing of
/// <c>Grid Definitions - Grid Lines</c> (GAP-15). All coordinates and ordinates are in canonical meters.
/// </summary>
public sealed record GridLineAuthoringEntry(
    string LineType,
    string Id,
    double? OrdinateMeters = null,
    double? AngleDegrees = null,
    double? X1Meters = null,
    double? Y1Meters = null,
    double? X2Meters = null,
    double? Y2Meters = null,
    string BubbleLocation = "End",
    bool Visible = true);

/// <summary>
/// Request to author or replace grid line ordinates for a grid system (GAP-15).
/// </summary>
public sealed record SetGridLinesRequest(
    string GridSystemName,
    IReadOnlyList<GridLineAuthoringEntry> Lines,
    bool ReplaceExistingForSystem = true);

/// <summary>
/// Verified readback summary after authoring grid lines (GAP-15).
/// </summary>
public sealed record SetGridLinesResult(
    string GridSystemName,
    int XLineCount,
    int YLineCount,
    int GeneralLineCount,
    int FatalErrors,
    int Errors,
    int Warnings);

/// <summary>
/// Single object assigned to an ETABS group (GAP-18).
/// </summary>
public sealed record GroupAssignmentMember(
    string ObjectType,
    string ObjectName);

/// <summary>
/// Group definition with its full member list (GAP-18).
/// </summary>
public sealed record GroupDetailsInfo(
    string Name,
    IReadOnlyList<GroupAssignmentMember> Members);

/// <summary>
/// Request to add or remove objects from an ETABS group (GAP-18).
/// </summary>
public sealed record GroupMembershipRequest(
    string GroupName,
    string ObjectType,
    IReadOnlyList<string> ObjectNames,
    bool Remove = false);

/// <summary>
/// Result of assigning or removing group membership (GAP-18).
/// </summary>
public sealed record GroupMembershipResult(
    string GroupName,
    string ObjectType,
    int UpdatedCount,
    bool Removed);

/// <summary>
/// Explicit request to clean up provably unused template definitions (RC-14).
/// </summary>
public sealed record UnusedDefinitionCleanupRequest(
    bool CleanFrameSections = true,
    bool CleanAreaSections = true,
    bool CleanMaterials = true,
    IReadOnlyList<string>? ExcludeNames = null,
    bool DryRun = false);

/// <summary>
/// Transparent report of unused template definition cleanup (RC-14).
/// </summary>
public sealed record UnusedDefinitionCleanupResult(
    bool DryRun,
    IReadOnlyList<string> DeletedFrameSections,
    IReadOnlyList<string> DeletedAreaSections,
    IReadOnlyList<string> DeletedMaterials,
    IReadOnlyList<string> SkippedInUse,
    IReadOnlyList<string> RefusedByEtabs);
