using ETABSv1;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Inspection;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway
{
    public Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(
        string? objectType = null,
        string? objectName = null,
        CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<LoadAssignmentInfo>>(model =>
        {
            var normalizedType = objectType?.Trim().ToLowerInvariant() ?? string.Empty;
            var trimmedName = objectName?.Trim();
            if (normalizedType == "link")
            {
                return [];
            }

            ReadPresentUnitsAll(model, out var force, out var length, out var temperature);
            var isBulkAll = string.IsNullOrWhiteSpace(trimmedName);

            if (isBulkAll)
            {
                return ReadLoadAssignmentsBulkOrFallback(model, normalizedType, force, length, temperature);
            }

            var pointNames = normalizedType is "" or "point"
                ? FilterSingleObjectName(ReadNames(model.PointObj.GetNameList, "PointObj.GetNameList"), trimmedName)
                : [];
            var frameNames = normalizedType is "" or "frame"
                ? FilterSingleObjectName(ReadNames(model.FrameObj.GetNameList, "FrameObj.GetNameList"), trimmedName)
                : [];
            var areaNames = normalizedType is "" or "area"
                ? FilterSingleObjectName(ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList"), trimmedName)
                : [];

            return ReadLoadAssignmentsCore(model, pointNames, frameNames, areaNames, force, length, temperature);
        }, isFullSnapshot: false, cancellationToken);

    private static List<LoadAssignmentInfo> ReadLoadAssignmentsBulkOrFallback(
        cSapModel model,
        string normalizedType,
        eForce force,
        eLength length,
        eTemperature temperature)
    {
        var loadAssignments = new List<LoadAssignmentInfo>();

        if (normalizedType is "" or "point")
        {
            if (!TryReadPointLoadsByGroupAll(model, force, length, loadAssignments))
            {
                var pointNames = ReadNames(model.PointObj.GetNameList, "PointObj.GetNameList");
                loadAssignments.AddRange(ReadLoadAssignmentsCore(model, pointNames, [], [], force, length, temperature));
            }
        }

        if (normalizedType is "" or "frame")
        {
            if (!TryReadFrameLoadsByGroupAll(model, force, length, temperature, loadAssignments))
            {
                var frameNames = ReadNames(model.FrameObj.GetNameList, "FrameObj.GetNameList");
                loadAssignments.AddRange(ReadLoadAssignmentsCore(model, [], frameNames, [], force, length, temperature));
            }
        }

        if (normalizedType is "" or "area")
        {
            if (!TryReadAreaLoadsByGroupAll(model, force, length, temperature, loadAssignments))
            {
                var areaNames = ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList");
                loadAssignments.AddRange(ReadLoadAssignmentsCore(model, [], [], areaNames, force, length, temperature));
            }
        }

        return loadAssignments;
    }

    private static bool TryReadPointLoadsByGroupAll(
        cSapModel model,
        eForce force,
        eLength length,
        List<LoadAssignmentInfo> target)
    {
        var batch = new List<LoadAssignmentInfo>();

        var itemCount = 0;
        string[] objectNames = [], patterns = [], coordinateSystems = [];
        int[] stepTypes = [];
        double[] v1 = [], v2 = [], v3 = [], v4 = [], v5 = [], v6 = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retForce = model.PointObj.GetLoadForce("All", ref itemCount, ref objectNames, ref patterns,
            ref stepTypes, ref coordinateSystems, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, eItemType.Group);
        if (retForce != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(new LoadAssignmentInfo("point", ModelTextSanitizer.PreserveIdentifier(objectNames[index]),
                ModelTextSanitizer.PreserveIdentifier(patterns[index]), "Force", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), null,
                Components(
                    ("F1", CanonicalForce(v1[index], force)), ("F2", CanonicalForce(v2[index], force)), ("F3", CanonicalForce(v3[index], force)),
                    ("M1", CanonicalMoment(v4[index], force, length)), ("M2", CanonicalMoment(v5[index], force, length)), ("M3", CanonicalMoment(v6[index], force, length)))));
        }

        itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; stepTypes = [];
        v1 = []; v2 = []; v3 = []; v4 = []; v5 = []; v6 = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retDispl = model.PointObj.GetLoadDispl("All", ref itemCount, ref objectNames, ref patterns,
            ref stepTypes, ref coordinateSystems, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, eItemType.Group);
        if (retDispl != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(new LoadAssignmentInfo("point", ModelTextSanitizer.PreserveIdentifier(objectNames[index]),
                ModelTextSanitizer.PreserveIdentifier(patterns[index]), "Displacement", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), null,
                Components(
                    ("U1", CanonicalLength(v1[index], length)), ("U2", CanonicalLength(v2[index], length)), ("U3", CanonicalLength(v3[index], length)),
                    ("R1", new CanonicalValue(v4[index], "rad")), ("R2", new CanonicalValue(v5[index], "rad")), ("R3", new CanonicalValue(v6[index], "rad")))));
        }

        target.AddRange(batch);
        return true;
    }

    private static bool TryReadFrameLoadsByGroupAll(
        cSapModel model,
        eForce force,
        eLength length,
        eTemperature temperature,
        List<LoadAssignmentInfo> target)
    {
        var batch = new List<LoadAssignmentInfo>();

        var itemCount = 0;
        string[] objectNames = [], patterns = [], coordinateSystems = [];
        int[] loadTypes = [], directions = [];
        double[] relative = [], absolute = [], values = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retPoint = model.FrameObj.GetLoadPoint("All", ref itemCount, ref objectNames, ref patterns,
            ref loadTypes, ref coordinateSystems, ref directions, ref relative, ref absolute, ref values, eItemType.Group);
        if (retPoint != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            var value = loadTypes[index] == 1 ? CanonicalForce(values[index], force) : CanonicalMoment(values[index], force, length);
            batch.Add(new LoadAssignmentInfo("frame", ModelTextSanitizer.PreserveIdentifier(objectNames[index]), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                loadTypes[index] == 1 ? "PointForce" : "PointMoment", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                Components(("value", value)), relative[index], relative[index], CanonicalLength(absolute[index], length), CanonicalLength(absolute[index], length)));
        }

        itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; loadTypes = []; directions = [];
        double[] relativeStart = [], relativeEnd = [], absoluteStart = [], absoluteEnd = [], valueStart = [], valueEnd = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retDist = model.FrameObj.GetLoadDistributed("All", ref itemCount, ref objectNames, ref patterns,
            ref loadTypes, ref coordinateSystems, ref directions, ref relativeStart, ref relativeEnd,
            ref absoluteStart, ref absoluteEnd, ref valueStart, ref valueEnd, eItemType.Group);
        if (retDist != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            var start = loadTypes[index] == 1 ? CanonicalForcePerLength(valueStart[index], force, length) : CanonicalMomentPerLength(valueStart[index], force, length);
            var end = loadTypes[index] == 1 ? CanonicalForcePerLength(valueEnd[index], force, length) : CanonicalMomentPerLength(valueEnd[index], force, length);
            batch.Add(new LoadAssignmentInfo("frame", ModelTextSanitizer.PreserveIdentifier(objectNames[index]), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                loadTypes[index] == 1 ? "DistributedForce" : "DistributedMoment", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                Components(("start", start), ("end", end)), relativeStart[index], relativeEnd[index],
                CanonicalLength(absoluteStart[index], length), CanonicalLength(absoluteEnd[index], length)));
        }

        itemCount = 0; objectNames = []; patterns = []; loadTypes = []; values = [];
        string[] thermalPatterns = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retTemp = model.FrameObj.GetLoadTemperature("All", ref itemCount, ref objectNames,
            ref patterns, ref loadTypes, ref values, ref thermalPatterns, eItemType.Group);
        if (retTemp != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(MapTemperatureLoad("frame", objectNames[index], patterns[index], loadTypes[index], values[index], temperature, length));
        }

        target.AddRange(batch);
        return true;
    }

    private static bool TryReadAreaLoadsByGroupAll(
        cSapModel model,
        eForce force,
        eLength length,
        eTemperature temperature,
        List<LoadAssignmentInfo> target)
    {
        var batch = new List<LoadAssignmentInfo>();

        var itemCount = 0;
        string[] objectNames = [], patterns = [], coordinateSystems = [];
        int[] directions = [];
        double[] values = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retUni = model.AreaObj.GetLoadUniform("All", ref itemCount, ref objectNames, ref patterns,
            ref coordinateSystems, ref directions, ref values, eItemType.Group);
        if (retUni != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(objectNames[index]), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                "UniformForce", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                Components(("value", CanonicalForcePerArea(values[index], force, length)))));
        }

        itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; directions = []; values = [];
        int[] distributionTypes = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retUtf = model.AreaObj.GetLoadUniformToFrame("All", ref itemCount, ref objectNames,
            ref patterns, ref coordinateSystems, ref directions, ref values, ref distributionTypes, eItemType.Group);
        if (retUtf == 0)
        {
            for (var index = 0; index < itemCount; index++)
            {
                batch.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(objectNames[index]), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    $"UniformToFrame({distributionTypes[index]})", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                    Components(("value", CanonicalForcePerArea(values[index], force, length)))));
            }
        }
        else if (retUtf != 1)
        {
            return false;
        }

        itemCount = 0; objectNames = []; patterns = [];
        int[] windTypes = [];
        double[] coefficients = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retWind = model.AreaObj.GetLoadWindPressure("All", ref itemCount, ref objectNames,
            ref patterns, ref windTypes, ref coefficients, eItemType.Group);
        if (retWind != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(objectNames[index]), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                $"WindPressure({windTypes[index]})", string.Empty, null, Components(("coefficient", new CanonicalValue(coefficients[index], "ratio")))));
        }

        itemCount = 0; objectNames = []; patterns = []; values = [];
        int[] thermalTypes = [];
        string[] thermalPatterns = [];
        EtabsMcp.Application.Auditing.TelemetryContext.Current?.RecordNativeOapiCall();
        var retTemp = model.AreaObj.GetLoadTemperature("All", ref itemCount, ref objectNames,
            ref patterns, ref thermalTypes, ref values, ref thermalPatterns, eItemType.Group);
        if (retTemp != 0)
        {
            return false;
        }

        for (var index = 0; index < itemCount; index++)
        {
            batch.Add(MapTemperatureLoad("area", objectNames[index], patterns[index], thermalTypes[index], values[index], temperature, length));
        }

        target.AddRange(batch);
        return true;
    }

    private static string[] FilterSingleObjectName(string[] names, string? requestedName)
    {
        if (string.IsNullOrWhiteSpace(requestedName))
        {
            return names;
        }

        var matched = FindMatchingName(names, requestedName);
        return matched is null ? [] : [matched];
    }

    private static List<LoadAssignmentInfo> ReadLoadAssignmentsCore(
        cSapModel model,
        string[] pointNames,
        string[] frameNames,
        string[] areaNames,
        eForce force,
        eLength length,
        eTemperature temperature)
    {
        var loadAssignments = new List<LoadAssignmentInfo>();

        foreach (var pointName in pointNames)
        {
            var itemCount = 0;
            string[] objectNames = [], patterns = [], coordinateSystems = [];
            int[] stepTypes = [];
            double[] v1 = [], v2 = [], v3 = [], v4 = [], v5 = [], v6 = [];
            RequireSuccess("PointObj.GetLoadForce", model.PointObj.GetLoadForce(pointName, ref itemCount, ref objectNames, ref patterns,
                ref stepTypes, ref coordinateSystems, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(new LoadAssignmentInfo("point", ModelTextSanitizer.PreserveIdentifier(pointName),
                    ModelTextSanitizer.PreserveIdentifier(patterns[index]), "Force", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), null,
                    Components(
                        ("F1", CanonicalForce(v1[index], force)), ("F2", CanonicalForce(v2[index], force)), ("F3", CanonicalForce(v3[index], force)),
                        ("M1", CanonicalMoment(v4[index], force, length)), ("M2", CanonicalMoment(v5[index], force, length)), ("M3", CanonicalMoment(v6[index], force, length)))));
            }

            itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; stepTypes = [];
            v1 = []; v2 = []; v3 = []; v4 = []; v5 = []; v6 = [];
            RequireSuccess("PointObj.GetLoadDispl", model.PointObj.GetLoadDispl(pointName, ref itemCount, ref objectNames, ref patterns,
                ref stepTypes, ref coordinateSystems, ref v1, ref v2, ref v3, ref v4, ref v5, ref v6, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(new LoadAssignmentInfo("point", ModelTextSanitizer.PreserveIdentifier(pointName),
                    ModelTextSanitizer.PreserveIdentifier(patterns[index]), "Displacement", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), null,
                    Components(
                        ("U1", CanonicalLength(v1[index], length)), ("U2", CanonicalLength(v2[index], length)), ("U3", CanonicalLength(v3[index], length)),
                        ("R1", new CanonicalValue(v4[index], "rad")), ("R2", new CanonicalValue(v5[index], "rad")), ("R3", new CanonicalValue(v6[index], "rad")))));
            }
        }

        foreach (var frameName in frameNames)
        {
            var itemCount = 0;
            string[] objectNames = [], patterns = [], coordinateSystems = [];
            int[] loadTypes = [], directions = [];
            double[] relative = [], absolute = [], values = [];
            RequireSuccess("FrameObj.GetLoadPoint", model.FrameObj.GetLoadPoint(frameName, ref itemCount, ref objectNames, ref patterns,
                ref loadTypes, ref coordinateSystems, ref directions, ref relative, ref absolute, ref values, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                var value = loadTypes[index] == 1 ? CanonicalForce(values[index], force) : CanonicalMoment(values[index], force, length);
                loadAssignments.Add(new LoadAssignmentInfo("frame", ModelTextSanitizer.PreserveIdentifier(frameName), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    loadTypes[index] == 1 ? "PointForce" : "PointMoment", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                    Components(("value", value)), relative[index], relative[index], CanonicalLength(absolute[index], length), CanonicalLength(absolute[index], length)));
            }

            itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; loadTypes = []; directions = [];
            double[] relativeStart = [], relativeEnd = [], absoluteStart = [], absoluteEnd = [], valueStart = [], valueEnd = [];
            RequireSuccess("FrameObj.GetLoadDistributed", model.FrameObj.GetLoadDistributed(frameName, ref itemCount, ref objectNames, ref patterns,
                ref loadTypes, ref coordinateSystems, ref directions, ref relativeStart, ref relativeEnd,
                ref absoluteStart, ref absoluteEnd, ref valueStart, ref valueEnd, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                var start = loadTypes[index] == 1 ? CanonicalForcePerLength(valueStart[index], force, length) : CanonicalMomentPerLength(valueStart[index], force, length);
                var end = loadTypes[index] == 1 ? CanonicalForcePerLength(valueEnd[index], force, length) : CanonicalMomentPerLength(valueEnd[index], force, length);
                loadAssignments.Add(new LoadAssignmentInfo("frame", ModelTextSanitizer.PreserveIdentifier(frameName), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    loadTypes[index] == 1 ? "DistributedForce" : "DistributedMoment", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                    Components(("start", start), ("end", end)), relativeStart[index], relativeEnd[index],
                    CanonicalLength(absoluteStart[index], length), CanonicalLength(absoluteEnd[index], length)));
            }

            itemCount = 0; objectNames = []; patterns = []; loadTypes = []; values = [];
            string[] thermalPatterns = [];
            RequireSuccess("FrameObj.GetLoadTemperature", model.FrameObj.GetLoadTemperature(frameName, ref itemCount, ref objectNames,
                ref patterns, ref loadTypes, ref values, ref thermalPatterns, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(MapTemperatureLoad("frame", frameName, patterns[index], loadTypes[index], values[index], temperature, length));
            }
        }

        foreach (var areaName in areaNames)
        {
            var itemCount = 0;
            string[] objectNames = [], patterns = [], coordinateSystems = [];
            int[] directions = [];
            double[] values = [];
            RequireSuccess("AreaObj.GetLoadUniform", model.AreaObj.GetLoadUniform(areaName, ref itemCount, ref objectNames, ref patterns,
                ref coordinateSystems, ref directions, ref values, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(areaName), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    "UniformForce", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                    Components(("value", CanonicalForcePerArea(values[index], force, length)))));
            }

            itemCount = 0; objectNames = []; patterns = []; coordinateSystems = []; directions = []; values = [];
            int[] distributionTypes = [];
            RequireSuccessOrNoRecords("AreaObj.GetLoadUniformToFrame", model.AreaObj.GetLoadUniformToFrame(areaName, ref itemCount, ref objectNames,
                ref patterns, ref coordinateSystems, ref directions, ref values, ref distributionTypes, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(areaName), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    $"UniformToFrame({distributionTypes[index]})", ModelTextSanitizer.PreserveIdentifier(coordinateSystems[index]), directions[index],
                    Components(("value", CanonicalForcePerArea(values[index], force, length)))));
            }

            itemCount = 0; objectNames = []; patterns = [];
            int[] windTypes = [];
            double[] coefficients = [];
            RequireSuccess("AreaObj.GetLoadWindPressure", model.AreaObj.GetLoadWindPressure(areaName, ref itemCount, ref objectNames,
                ref patterns, ref windTypes, ref coefficients, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(new LoadAssignmentInfo("area", ModelTextSanitizer.PreserveIdentifier(areaName), ModelTextSanitizer.PreserveIdentifier(patterns[index]),
                    $"WindPressure({windTypes[index]})", string.Empty, null, Components(("coefficient", new CanonicalValue(coefficients[index], "ratio")))));
            }

            itemCount = 0; objectNames = []; patterns = []; values = [];
            int[] thermalTypes = [];
            string[] thermalPatterns = [];
            RequireSuccess("AreaObj.GetLoadTemperature", model.AreaObj.GetLoadTemperature(areaName, ref itemCount, ref objectNames,
                ref patterns, ref thermalTypes, ref values, ref thermalPatterns, eItemType.Objects));
            for (var index = 0; index < itemCount; index++)
            {
                loadAssignments.Add(MapTemperatureLoad("area", areaName, patterns[index], thermalTypes[index], values[index], temperature, length));
            }
        }

        return loadAssignments;
    }

    internal static LoadAssignmentInfo MapTemperatureLoad(
        string objectType,
        string objectName,
        string pattern,
        int loadType,
        double rawValue,
        eTemperature temperature,
        eLength length)
    {
        var isUniformTemperature = loadType == 1;
        var canonical = isUniformTemperature
            ? CanonicalTemperatureChange(rawValue, temperature)
            : CanonicalTemperatureGradient(rawValue, temperature, length);
        return new LoadAssignmentInfo(
            objectType,
            ModelTextSanitizer.PreserveIdentifier(objectName),
            ModelTextSanitizer.PreserveIdentifier(pattern),
            isUniformTemperature ? "Temperature" : "TemperatureGradient",
            string.Empty,
            isUniformTemperature ? null : loadType,
            Components(("value", canonical)));
    }
}
