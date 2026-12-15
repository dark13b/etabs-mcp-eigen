using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Application.Gateway;

public interface IEtabsGeometryReader
{
    Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken cancellationToken = default);
    async Task<IReadOnlyList<PointInfo>> ReadPointsAsync(CancellationToken cancellationToken = default) =>
        (await ReadPointsAndRestraintsAsync(cancellationToken).ConfigureAwait(false)).Points;
    async Task<IReadOnlyList<PointRestraintInfo>> ReadRestraintsAsync(CancellationToken cancellationToken = default) =>
        (await ReadPointsAndRestraintsAsync(cancellationToken).ConfigureAwait(false)).Restraints;
    Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken cancellationToken = default);
    Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken cancellationToken = default);
    async Task<IReadOnlyList<ObjectDetailsInfo>> ReadBulkObjectDetailsAsync(
        string objectType,
        IReadOnlyList<string>? names = null,
        CancellationToken cancellationToken = default)
    {
        if (names is null || names.Count == 0)
        {
            return [];
        }

        var list = new List<ObjectDetailsInfo>(names.Count);
        foreach (var name in names)
        {
            var detail = await ReadObjectDetailsAsync(objectType, name, cancellationToken).ConfigureAwait(false);
            if (detail is not null)
            {
                list.Add(detail);
            }
        }

        return list;
    }
    Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(
        IReadOnlyCollection<string> objectTypes,
        CancellationToken cancellationToken = default);
}
