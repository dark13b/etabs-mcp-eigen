using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsChangeGateway
{
    Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default);
    Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default);
    Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default);
    Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default);
    Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default);
    Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default);
    Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default);
    Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default);
    Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default);
    Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken cancellationToken = default);
    Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default);
    Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default);
    Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken cancellationToken = default);
    Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default);
    Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default);
    Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken cancellationToken = default);
    Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default);
    Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default);
    Task SaveCurrentAsync(CancellationToken cancellationToken = default);
    Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default);
}
