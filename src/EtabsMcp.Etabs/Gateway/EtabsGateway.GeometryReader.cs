using ETABSv1;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway
{
    public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<(IReadOnlyList<PointInfo>, IReadOnlyList<PointRestraintInfo>)>(model =>
        {
            var (points, restraints) = BulkGeometryReader.ReadPointsAndRestraints(
                new SapModelNativeGeometrySource(model),
                readStrategy);
            return (points, restraints);
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<PointInfo>> ReadPointsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<PointInfo>>(
            model => BulkGeometryReader.ReadPoints(new SapModelNativeGeometrySource(model), readStrategy),
            isFullSnapshot: false,
            cancellationToken);

    public Task<IReadOnlyList<PointRestraintInfo>> ReadRestraintsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<PointRestraintInfo>>(
            model => BulkGeometryReader.ReadRestraints(new SapModelNativeGeometrySource(model), readStrategy),
            isFullSnapshot: false,
            cancellationToken);

    public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<FrameInfo>>(
            model => BulkGeometryReader.ReadFrames(new SapModelNativeGeometrySource(model), readStrategy),
            isFullSnapshot: false,
            cancellationToken);

    public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<AreaInfo>>(
            model => BulkGeometryReader.ReadAreas(new SapModelNativeGeometrySource(model), readStrategy),
            isFullSnapshot: false,
            cancellationToken);

    public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<LinkInfo>>(model =>
        {
            var linkNames = ReadNames(model.LinkObj.GetNameList, "LinkObj.GetNameList");
            return ReadLinksCore(model, linkNames);
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<GridSystemInfo>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            return ReadGridSystemsCore(model, MapLength(length));
        }, isFullSnapshot: false, cancellationToken);

    public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(
        string objectType,
        string name,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model => ReadSingleObjectDetailsCore(model, objectType, name), isFullSnapshot: false, cancellationToken);

    private static List<LinkInfo> ReadLinksCore(cSapModel model, string[] linkNames)
    {
        var links = new List<LinkInfo>(linkNames.Length);
        foreach (var linkName in linkNames)
        {
            string startPoint = string.Empty;
            string endPoint = string.Empty;
            string linkProperty = string.Empty;
            RequireSuccess("LinkObj.GetPoints", model.LinkObj.GetPoints(linkName, ref startPoint, ref endPoint));
            RequireSuccess("LinkObj.GetProperty", model.LinkObj.GetProperty(linkName, ref linkProperty));
            links.Add(new LinkInfo(
                ModelTextSanitizer.PreserveIdentifier(linkName),
                ModelTextSanitizer.PreserveIdentifier(startPoint),
                ModelTextSanitizer.PreserveIdentifier(endPoint),
                ModelTextSanitizer.PreserveIdentifier(linkProperty)));
        }

        return links;
    }

    private static List<GridSystemInfo> ReadGridSystemsCore(cSapModel model, EngineeringUnit lengthUnit)
    {
        var gridNames = ReadNames(model.GridSys.GetNameList, "GridSys.GetNameList");
        var gridSystems = new List<GridSystemInfo>(gridNames.Length);
        foreach (var gridName in gridNames)
        {
            double originX = 0;
            double originY = 0;
            double rotation = 0;
            var storyRangeIsDefault = true;
            var topStory = string.Empty;
            var bottomStory = string.Empty;
            var bubbleSize = 0d;
            var gridColor = 0;
            var numX = 0;
            string[] idX = [];
            double[] ordX = [];
            bool[] visX = [];
            string[] bubX = [];
            var numY = 0;
            string[] idY = [];
            double[] ordY = [];
            bool[] visY = [];
            string[] bubY = [];
            var numGen = 0;
            string[] idGen = [];
            double[] genX1 = [], genY1 = [], genX2 = [], genY2 = [];
            bool[] visGen = [];
            string[] bubGen = [];

            var cartRet = model.GridSys.GetGridSysCartesian(
                gridName,
                ref originX, ref originY, ref rotation,
                ref storyRangeIsDefault, ref topStory, ref bottomStory, ref bubbleSize, ref gridColor,
                ref numX, ref idX, ref ordX, ref visX, ref bubX,
                ref numY, ref idY, ref ordY, ref visY, ref bubY,
                ref numGen, ref idGen, ref genX1, ref genY1, ref genX2, ref genY2, ref visGen, ref bubGen);

            if (cartRet == 0)
            {
                var xLines = Enumerable.Range(0, Math.Max(0, numX)).Select(i => new GridLineInfo(
                    ModelTextSanitizer.PreserveIdentifier(idX.ElementAtOrDefault(i) ?? string.Empty),
                    "X (Cartesian)",
                    UnitConverter.ToCanonical(new Quantity(ordX.ElementAtOrDefault(i), lengthUnit)),
                    null, null, null, null,
                    ModelTextSanitizer.SanitizeDisplayText(bubX.ElementAtOrDefault(i) ?? "End"),
                    visX.ElementAtOrDefault(i))).ToArray();

                var yLines = Enumerable.Range(0, Math.Max(0, numY)).Select(i => new GridLineInfo(
                    ModelTextSanitizer.PreserveIdentifier(idY.ElementAtOrDefault(i) ?? string.Empty),
                    "Y (Cartesian)",
                    UnitConverter.ToCanonical(new Quantity(ordY.ElementAtOrDefault(i), lengthUnit)),
                    null, null, null, null,
                    ModelTextSanitizer.SanitizeDisplayText(bubY.ElementAtOrDefault(i) ?? "End"),
                    visY.ElementAtOrDefault(i))).ToArray();

                var genLines = Enumerable.Range(0, Math.Max(0, numGen)).Select(i => new GridLineInfo(
                    ModelTextSanitizer.PreserveIdentifier(idGen.ElementAtOrDefault(i) ?? string.Empty),
                    "General (Cartesian)",
                    null,
                    UnitConverter.ToCanonical(new Quantity(genX1.ElementAtOrDefault(i), lengthUnit)),
                    UnitConverter.ToCanonical(new Quantity(genY1.ElementAtOrDefault(i), lengthUnit)),
                    UnitConverter.ToCanonical(new Quantity(genX2.ElementAtOrDefault(i), lengthUnit)),
                    UnitConverter.ToCanonical(new Quantity(genY2.ElementAtOrDefault(i), lengthUnit)),
                    ModelTextSanitizer.SanitizeDisplayText(bubGen.ElementAtOrDefault(i) ?? "End"),
                    visGen.ElementAtOrDefault(i))).ToArray();

                gridSystems.Add(new GridSystemInfo(
                    ModelTextSanitizer.PreserveIdentifier(gridName),
                    UnitConverter.ToCanonical(new Quantity(originX, lengthUnit)),
                    UnitConverter.ToCanonical(new Quantity(originY, lengthUnit)),
                    rotation,
                    xLines,
                    yLines,
                    genLines,
                    UnitConverter.ToCanonical(new Quantity(bubbleSize, lengthUnit))));
            }
            else
            {
                RequireSuccess("GridSys.GetGridSys", model.GridSys.GetGridSys(gridName, ref originX, ref originY, ref rotation));
                gridSystems.Add(new GridSystemInfo(
                    ModelTextSanitizer.PreserveIdentifier(gridName),
                    UnitConverter.ToCanonical(new Quantity(originX, lengthUnit)),
                    UnitConverter.ToCanonical(new Quantity(originY, lengthUnit)),
                    rotation));
            }
        }

        return gridSystems;
    }

    private static ObjectDetailsInfo? ReadSingleObjectDetailsCore(cSapModel model, string objectType, string name)
    {
        var normalizedType = objectType.Trim().ToLowerInvariant();
        var trimmedName = name.Trim();
        switch (normalizedType)
        {
            case "point":
            {
                var matched = FindMatchingName(ReadNames(model.PointObj.GetNameList, "PointObj.GetNameList"), trimmedName);
                return matched is null ? null : ReadPointDetailsCore(model, matched);
            }
            case "frame":
            {
                var matched = FindMatchingName(ReadNames(model.FrameObj.GetNameList, "FrameObj.GetNameList"), trimmedName);
                if (matched is null) return null;
                ReadPresentUnits(model, out _, out var length);
                return ReadFrameDetailsCore(model, matched, MapLength(length));
            }
            case "area":
            {
                var matched = FindMatchingName(ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList"), trimmedName);
                return matched is null ? null : ReadAreaDetailsCore(model, matched);
            }
            case "link":
            {
                var matched = FindMatchingName(ReadNames(model.LinkObj.GetNameList, "LinkObj.GetNameList"), trimmedName);
                return matched is null ? null : ReadLinkDetailsCore(model, matched);
            }
            default:
                return null;
        }
    }

    private static string? FindMatchingName(string[] names, string requestedName) =>
        names.FirstOrDefault(candidate => string.Equals(candidate, requestedName, StringComparison.OrdinalIgnoreCase));

    private static ObjectDetailsInfo ReadPointDetailsCore(cSapModel model, string pointName)
    {
        string label = string.Empty;
        string story = string.Empty;
        double axisA = 0;
        double axisB = 0;
        double axisC = 0;
        var advanced = false;
        eDiaphragmOption diaphragmOption = default;
        string diaphragmName = string.Empty;
        RequireSuccess("PointObj.GetLabelFromName", model.PointObj.GetLabelFromName(pointName, ref label, ref story));
        RequireSuccess("PointObj.GetLocalAxes", model.PointObj.GetLocalAxes(pointName, ref axisA, ref axisB, ref axisC, ref advanced));
        RequireSuccess("PointObj.GetDiaphragm", model.PointObj.GetDiaphragm(pointName, ref diaphragmOption, ref diaphragmName));
        return new ObjectDetailsInfo(
            "point",
            ModelTextSanitizer.PreserveIdentifier(pointName),
            OptionalIdentifier(label),
            OptionalIdentifier(story),
            [axisA, axisB, axisC],
            advanced,
            string.IsNullOrWhiteSpace(diaphragmName) ? diaphragmOption.ToString() : $"{diaphragmOption}:{ModelTextSanitizer.PreserveIdentifier(diaphragmName)}",
            null,
            null,
            [],
            null,
            null);
    }

    private static ObjectDetailsInfo ReadFrameDetailsCore(cSapModel model, string frameName, EngineeringUnit lengthUnit)
    {
        string label = string.Empty;
        string story = string.Empty;
        double localAxis = 0;
        var advanced = false;
        double[] modifiers = [];
        bool[] releasesStart = [];
        bool[] releasesEnd = [];
        double[] partialStart = [];
        double[] partialEnd = [];
        var automaticOffsets = false;
        double offsetStart = 0;
        double offsetEnd = 0;
        double rigidZoneFactor = 0;
        string pier = string.Empty;
        string spandrel = string.Empty;
        RequireSuccess("FrameObj.GetLabelFromName", model.FrameObj.GetLabelFromName(frameName, ref label, ref story));
        RequireSuccess("FrameObj.GetLocalAxes", model.FrameObj.GetLocalAxes(frameName, ref localAxis, ref advanced));
        RequireSuccess("FrameObj.GetModifiers", model.FrameObj.GetModifiers(frameName, ref modifiers));
        RequireSuccess("FrameObj.GetReleases", model.FrameObj.GetReleases(frameName, ref releasesStart, ref releasesEnd, ref partialStart, ref partialEnd));
        RequireSuccess("FrameObj.GetEndLengthOffset", model.FrameObj.GetEndLengthOffset(frameName, ref automaticOffsets, ref offsetStart, ref offsetEnd, ref rigidZoneFactor));
        RequireSuccessOrNotAssigned("FrameObj.GetPier", model.FrameObj.GetPier(frameName, ref pier));
        RequireSuccessOrNotAssigned("FrameObj.GetSpandrel", model.FrameObj.GetSpandrel(frameName, ref spandrel));
        return new ObjectDetailsInfo(
            "frame",
            ModelTextSanitizer.PreserveIdentifier(frameName),
            OptionalIdentifier(label),
            OptionalIdentifier(story),
            [localAxis],
            advanced,
            null,
            OptionalIdentifier(pier),
            OptionalIdentifier(spandrel),
            modifiers,
            new FrameReleaseInfo(releasesStart, releasesEnd, partialStart, partialEnd),
            new FrameEndOffsetInfo(
                automaticOffsets,
                UnitConverter.ToCanonical(new Quantity(offsetStart, lengthUnit)),
                UnitConverter.ToCanonical(new Quantity(offsetEnd, lengthUnit)),
                rigidZoneFactor));
    }

    private static ObjectDetailsInfo ReadAreaDetailsCore(cSapModel model, string areaName)
    {
        string label = string.Empty;
        string story = string.Empty;
        double localAxis = 0;
        var advanced = false;
        double[] modifiers = [];
        string diaphragm = string.Empty;
        string pier = string.Empty;
        string spandrel = string.Empty;
        RequireSuccess("AreaObj.GetLabelFromName", model.AreaObj.GetLabelFromName(areaName, ref label, ref story));
        RequireSuccess("AreaObj.GetLocalAxes", model.AreaObj.GetLocalAxes(areaName, ref localAxis, ref advanced));
        RequireSuccess("AreaObj.GetModifiers", model.AreaObj.GetModifiers(areaName, ref modifiers));
        RequireSuccess("AreaObj.GetDiaphragm", model.AreaObj.GetDiaphragm(areaName, ref diaphragm));
        RequireSuccessOrNotAssigned("AreaObj.GetPier", model.AreaObj.GetPier(areaName, ref pier));
        RequireSuccessOrNotAssigned("AreaObj.GetSpandrel", model.AreaObj.GetSpandrel(areaName, ref spandrel));
        return new ObjectDetailsInfo(
            "area",
            ModelTextSanitizer.PreserveIdentifier(areaName),
            OptionalIdentifier(label),
            OptionalIdentifier(story),
            [localAxis],
            advanced,
            OptionalIdentifier(diaphragm),
            OptionalIdentifier(pier),
            OptionalIdentifier(spandrel),
            modifiers,
            null,
            null);
    }

    private static ObjectDetailsInfo ReadLinkDetailsCore(cSapModel model, string linkName)
    {
        double localAxis = 0;
        var advanced = false;
        RequireSuccess("LinkObj.GetLocalAxes", model.LinkObj.GetLocalAxes(linkName, ref localAxis, ref advanced));
        return new ObjectDetailsInfo(
            "link",
            ModelTextSanitizer.PreserveIdentifier(linkName),
            null,
            null,
            [localAxis],
            advanced,
            null,
            null,
            null,
            [],
            null,
            null);
    }

    private static string? OptionalIdentifier(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : ModelTextSanitizer.PreserveIdentifier(value);
}
