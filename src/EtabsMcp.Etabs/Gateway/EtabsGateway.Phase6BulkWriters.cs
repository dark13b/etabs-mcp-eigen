using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

/// <summary>
/// Phase VI single-STA-dispatch bulk authoring writers with exact per-item partial-failure attribution.
/// </summary>
public sealed partial class EtabsGateway
{
    private static readonly TimeSpan BulkAuthoringTimeout = TimeSpan.FromSeconds(120);

    public Task<IReadOnlyList<string>> AddPointsBatchAsync(
        IReadOnlyList<(string Name, double XMeters, double YMeters, double ZMeters)> points,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<string>>(() =>
        {
            if (points.Count == 0)
            {
                return [];
            }

            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            var created = new List<string>(points.Count);

            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                try
                {
                    var actualName = string.Empty;
                    RequireSuccess(
                        "PointObj.AddCartesian",
                        model.PointObj.AddCartesian(
                            FromCanonicalLength(p.XMeters, length),
                            FromCanonicalLength(p.YMeters, length),
                            FromCanonicalLength(p.ZMeters, length),
                            ref actualName,
                            p.Name));
                    created.Add(ModelTextSanitizer.PreserveIdentifier(actualName));
                }
                catch (Exception ex)
                {
                    throw new BatchPartialMutationException(i, created, ex);
                }
            }

            return created;
        }, BulkAuthoringTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<IReadOnlyList<string>> AddFramesBatchAsync(
        IReadOnlyList<(string Name, string StartPoint, string EndPoint, string Section)> frames,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<string>>(() =>
        {
            if (frames.Count == 0)
            {
                return [];
            }

            var model = RequireModel();
            var created = new List<string>(frames.Count);

            for (var i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                try
                {
                    var actualName = string.Empty;
                    RequireSuccess(
                        "FrameObj.AddByPoint",
                        model.FrameObj.AddByPoint(f.StartPoint, f.EndPoint, ref actualName, f.Section, f.Name));
                    created.Add(ModelTextSanitizer.PreserveIdentifier(actualName));
                }
                catch (Exception ex)
                {
                    throw new BatchPartialMutationException(i, created, ex);
                }
            }

            return created;
        }, BulkAuthoringTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<IReadOnlyList<string>> AddAreasBatchAsync(
        IReadOnlyList<(string Name, IReadOnlyList<string> PointNames, string Property)> areas,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<string>>(() =>
        {
            if (areas.Count == 0)
            {
                return [];
            }

            var model = RequireModel();
            var created = new List<string>(areas.Count);

            for (var i = 0; i < areas.Count; i++)
            {
                var a = areas[i];
                try
                {
                    var pts = a.PointNames.ToArray();
                    var actualName = string.Empty;
                    RequireSuccess(
                        "AreaObj.AddByPoint",
                        model.AreaObj.AddByPoint(pts.Length, ref pts, ref actualName, a.Property, a.Name));
                    created.Add(ModelTextSanitizer.PreserveIdentifier(actualName));
                }
                catch (Exception ex)
                {
                    throw new BatchPartialMutationException(i, created, ex);
                }
            }

            return created;
        }, BulkAuthoringTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task AssignRestraintsBatchAsync(
        IReadOnlyList<(string PointName, IReadOnlyList<bool> DegreesOfFreedom)> restraints,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (restraints.Count == 0)
            {
                return true;
            }

            var model = RequireModel();
            var completed = new List<string>(restraints.Count);

            for (var i = 0; i < restraints.Count; i++)
            {
                var r = restraints[i];
                try
                {
                    var values = r.DegreesOfFreedom.ToArray();
                    RequireSuccess("PointObj.SetRestraint", model.PointObj.SetRestraint(r.PointName, ref values));
                    completed.Add(r.PointName);
                }
                catch (Exception ex)
                {
                    throw new BatchPartialMutationException(i, completed, ex);
                }
            }

            return true;
        }, BulkAuthoringTimeout, EtabsOperationKind.Mutating, cancellationToken);
}
