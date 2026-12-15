using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

/// <summary>
/// Phase V gateway contract for grid-line ordinate authoring (GAP-15),
/// group definition and membership management (GAP-18),
/// and explicit dependency-checked unused template definition cleanup (RC-14).
/// </summary>
public interface IEtabsPhase5ModelingGateway
{
    // GAP-15: Grid line authoring via Interactive Database Editing ("Grid Definitions - Grid Lines")
    Task<SetGridLinesResult> SetGridLinesAsync(SetGridLinesRequest request, CancellationToken cancellationToken = default);

    // GAP-18: Group definitions & object membership
    Task<IReadOnlyList<GroupDetailsInfo>> ReadGroupsWithMembersAsync(CancellationToken cancellationToken = default);
    Task SetGroupAsync(string name, int color = -1, CancellationToken cancellationToken = default);
    Task DeleteGroupAsync(string name, CancellationToken cancellationToken = default);
    Task<GroupMembershipResult> SetGroupMembershipAsync(GroupMembershipRequest request, CancellationToken cancellationToken = default);

    // RC-14: Explicit safe unused template definition cleanup
    Task<UnusedDefinitionCleanupResult> CleanupUnusedDefinitionsAsync(UnusedDefinitionCleanupRequest request, CancellationToken cancellationToken = default);
}
