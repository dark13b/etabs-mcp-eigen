using ETABSv1;
using EtabsMcp.Application.Security;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway
{
    private static readonly IEqualityComparer<(string ObjectType, string Name)> ObjectStoryKeyComparer =
        new CaseInsensitiveObjectStoryKeyComparer();

    public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(
        IReadOnlyCollection<string> objectTypes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objectTypes);

        var requestedTypes = objectTypes
            .Where(static type => !string.IsNullOrWhiteSpace(type))
            .Select(static type => type.Trim().ToLowerInvariant())
            .Where(static type => type is "point" or "frame" or "area")
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (requestedTypes.Length == 0)
        {
            IReadOnlyDictionary<(string ObjectType, string Name), string?> empty =
                new Dictionary<(string ObjectType, string Name), string?>(ObjectStoryKeyComparer);
            return Task.FromResult(empty);
        }

        return ExecuteModelReadAsync<IReadOnlyDictionary<(string ObjectType, string Name), string?>>(
            model => ReadObjectStoriesCore(model, requestedTypes),
            isFullSnapshot: false,
            cancellationToken);
    }

    private static IReadOnlyDictionary<(string ObjectType, string Name), string?> ReadObjectStoriesCore(
        cSapModel model,
        string[] requestedTypes)
    {
        var result = new Dictionary<(string ObjectType, string Name), string?>(ObjectStoryKeyComparer);

        foreach (var objectType in requestedTypes)
        {
            var count = 0;
            string[] names = [];
            string[] labels = [];
            string[] stories = [];

            switch (objectType)
            {
                case "point":
                    RequireSuccess("PointObj.GetLabelNameList", model.PointObj.GetLabelNameList(ref count, ref names, ref labels, ref stories));
                    break;
                case "frame":
                    RequireSuccess("FrameObj.GetLabelNameList", model.FrameObj.GetLabelNameList(ref count, ref names, ref labels, ref stories));
                    break;
                case "area":
                    RequireSuccess("AreaObj.GetLabelNameList", model.AreaObj.GetLabelNameList(ref count, ref names, ref labels, ref stories));
                    break;
                default:
                    continue;
            }

            var safeCount = Math.Min(count, Math.Min(names?.Length ?? 0, stories?.Length ?? 0));
            for (var i = 0; i < safeCount; i++)
            {
                var safeName = ModelTextSanitizer.PreserveIdentifier(names![i]);
                result[(objectType, safeName)] = OptionalIdentifier(stories![i]);
            }
        }

        return result;
    }

    private sealed class CaseInsensitiveObjectStoryKeyComparer : IEqualityComparer<(string ObjectType, string Name)>
    {
        public bool Equals((string ObjectType, string Name) x, (string ObjectType, string Name) y) =>
            string.Equals(x.ObjectType, y.ObjectType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string ObjectType, string Name) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.ObjectType ?? string.Empty),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name ?? string.Empty));
    }
}
