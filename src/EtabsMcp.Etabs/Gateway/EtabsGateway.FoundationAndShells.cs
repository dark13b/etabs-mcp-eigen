using System.Globalization;
using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Etabs.Threading;
using EtabsMcp.Etabs.Units;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway : IEtabsFoundationGateway
{
    internal const string AreaSpringTableKey = "Spring Property Definitions - Area Springs";
    internal const string PointSpringTableKey = "Spring Property Definitions - Point Springs";
    internal const string FloorAutoMeshTableKey = "Area Assignments - Floor Auto Mesh Options";
    internal const string WallAutoMeshTableKey = "Area Assignments - Wall Auto Mesh Options";
    internal const string GlobalFloorAutoMeshTableKey = "Analysis Options - Automatic Mesh Settings for Floors";

    private const double PolygonMinAreaSquareMeters = 1e-6;
    private const double PolygonPlanarityToleranceMeters = 1e-3;
    private const double PolygonDuplicateVertexToleranceMeters = 1e-9;
    private const double SegmentIntersectionEpsilon = 1e-9;

    // =========================================================================
    // P0-02: Area Spring Properties & Assignments
    // =========================================================================

    public Task<IReadOnlyList<AreaSpringPropertyInfo>> ReadAreaSpringPropertiesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<AreaSpringPropertyInfo>>(ReadAreaSpringPropertiesCore, isFullSnapshot: false, cancellationToken);

    public Task<AreaSpringPropertyInfo> ReadAreaSpringPropertyAsync(string name, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validName = RequireIdentifier(nameof(name), name);
            var tableMap = TryReadAreaSpringNonlinearMap(model);
            ReadPresentUnits(model, out var force, out var length);
            return ReadAreaSpringPropertyCore(model, validName, force, length, tableMap);
        }, isFullSnapshot: false, cancellationToken);

    public Task<AreaSpringPropertyInfo> SetAreaSpringPropertyAsync(AreaSpringPropertyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateAreaSpringRequest(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            var u1 = FromCanonicalForcePerVolume(request.U1KnPerM3, force, length);
            var u2 = FromCanonicalForcePerVolume(request.U2KnPerM3, force, length);
            var u3 = FromCanonicalForcePerVolume(request.U3KnPerM3, force, length);

            RequireSuccess(
                "PropAreaSpring.SetAreaSpringProp",
                model.PropAreaSpring.SetAreaSpringProp(
                    request.Name,
                    u1,
                    u2,
                    u3,
                    (int)request.NonlinearOption3,
                    request.SpringOption,
                    request.SoilProfile ?? string.Empty,
                    request.EndLengthRatio,
                    request.Period,
                    request.Color,
                    request.Notes ?? string.Empty,
                    string.Empty));

            // Independent readback using both native GetAreaSpringProp and DatabaseTables
            // (workaround for ETABS 22.7 GetAreaSpringProp leaving NonlinearOption3 unmodified).
            var tableMap = TryReadAreaSpringNonlinearMap(model);
            var readback = ReadAreaSpringPropertyCore(model, request.Name, force, length, tableMap);
            if (!readback.NonlinearOptionVerifiedByTable)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area spring property '{request.Name}' was written, but independent DatabaseTables readback of '{AreaSpringTableKey}' could not verify NonlinearOption3.");
            }

            if (readback.NonlinearOption3 != request.NonlinearOption3)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area spring property '{request.Name}' readback mismatch: expected NonlinearOption3={request.NonlinearOption3}, actual={readback.NonlinearOption3}.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeleteAreaSpringPropertyAsync(string name, CancellationToken cancellationToken = default)
    {
        var validName = RequireIdentifier(nameof(name), name);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("PropAreaSpring.Delete", model.PropAreaSpring.Delete(validName));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AreaSpringAssignmentInfo> ReadAreaSpringAssignmentAsync(string areaName, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validArea = RequireIdentifier(nameof(areaName), areaName);
            return ReadAreaSpringAssignmentCore(model, validArea);
        }, isFullSnapshot: false, cancellationToken);

    public Task<AreaSpringAssignmentInfo> SetAreaSpringAssignmentAsync(
        string areaName,
        string springPropertyName,
        CancellationToken cancellationToken = default)
    {
        var validArea = RequireIdentifier(nameof(areaName), areaName);
        var validSpring = RequireIdentifier(nameof(springPropertyName), springPropertyName);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            // Never silently substitute restraints for soil springs: fail closed if assignment fails.
            RequireSuccess(
                "AreaObj.SetSpringAssignment",
                model.AreaObj.SetSpringAssignment(validArea, validSpring, eItemType.Objects));

            var readback = ReadAreaSpringAssignmentCore(model, validArea);
            if (!string.Equals(readback.SpringPropertyName, validSpring, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{validArea}' spring assignment readback mismatch: expected '{validSpring}', actual '{readback.SpringPropertyName ?? "<none>"}'.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeleteAreaSpringAssignmentAsync(string areaName, CancellationToken cancellationToken = default)
    {
        var validArea = RequireIdentifier(nameof(areaName), areaName);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("AreaObj.DeleteSpring", model.AreaObj.DeleteSpring(validArea, eItemType.Objects));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // P0-02: Point Spring Properties & Assignments
    // =========================================================================

    public Task<IReadOnlyList<PointSpringPropertyInfo>> ReadPointSpringPropertiesAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<PointSpringPropertyInfo>>(ReadPointSpringPropertiesCore, isFullSnapshot: false, cancellationToken);

    public Task<PointSpringPropertyInfo> ReadPointSpringPropertyAsync(string name, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validName = RequireIdentifier(nameof(name), name);
            var nonlinearMap = TryReadPointSpringNonlinearMap(model);
            ReadPresentUnits(model, out var force, out var length);
            return ReadPointSpringPropertyCore(model, validName, force, length, nonlinearMap);
        }, isFullSnapshot: false, cancellationToken);

    public Task<PointSpringPropertyInfo> SetPointSpringPropertyAsync(PointSpringPropertyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePointSpringRequest(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            double[] stiffness =
            [
                FromCanonicalForcePerLength(request.UxKnPerM, force, length),
                FromCanonicalForcePerLength(request.UyKnPerM, force, length),
                FromCanonicalForcePerLength(request.UzKnPerM, force, length),
                FromCanonicalMomentPerRadian(request.RxKnMPerRad, force, length),
                FromCanonicalMomentPerRadian(request.RyKnMPerRad, force, length),
                FromCanonicalMomentPerRadian(request.RzKnMPerRad, force, length)
            ];

            RequireSuccess(
                "PropPointSpring.SetPointSpringProp",
                model.PropPointSpring.SetPointSpringProp(
                    request.Name,
                    request.SpringOption,
                    ref stiffness,
                    request.CoordinateSystem,
                    request.SoilProfile ?? string.Empty,
                    request.Footing ?? string.Empty,
                    request.Period,
                    request.Color,
                    request.Notes ?? string.Empty,
                    string.Empty));

            var nonlinearMap = TryReadPointSpringNonlinearMap(model);
            return ReadPointSpringPropertyCore(model, request.Name, force, length, nonlinearMap);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeletePointSpringPropertyAsync(string name, CancellationToken cancellationToken = default)
    {
        var validName = RequireIdentifier(nameof(name), name);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("PropPointSpring.Delete", model.PropPointSpring.Delete(validName));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<PointSpringAssignmentInfo> ReadPointSpringAssignmentAsync(string pointName, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validPoint = RequireIdentifier(nameof(pointName), pointName);
            ReadPresentUnits(model, out var force, out var length);
            return ReadPointSpringAssignmentCore(model, validPoint, force, length);
        }, isFullSnapshot: false, cancellationToken);

    public Task<PointSpringAssignmentInfo> SetPointSpringAssignmentAsync(
        string pointName,
        string springPropertyName,
        CancellationToken cancellationToken = default)
    {
        var validPoint = RequireIdentifier(nameof(pointName), pointName);
        var validSpring = RequireIdentifier(nameof(springPropertyName), springPropertyName);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);
            RequireSuccess(
                "PointObj.SetSpringAssignment",
                model.PointObj.SetSpringAssignment(validPoint, validSpring, eItemType.Objects));

            var readback = ReadPointSpringAssignmentCore(model, validPoint, force, length);
            if (!string.Equals(readback.SpringPropertyName, validSpring, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Point '{validPoint}' spring assignment readback mismatch: expected '{validSpring}', actual '{readback.SpringPropertyName ?? "<none>"}'.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<PointSpringAssignmentInfo> SetDirectPointSpringAsync(
        DirectPointSpringRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateDirectPointSpringRequest(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            double[] stiffness =
            [
                FromCanonicalForcePerLength(request.U1KnPerM, force, length),
                FromCanonicalForcePerLength(request.U2KnPerM, force, length),
                FromCanonicalForcePerLength(request.U3KnPerM, force, length),
                FromCanonicalMomentPerRadian(request.R1KnMPerRad, force, length),
                FromCanonicalMomentPerRadian(request.R2KnMPerRad, force, length),
                FromCanonicalMomentPerRadian(request.R3KnMPerRad, force, length)
            ];

            RequireSuccess(
                "PointObj.SetSpring",
                model.PointObj.SetSpring(
                    request.PointName,
                    ref stiffness,
                    eItemType.Objects,
                    request.IsLocalCoordinateSystem,
                    request.Replace));

            return ReadPointSpringAssignmentCore(model, request.PointName, force, length);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeletePointSpringAssignmentAsync(string pointName, CancellationToken cancellationToken = default)
    {
        var validPoint = RequireIdentifier(nameof(pointName), pointName);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("PointObj.DeleteSpring", model.PointObj.DeleteSpring(validPoint, eItemType.Objects));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // P0-02: Area Auto-Mesh (DatabaseTables)
    // =========================================================================

    public Task<IReadOnlyList<FloorAutoMeshOption>> ReadFloorAutoMeshOptionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<FloorAutoMeshOption>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            var (fields, numRecords, data) = ReadDatabaseTableForDisplay(model, FloorAutoMeshTableKey);
            return ParseFloorAutoMeshTable(fields, numRecords, data, length);
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<FloorAutoMeshOption>> SetFloorAutoMeshOptionsAsync(
        IReadOnlyList<FloorAutoMeshOption> options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "At least one floor auto-mesh option must be supplied.");
        }

        foreach (var option in options)
        {
            ValidateFloorAutoMeshOption(option);
        }

        return queue.InvokeAsync<IReadOnlyList<FloorAutoMeshOption>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var (tableVersion, fields, numRecords, existingData) = ReadDatabaseTableForEditing(
                model,
                FloorAutoMeshTableKey,
                defaultVersion: 1,
                defaultFields: ["UniqueName", "MeshOption", "N1", "N2", "AtBeams", "AtWalls", "AtGrids", "Submesh", "SubmeshSize", "Restraints"]);

            try
            {
                var (updatedRecords, updatedData) = BuildFloorAutoMeshTableUpdate(fields, numRecords, existingData, options, length);
                ApplyDatabaseTableEdit(model, FloorAutoMeshTableKey, tableVersion, fields, updatedRecords, updatedData);
            }
            catch
            {
                try { _ = model.DatabaseTables.CancelTableEditing(); } catch { }
                throw;
            }

            // Independent readback verification
            var (rbFields, rbCount, rbData) = ReadDatabaseTableForDisplay(model, FloorAutoMeshTableKey);
            var readback = ParseFloorAutoMeshTable(rbFields, rbCount, rbData, length);
            var readbackByName = readback.ToDictionary(row => row.UniqueName, StringComparer.Ordinal);
            foreach (var requested in options)
            {
                if (!readbackByName.TryGetValue(requested.UniqueName, out var actual)
                    || !AreAutoMeshOptionsEquivalent(actual.MeshOption, requested.MeshOption))
                {
                    throw new EtabsMcpException(
                        ErrorCode.ApiCallFailed,
                        $"Floor auto-mesh readback verification failed for area '{requested.UniqueName}' (requested='{requested.MeshOption}', actual='{(readbackByName.TryGetValue(requested.UniqueName, out var found) ? found.MeshOption : "<missing>")}').");
                }
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<IReadOnlyList<WallAutoMeshOption>> ReadWallAutoMeshOptionsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<WallAutoMeshOption>>(model =>
        {
            var (fields, numRecords, data) = ReadDatabaseTableForDisplay(model, WallAutoMeshTableKey);
            return ParseWallAutoMeshTable(fields, numRecords, data);
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<WallAutoMeshOption>> SetWallAutoMeshOptionsAsync(
        IReadOnlyList<WallAutoMeshOption> options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "At least one wall auto-mesh option must be supplied.");
        }

        foreach (var option in options)
        {
            ValidateWallAutoMeshOption(option);
        }

        return queue.InvokeAsync<IReadOnlyList<WallAutoMeshOption>>(() =>
        {
            var model = RequireModel();
            var (tableVersion, fields, numRecords, existingData) = ReadDatabaseTableForEditing(
                model,
                WallAutoMeshTableKey,
                defaultVersion: 2,
                defaultFields: ["UniqueName", "MeshOption", "Nv", "Nh", "Restraints"]);

            try
            {
                var (updatedRecords, updatedData) = BuildWallAutoMeshTableUpdate(fields, numRecords, existingData, options);
                ApplyDatabaseTableEdit(model, WallAutoMeshTableKey, tableVersion, fields, updatedRecords, updatedData);
            }
            catch
            {
                try { _ = model.DatabaseTables.CancelTableEditing(); } catch { }
                throw;
            }

            // Independent readback verification
            var (rbFields, rbCount, rbData) = ReadDatabaseTableForDisplay(model, WallAutoMeshTableKey);
            var readback = ParseWallAutoMeshTable(rbFields, rbCount, rbData);
            var readbackByName = readback.ToDictionary(row => row.UniqueName, StringComparer.Ordinal);
            foreach (var requested in options)
            {
                if (!readbackByName.TryGetValue(requested.UniqueName, out var actual)
                    || !AreAutoMeshOptionsEquivalent(actual.MeshOption, requested.MeshOption))
                {
                    throw new EtabsMcpException(
                        ErrorCode.ApiCallFailed,
                        $"Wall auto-mesh readback verification failed for area '{requested.UniqueName}' (requested='{requested.MeshOption}', actual='{(readbackByName.TryGetValue(requested.UniqueName, out var found) ? found.MeshOption : "<missing>")}').");
                }
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<GlobalFloorAutoMeshSettings> ReadGlobalFloorAutoMeshSettingsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            var (fields, numRecords, data) = ReadDatabaseTableForDisplay(model, GlobalFloorAutoMeshTableKey);
            return ParseGlobalFloorAutoMeshTable(fields, numRecords, data, length);
        }, isFullSnapshot: false, cancellationToken);

    public Task<GlobalFloorAutoMeshSettings> SetGlobalFloorAutoMeshSettingsAsync(
        GlobalFloorAutoMeshSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateGlobalFloorAutoMeshSettings(settings);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var (tableVersion, fields, numRecords, existingData) = ReadDatabaseTableForEditing(
                model,
                GlobalFloorAutoMeshTableKey,
                defaultVersion: 1,
                defaultFields: ["MeshOpt", "Localized", "MergeJoints", "MaxMeshSize"]);

            try
            {
                var (updatedRecords, updatedData) = BuildGlobalFloorAutoMeshTableUpdate(fields, numRecords, existingData, settings, length);
                ApplyDatabaseTableEdit(model, GlobalFloorAutoMeshTableKey, tableVersion, fields, updatedRecords, updatedData);
            }
            catch
            {
                try { _ = model.DatabaseTables.CancelTableEditing(); } catch { }
                throw;
            }

            var (rbFields, rbCount, rbData) = ReadDatabaseTableForDisplay(model, GlobalFloorAutoMeshTableKey);
            var readback = ParseGlobalFloorAutoMeshTable(rbFields, rbCount, rbData, length);
            var isRectangular = string.Equals(settings.MeshOption, "Rectangular", StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(readback.MeshOption, settings.MeshOption, StringComparison.OrdinalIgnoreCase)
                || (isRectangular && (readback.Localized != settings.Localized || readback.MergeJoints != settings.MergeJoints)))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Global floor auto-mesh settings readback verification failed for '{GlobalFloorAutoMeshTableKey}'.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // P0-04: Area Openings (GAP-09)
    // =========================================================================

    public Task<IReadOnlyList<AreaOpeningInfo>> ReadAreaOpeningsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<AreaOpeningInfo>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            var areaNames = ReadNames(model.AreaObj.GetNameList, "AreaObj.GetNameList");
            var openings = new List<AreaOpeningInfo>();
            foreach (var areaName in areaNames)
            {
                var isOpening = false;
                RequireSuccess("AreaObj.GetOpening", model.AreaObj.GetOpening(areaName, ref isOpening));
                if (isOpening)
                {
                    openings.Add(ReadAreaOpeningCore(model, areaName, length));
                }
            }

            return openings;
        }, isFullSnapshot: false, cancellationToken);

    public Task<AreaOpeningInfo> ReadAreaOpeningAsync(string areaName, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validArea = RequireIdentifier(nameof(areaName), areaName);
            ReadPresentUnits(model, out _, out var length);
            return ReadAreaOpeningCore(model, validArea, length);
        }, isFullSnapshot: false, cancellationToken);

    public Task<AreaOpeningInfo> CreateAreaOpeningByCoordsAsync(
        CreateOpeningByCoordsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (normalizedVertices, _) = NormalizeOpeningPolygon(request.Vertices, request.EnforceCounterClockwise);
        var csys = string.IsNullOrWhiteSpace(request.CoordinateSystem) ? "Global" : request.CoordinateSystem.Trim();

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var count = normalizedVertices.Count;
            var xs = new double[count];
            var ys = new double[count];
            var zs = new double[count];
            for (var i = 0; i < count; i++)
            {
                xs[i] = FromCanonicalLength(normalizedVertices[i].X, length);
                ys[i] = FromCanonicalLength(normalizedVertices[i].Y, length);
                zs[i] = FromCanonicalLength(normalizedVertices[i].Z, length);
            }

            var createdName = string.Empty;
            RequireSuccess(
                "AreaObj.AddByCoord",
                model.AreaObj.AddByCoord(count, ref xs, ref ys, ref zs, ref createdName, "None", request.UserName ?? string.Empty, csys));

            try
            {
                RequireSuccess(
                    "AreaObj.SetOpening",
                    model.AreaObj.SetOpening(createdName, true, eItemType.Objects));
            }
            catch
            {
                model.AreaObj.Delete(createdName, eItemType.Objects);
                throw;
            }

            var readback = ReadAreaOpeningCore(model, createdName, length);
            if (!readback.IsOpening || readback.Vertices.Count != count)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area opening '{createdName}' readback verification failed (IsOpening={readback.IsOpening}, Vertices={readback.Vertices.Count}, Expected={count}).");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AreaOpeningInfo> CreateAreaOpeningByPointsAsync(
        CreateOpeningByPointsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.PointNames is null || request.PointNames.Count < 3)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "An area opening requires at least 3 point names.");
        }

        var pointNames = request.PointNames
            .Select((pt, idx) => RequireIdentifier($"pointNames[{idx}]", pt))
            .ToArray();

        if (pointNames.Distinct(StringComparer.Ordinal).Count() != pointNames.Length)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "Opening point names must be distinct.");
        }

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            // Validate geometry of the referenced points before mutating ETABS.
            var vertices = new Point3D[pointNames.Length];
            for (var i = 0; i < pointNames.Length; i++)
            {
                double x = 0, y = 0, z = 0;
                RequireSuccess("PointObj.GetCoordCartesian", model.PointObj.GetCoordCartesian(pointNames[i], ref x, ref y, ref z, "Global"));
                vertices[i] = new Point3D(
                    CanonicalLength(x, length).Value,
                    CanonicalLength(y, length).Value,
                    CanonicalLength(z, length).Value);
            }

            var validation = ValidateOpeningPolygon(vertices);
            if (!validation.IsValid)
            {
                throw new EtabsMcpException(
                    ErrorCode.ChangeSetInvalid,
                    $"Invalid opening polygon defined by points: {validation.FailureReason}");
            }

            var createdName = string.Empty;
            var ptsArray = pointNames.ToArray();
            RequireSuccess(
                "AreaObj.AddByPoint",
                model.AreaObj.AddByPoint(ptsArray.Length, ref ptsArray, ref createdName, "None", request.UserName ?? string.Empty));

            try
            {
                RequireSuccess(
                    "AreaObj.SetOpening",
                    model.AreaObj.SetOpening(createdName, true, eItemType.Objects));
            }
            catch
            {
                model.AreaObj.Delete(createdName, eItemType.Objects);
                throw;
            }

            var readback = ReadAreaOpeningCore(model, createdName, length);
            if (!readback.IsOpening || readback.PointNames.Count != pointNames.Length)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area opening '{createdName}' readback verification failed (IsOpening={readback.IsOpening}, Points={readback.PointNames.Count}).");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AreaOpeningInfo> SetAreaOpeningAsync(
        string areaName,
        bool isOpening,
        CancellationToken cancellationToken = default)
    {
        var validArea = RequireIdentifier(nameof(areaName), areaName);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            RequireSuccess("AreaObj.SetOpening", model.AreaObj.SetOpening(validArea, isOpening, eItemType.Objects));

            var readback = ReadAreaOpeningCore(model, validArea, length);
            if (readback.IsOpening != isOpening)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area '{validArea}' opening state readback mismatch: expected {isOpening}, actual {readback.IsOpening}.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task DeleteAreaOpeningAsync(
        string areaName,
        bool allowNonOpeningDelete = false,
        CancellationToken cancellationToken = default)
    {
        var validArea = RequireIdentifier(nameof(areaName), areaName);
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var isOpening = false;
            RequireSuccess("AreaObj.GetOpening", model.AreaObj.GetOpening(validArea, ref isOpening));
            if (!isOpening && !allowNonOpeningDelete)
            {
                throw new EtabsMcpException(
                    ErrorCode.ChangeSetInvalid,
                    $"Refusing to delete area '{validArea}' because GetOpening returned false. Pass allowNonOpeningDelete=true to override.");
            }

            RequireSuccess("AreaObj.Delete", model.AreaObj.Delete(validArea, eItemType.Objects));
            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // =========================================================================
    // GAP-12 & GAP-13: Detailed Slab/Deck & Wall Section Inspection
    // =========================================================================

    public Task<IReadOnlyList<SlabSectionDetails>> ReadSlabSectionDetailsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<SlabSectionDetails>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            var count = 0;
            string[] names = [];
            RequireSuccess("PropArea.GetNameList", model.PropArea.GetNameList(ref count, ref names, 0));

            var slabs = new List<SlabSectionDetails>();
            foreach (var sectionName in names.Take(count))
            {
                if (TryReadSlabOrDeckSectionCore(model, sectionName, length, out var details))
                {
                    slabs.Add(details!);
                }
            }

            return slabs;
        }, isFullSnapshot: false, cancellationToken);

    public Task<SlabSectionDetails> ReadSlabSectionDetailAsync(string sectionName, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validName = RequireIdentifier(nameof(sectionName), sectionName);
            ReadPresentUnits(model, out _, out var length);
            if (!TryReadSlabOrDeckSectionCore(model, validName, length, out var details))
            {
                throw new EtabsMcpException(
                    ErrorCode.ObjectNotFound,
                    $"Area section '{validName}' was not found as a slab or deck section.");
            }

            return details!;
        }, isFullSnapshot: false, cancellationToken);

    public Task<IReadOnlyList<WallSectionDetails>> ReadWallSectionDetailsAsync(CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync<IReadOnlyList<WallSectionDetails>>(model =>
        {
            ReadPresentUnits(model, out _, out var length);
            var count = 0;
            string[] names = [];
            RequireSuccess("PropArea.GetNameList", model.PropArea.GetNameList(ref count, ref names, 0));

            var walls = new List<WallSectionDetails>();
            foreach (var sectionName in names.Take(count))
            {
                if (TryReadWallSectionCore(model, sectionName, length, out var details))
                {
                    walls.Add(details!);
                }
            }

            return walls;
        }, isFullSnapshot: false, cancellationToken);

    public Task<WallSectionDetails> ReadWallSectionDetailAsync(string sectionName, CancellationToken cancellationToken = default) =>
        ExecuteModelReadAsync(model =>
        {
            var validName = RequireIdentifier(nameof(sectionName), sectionName);
            ReadPresentUnits(model, out _, out var length);
            if (!TryReadWallSectionCore(model, validName, length, out var details))
            {
                throw new EtabsMcpException(
                    ErrorCode.ObjectNotFound,
                    $"Area section '{validName}' was not found as a wall section.");
            }

            return details!;
        }, isFullSnapshot: false, cancellationToken);

    // =========================================================================
    // Core Native COM Helpers
    // =========================================================================

    private static List<AreaSpringPropertyInfo> ReadAreaSpringPropertiesCore(cSapModel model)
    {
        ReadPresentUnits(model, out var force, out var length);
        var names = ReadNames(model.PropAreaSpring.GetNameList, "PropAreaSpring.GetNameList");
        var tableMap = TryReadAreaSpringNonlinearMap(model);

        var result = new List<AreaSpringPropertyInfo>(names.Length);
        foreach (var name in names)
        {
            result.Add(ReadAreaSpringPropertyCore(model, name, force, length, tableMap));
        }

        return result;
    }

    private static AreaSpringPropertyInfo ReadAreaSpringPropertyCore(
        cSapModel model,
        string name,
        eForce force,
        eLength length,
        IReadOnlyDictionary<string, AreaSpringNonlinearOption> tableMap)
    {
        double u1 = 0, u2 = 0, u3 = 0, endLengthRatio = 0, period = 0;
        var nonlinearOption3 = -1; // Sentinel: ETABS 22.7 leaves this unchanged.
        var springOption = 0;
        var soilProfile = string.Empty;
        var color = 0;
        var notes = string.Empty;
        var guid = string.Empty;

        RequireSuccess(
            "PropAreaSpring.GetAreaSpringProp",
            model.PropAreaSpring.GetAreaSpringProp(
                name,
                ref u1,
                ref u2,
                ref u3,
                ref nonlinearOption3,
                ref springOption,
                ref soilProfile,
                ref endLengthRatio,
                ref period,
                ref color,
                ref notes,
                ref guid));

        var verifiedByTable = tableMap.TryGetValue(name, out var resolvedNonlinear);
        if (!verifiedByTable)
        {
            resolvedNonlinear = Enum.IsDefined(typeof(AreaSpringNonlinearOption), nonlinearOption3)
                ? (AreaSpringNonlinearOption)nonlinearOption3
                : AreaSpringNonlinearOption.None;
        }

        return new AreaSpringPropertyInfo(
            ModelTextSanitizer.PreserveIdentifier(name),
            ToCanonicalForcePerVolume(u1, force, length),
            ToCanonicalForcePerVolume(u2, force, length),
            ToCanonicalForcePerVolume(u3, force, length),
            resolvedNonlinear,
            springOption,
            Optional(soilProfile),
            endLengthRatio,
            period,
            color,
            Optional(notes),
            verifiedByTable);
    }

    private static IReadOnlyDictionary<string, AreaSpringNonlinearOption> TryReadAreaSpringNonlinearMap(cSapModel model)
    {
        var requestedFields = Array.Empty<string>();
        var tableVersion = 0;
        string[] fieldsIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForDisplayArray(
            AreaSpringTableKey,
            ref requestedFields,
            string.Empty,
            ref tableVersion,
            ref fieldsIncluded,
            ref numberRecords,
            ref tableData);

        if (rc != 0 || numberRecords <= 0 || fieldsIncluded is null || fieldsIncluded.Length == 0 || tableData is null)
        {
            return new Dictionary<string, AreaSpringNonlinearOption>(StringComparer.Ordinal);
        }

        return ParseAreaSpringNonlinearOptionsFromTable(fieldsIncluded, numberRecords, tableData);
    }

    private static AreaSpringAssignmentInfo ReadAreaSpringAssignmentCore(cSapModel model, string areaName)
    {
        var springProp = string.Empty;
        var rc = model.AreaObj.GetSpringAssignment(areaName, ref springProp);
        RequireSuccessOrNotAssigned("AreaObj.GetSpringAssignment", rc);
        var assigned = rc == 0 && !string.IsNullOrWhiteSpace(springProp) && !string.Equals(springProp.Trim(), "None", StringComparison.OrdinalIgnoreCase)
            ? ModelTextSanitizer.PreserveIdentifier(springProp)
            : null;
        return new AreaSpringAssignmentInfo(ModelTextSanitizer.PreserveIdentifier(areaName), assigned);
    }

    private static List<PointSpringPropertyInfo> ReadPointSpringPropertiesCore(cSapModel model)
    {
        ReadPresentUnits(model, out var force, out var length);
        var names = ReadNames(model.PropPointSpring.GetNameList, "PropPointSpring.GetNameList");
        var nonlinearMap = TryReadPointSpringNonlinearMap(model);

        var result = new List<PointSpringPropertyInfo>(names.Length);
        foreach (var name in names)
        {
            result.Add(ReadPointSpringPropertyCore(model, name, force, length, nonlinearMap));
        }

        return result;
    }

    private static PointSpringPropertyInfo ReadPointSpringPropertyCore(
        cSapModel model,
        string name,
        eForce force,
        eLength length,
        IReadOnlyDictionary<string, string> nonlinearMap)
    {
        var springOption = 0;
        double[] k = [];
        var csys = string.Empty;
        var soilProfile = string.Empty;
        var footing = string.Empty;
        var period = 0d;
        var color = 0;
        var notes = string.Empty;
        var guid = string.Empty;

        RequireSuccess(
            "PropPointSpring.GetPointSpringProp",
            model.PropPointSpring.GetPointSpringProp(
                name,
                ref springOption,
                ref k,
                ref csys,
                ref soilProfile,
                ref footing,
                ref period,
                ref color,
                ref notes,
                ref guid));

        if (k is null || k.Length < 6)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"PropPointSpring.GetPointSpringProp('{name}') returned an invalid stiffness array of length {k?.Length ?? 0}.");
        }

        nonlinearMap.TryGetValue(name, out var nonlinearOption);

        return new PointSpringPropertyInfo(
            ModelTextSanitizer.PreserveIdentifier(name),
            springOption,
            ToCanonicalForcePerLength(k[0], force, length),
            ToCanonicalForcePerLength(k[1], force, length),
            ToCanonicalForcePerLength(k[2], force, length),
            ToCanonicalMomentPerRadian(k[3], force, length),
            ToCanonicalMomentPerRadian(k[4], force, length),
            ToCanonicalMomentPerRadian(k[5], force, length),
            string.IsNullOrWhiteSpace(csys) ? "Global" : ModelTextSanitizer.Sanitize(csys),
            Optional(soilProfile),
            Optional(footing),
            period,
            color,
            Optional(notes),
            Optional(nonlinearOption ?? string.Empty));
    }

    private static IReadOnlyDictionary<string, string> TryReadPointSpringNonlinearMap(cSapModel model)
    {
        var requestedFields = Array.Empty<string>();
        var tableVersion = 0;
        string[] fieldsIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForDisplayArray(
            PointSpringTableKey,
            ref requestedFields,
            string.Empty,
            ref tableVersion,
            ref fieldsIncluded,
            ref numberRecords,
            ref tableData);

        if (rc != 0 || numberRecords <= 0 || fieldsIncluded is null || fieldsIncluded.Length == 0 || tableData is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return ParsePointSpringNonlinearOptionsFromTable(fieldsIncluded, numberRecords, tableData);
    }

    private static PointSpringAssignmentInfo ReadPointSpringAssignmentCore(
        cSapModel model,
        string pointName,
        eForce force,
        eLength length)
    {
        var springProp = string.Empty;
        var propRc = model.PointObj.GetSpringAssignment(pointName, ref springProp);
        RequireSuccessOrNotAssigned("PointObj.GetSpringAssignment", propRc);
        var assignedProp = propRc == 0 && !string.IsNullOrWhiteSpace(springProp) && !string.Equals(springProp.Trim(), "None", StringComparison.OrdinalIgnoreCase)
            ? ModelTextSanitizer.PreserveIdentifier(springProp)
            : null;

        var isCoupled = false;
        var coupledRc = model.PointObj.IsSpringCoupled(pointName, ref isCoupled);
        RequireSuccessOrNotAssigned("PointObj.IsSpringCoupled", coupledRc);

        double[] k = [];
        var springRc = model.PointObj.GetSpring(pointName, ref k);
        RequireSuccessOrNotAssigned("PointObj.GetSpring", springRc);

        var directK = springRc == 0 && k is { Length: >= 6 } ? k : null;
        return new PointSpringAssignmentInfo(
            ModelTextSanitizer.PreserveIdentifier(pointName),
            assignedProp,
            directK is not null ? ToCanonicalForcePerLength(directK[0], force, length) : null,
            directK is not null ? ToCanonicalForcePerLength(directK[1], force, length) : null,
            directK is not null ? ToCanonicalForcePerLength(directK[2], force, length) : null,
            directK is not null ? ToCanonicalMomentPerRadian(directK[3], force, length) : null,
            directK is not null ? ToCanonicalMomentPerRadian(directK[4], force, length) : null,
            directK is not null ? ToCanonicalMomentPerRadian(directK[5], force, length) : null,
            coupledRc == 0 && isCoupled);
    }

    private static AreaOpeningInfo ReadAreaOpeningCore(cSapModel model, string areaName, eLength length)
    {
        var isOpening = false;
        RequireSuccess("AreaObj.GetOpening", model.AreaObj.GetOpening(areaName, ref isOpening));

        var propName = string.Empty;
        RequireSuccess("AreaObj.GetProperty", model.AreaObj.GetProperty(areaName, ref propName));

        var pointCount = 0;
        string[] rawPoints = [];
        RequireSuccess("AreaObj.GetPoints", model.AreaObj.GetPoints(areaName, ref pointCount, ref rawPoints));
        var pointNames = rawPoints.Take(pointCount).Select(ModelTextSanitizer.PreserveIdentifier).ToArray();

        var vertices = new Point3D[pointNames.Length];
        for (var i = 0; i < pointNames.Length; i++)
        {
            double x = 0, y = 0, z = 0;
            RequireSuccess("PointObj.GetCoordCartesian", model.PointObj.GetCoordCartesian(pointNames[i], ref x, ref y, ref z, "Global"));
            vertices[i] = new Point3D(
                CanonicalLength(x, length).Value,
                CanonicalLength(y, length).Value,
                CanonicalLength(z, length).Value);
        }

        var validation = ValidateOpeningPolygon(vertices);
        return new AreaOpeningInfo(
            ModelTextSanitizer.PreserveIdentifier(areaName),
            isOpening,
            ModelTextSanitizer.PreserveIdentifier(propName),
            pointNames,
            vertices,
            new CanonicalValue(validation.AreaSquareMeters, "m2"),
            validation.IsCounterClockwise);
    }

    private static bool TryReadSlabOrDeckSectionCore(
        cSapModel model,
        string sectionName,
        eLength length,
        out SlabSectionDetails? details)
    {
        var slabType = eSlabType.Slab;
        var shellType = eShellType.ShellThin;
        var matProp = string.Empty;
        var thickness = 0d;
        var color = 0;
        var notes = string.Empty;
        var guid = string.Empty;

        var slabRc = model.PropArea.GetSlab(sectionName, ref slabType, ref shellType, ref matProp, ref thickness, ref color, ref notes, ref guid);
        if (slabRc == 0)
        {
            var modifiers = ReadAreaSectionModifiersCore(model, sectionName);
            details = new SlabSectionDetails(
                ModelTextSanitizer.PreserveIdentifier(sectionName),
                AreaSectionKind.Slab,
                slabType.ToString(),
                shellType.ToString(),
                ModelTextSanitizer.PreserveIdentifier(matProp),
                CanonicalLength(thickness, length),
                color,
                Optional(notes),
                modifiers);
            return true;
        }

        var deckType = eDeckType.Filled;
        var deckRc = model.PropArea.GetDeck(sectionName, ref deckType, ref shellType, ref matProp, ref thickness, ref color, ref notes, ref guid);
        if (deckRc == 0)
        {
            var modifiers = ReadAreaSectionModifiersCore(model, sectionName);
            details = new SlabSectionDetails(
                ModelTextSanitizer.PreserveIdentifier(sectionName),
                AreaSectionKind.Deck,
                deckType.ToString(),
                shellType.ToString(),
                ModelTextSanitizer.PreserveIdentifier(matProp),
                CanonicalLength(thickness, length),
                color,
                Optional(notes),
                modifiers);
            return true;
        }

        details = null;
        return false;
    }

    private static bool TryReadWallSectionCore(
        cSapModel model,
        string sectionName,
        eLength length,
        out WallSectionDetails? details)
    {
        var wallType = eWallPropType.Specified;
        var shellType = eShellType.ShellThin;
        var matProp = string.Empty;
        var thickness = 0d;
        var color = 0;
        var notes = string.Empty;
        var guid = string.Empty;

        var wallRc = model.PropArea.GetWall(sectionName, ref wallType, ref shellType, ref matProp, ref thickness, ref color, ref notes, ref guid);
        if (wallRc != 0)
        {
            details = null;
            return false;
        }

        var modifiers = ReadAreaSectionModifiersCore(model, sectionName);
        details = new WallSectionDetails(
            ModelTextSanitizer.PreserveIdentifier(sectionName),
            AreaSectionKind.Wall,
            wallType.ToString(),
            shellType.ToString(),
            ModelTextSanitizer.PreserveIdentifier(matProp),
            CanonicalLength(thickness, length),
            color,
            Optional(notes),
            modifiers);
        return true;
    }

    private static (string[] Fields, int NumberRecords, string[] TableData) ReadDatabaseTableForDisplay(
        cSapModel model,
        string tableKey)
    {
        var requestedFields = Array.Empty<string>();
        var tableVersion = 0;
        string[] fieldsIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForDisplayArray(
            tableKey,
            ref requestedFields,
            string.Empty,
            ref tableVersion,
            ref fieldsIncluded,
            ref numberRecords,
            ref tableData);

        if (rc == 1 && numberRecords == 0)
        {
            return (fieldsIncluded ?? [], 0, []);
        }

        RequireSuccess($"DatabaseTables.GetTableForDisplayArray({tableKey})", rc);
        return (fieldsIncluded ?? [], numberRecords, tableData ?? []);
    }

    private static (int TableVersion, string[] Fields, int NumberRecords, string[] TableData) ReadDatabaseTableForEditing(
        cSapModel model,
        string tableKey,
        int defaultVersion,
        string[] defaultFields)
    {
        var tableVersion = defaultVersion;
        string[] fieldsIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];
        var rc = model.DatabaseTables.GetTableForEditingArray(
            tableKey,
            string.Empty,
            ref tableVersion,
            ref fieldsIncluded,
            ref numberRecords,
            ref tableData);

        if (rc == 1 && numberRecords == 0)
        {
            var effectiveFields = fieldsIncluded is { Length: > 0 } ? fieldsIncluded : defaultFields;
            var effectiveVersion = tableVersion > 0 ? tableVersion : defaultVersion;
            return (effectiveVersion, effectiveFields, 0, []);
        }

        RequireSuccess($"DatabaseTables.GetTableForEditingArray({tableKey})", rc);
        return (tableVersion > 0 ? tableVersion : defaultVersion, fieldsIncluded ?? defaultFields, numberRecords, tableData ?? []);
    }

    private static DatabaseTableApplyResult ApplyDatabaseTableEdit(
        cSapModel model,
        string tableKey,
        int tableVersion,
        string[] fields,
        int numberRecords,
        string[] tableData)
    {
        var version = tableVersion;
        var fieldsCopy = fields.ToArray();
        var dataCopy = tableData.ToArray();
        RequireSuccess(
            $"DatabaseTables.SetTableForEditingArray({tableKey})",
            model.DatabaseTables.SetTableForEditingArray(tableKey, ref version, ref fieldsCopy, numberRecords, ref dataCopy));

        var numFatal = 0;
        var numErr = 0;
        var numWarn = 0;
        var numInfo = 0;
        var importLog = string.Empty;
        var applyRc = model.DatabaseTables.ApplyEditedTables(true, ref numFatal, ref numErr, ref numWarn, ref numInfo, ref importLog);
        var result = new DatabaseTableApplyResult(numFatal, numErr, numWarn, numInfo, importLog ?? string.Empty);

        try
        {
            ValidateDatabaseTableApplyResult(tableKey, applyRc, result);
        }
        catch
        {
            model.DatabaseTables.CancelTableEditing();
            throw;
        }

        return result;
    }

    // =========================================================================
    // Testable Internal Static Helpers: Dimensional Unit Conversions
    // =========================================================================

    internal static (eForce Force, eLength Length, eTemperature Temperature) GetUnitComponents(eUnits units) => units switch
    {
        eUnits.lb_in_F => (eForce.lb, eLength.inch, eTemperature.F),
        eUnits.lb_ft_F => (eForce.lb, eLength.ft, eTemperature.F),
        eUnits.kip_in_F => (eForce.kip, eLength.inch, eTemperature.F),
        eUnits.kip_ft_F => (eForce.kip, eLength.ft, eTemperature.F),
        eUnits.kN_mm_C => (eForce.kN, eLength.mm, eTemperature.C),
        eUnits.kN_m_C => (eForce.kN, eLength.m, eTemperature.C),
        eUnits.kgf_mm_C => (eForce.kgf, eLength.mm, eTemperature.C),
        eUnits.kgf_m_C => (eForce.kgf, eLength.m, eTemperature.C),
        eUnits.N_mm_C => (eForce.N, eLength.mm, eTemperature.C),
        eUnits.N_m_C => (eForce.N, eLength.m, eTemperature.C),
        eUnits.Ton_mm_C => (eForce.tonf, eLength.mm, eTemperature.C),
        eUnits.Ton_m_C => (eForce.tonf, eLength.m, eTemperature.C),
        eUnits.kN_cm_C => (eForce.kN, eLength.cm, eTemperature.C),
        eUnits.kgf_cm_C => (eForce.kgf, eLength.cm, eTemperature.C),
        eUnits.N_cm_C => (eForce.N, eLength.cm, eTemperature.C),
        eUnits.Ton_cm_C => (eForce.tonf, eLength.cm, eTemperature.C),
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS unit system: {units}.")
    };

    /// <summary>Converts Force / Length (F/L) from model units to canonical kN/m.</summary>
    internal static CanonicalValue ToCanonicalForcePerLength(double value, eForce force, eLength length)
    {
        RequireFinite("forcePerLength", value);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return new CanonicalValue(value * (f / l), "kN/m");
    }

    /// <summary>Converts Force / Length (F/L) from canonical kN/m to model units.</summary>
    internal static double FromCanonicalForcePerLength(double knPerM, eForce force, eLength length)
    {
        RequireFinite(nameof(knPerM), knPerM);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return knPerM / (f / l);
    }

    /// <summary>Converts Force / Area (F/L^2) from model units to canonical kN/m2.</summary>
    internal static CanonicalValue ToCanonicalForcePerArea(double value, eForce force, eLength length)
    {
        RequireFinite("forcePerArea", value);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return new CanonicalValue(value * (f / (l * l)), "kN/m2");
    }

    /// <summary>Converts Force / Area (F/L^2) from canonical kN/m2 to model units.</summary>
    internal static double FromCanonicalForcePerArea(double knPerM2, eForce force, eLength length)
    {
        RequireFinite(nameof(knPerM2), knPerM2);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return knPerM2 / (f / (l * l));
    }

    /// <summary>Converts Force / Volume (F/L^3, subgrade modulus) from model units to canonical kN/m3.</summary>
    internal static CanonicalValue ToCanonicalForcePerVolume(double value, eForce force, eLength length)
    {
        RequireFinite("forcePerVolume", value);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return new CanonicalValue(value * (f / (l * l * l)), "kN/m3");
    }

    /// <summary>Converts Force / Volume (F/L^3, subgrade modulus) from canonical kN/m3 to model units.</summary>
    internal static double FromCanonicalForcePerVolume(double knPerM3, eForce force, eLength length)
    {
        RequireFinite(nameof(knPerM3), knPerM3);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return knPerM3 / (f / (l * l * l));
    }

    /// <summary>Converts Moment / Rotation (F*L/rad) from model units to canonical kN-m/rad.</summary>
    internal static CanonicalValue ToCanonicalMomentPerRadian(double value, eForce force, eLength length)
    {
        RequireFinite("momentPerRadian", value);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return new CanonicalValue(value * (f * l), "kN-m/rad");
    }

    /// <summary>Converts Moment / Rotation (F*L/rad) from canonical kN-m/rad to model units.</summary>
    internal static double FromCanonicalMomentPerRadian(double knMPerRad, eForce force, eLength length)
    {
        RequireFinite(nameof(knMPerRad), knMPerRad);
        var f = CanonicalForce(1.0, force).Value;
        var l = CanonicalLength(1.0, length).Value;
        return knMPerRad / (f * l);
    }

    // =========================================================================
    // Testable Internal Static Helpers: Request Validation
    // =========================================================================

    internal static void ValidateAreaSpringRequest(AreaSpringPropertyRequest request)
    {
        RequireIdentifier(nameof(request.Name), request.Name);
        RequireNonNegativeFinite(nameof(request.U1KnPerM3), request.U1KnPerM3);
        RequireNonNegativeFinite(nameof(request.U2KnPerM3), request.U2KnPerM3);
        RequireNonNegativeFinite(nameof(request.U3KnPerM3), request.U3KnPerM3);

        if (!Enum.IsDefined(request.NonlinearOption3))
        {
            throw new EtabsMcpException(
                ErrorCode.ChangeSetInvalid,
                $"Invalid area spring NonlinearOption3 value: {request.NonlinearOption3}.");
        }

        if (request.SpringOption < 1)
        {
            throw new EtabsMcpException(
                ErrorCode.ChangeSetInvalid,
                $"Area spring SpringOption must be >= 1, got {request.SpringOption}.");
        }

        RequireNonNegativeFinite(nameof(request.EndLengthRatio), request.EndLengthRatio);
        RequireNonNegativeFinite(nameof(request.Period), request.Period);
    }

    internal static void ValidatePointSpringRequest(PointSpringPropertyRequest request)
    {
        RequireIdentifier(nameof(request.Name), request.Name);
        RequireNonNegativeFinite(nameof(request.UxKnPerM), request.UxKnPerM);
        RequireNonNegativeFinite(nameof(request.UyKnPerM), request.UyKnPerM);
        RequireNonNegativeFinite(nameof(request.UzKnPerM), request.UzKnPerM);
        RequireNonNegativeFinite(nameof(request.RxKnMPerRad), request.RxKnMPerRad);
        RequireNonNegativeFinite(nameof(request.RyKnMPerRad), request.RyKnMPerRad);
        RequireNonNegativeFinite(nameof(request.RzKnMPerRad), request.RzKnMPerRad);

        if (request.SpringOption < 1)
        {
            throw new EtabsMcpException(
                ErrorCode.ChangeSetInvalid,
                $"Point spring SpringOption must be >= 1, got {request.SpringOption}.");
        }

        if (request.CoordinateSystem is null)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "Point spring CoordinateSystem must not be null.");
        }

        RequireNonNegativeFinite(nameof(request.Period), request.Period);
    }

    internal static void ValidateDirectPointSpringRequest(DirectPointSpringRequest request)
    {
        RequireIdentifier(nameof(request.PointName), request.PointName);
        RequireNonNegativeFinite(nameof(request.U1KnPerM), request.U1KnPerM);
        RequireNonNegativeFinite(nameof(request.U2KnPerM), request.U2KnPerM);
        RequireNonNegativeFinite(nameof(request.U3KnPerM), request.U3KnPerM);
        RequireNonNegativeFinite(nameof(request.R1KnMPerRad), request.R1KnMPerRad);
        RequireNonNegativeFinite(nameof(request.R2KnMPerRad), request.R2KnMPerRad);
        RequireNonNegativeFinite(nameof(request.R3KnMPerRad), request.R3KnMPerRad);
    }

    internal static void ValidateFloorAutoMeshOption(FloorAutoMeshOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        RequireIdentifier(nameof(option.UniqueName), option.UniqueName);
        if (string.IsNullOrWhiteSpace(option.MeshOption))
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "Floor auto-mesh MeshOption must not be empty.");
        }

        if (option.N1.HasValue && option.N1.Value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Floor auto-mesh N1 must be positive, got {option.N1.Value}.");
        }

        if (option.N2.HasValue && option.N2.Value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Floor auto-mesh N2 must be positive, got {option.N2.Value}.");
        }

        if (option.SubmeshSizeMeters.HasValue)
        {
            RequirePositiveFinite(nameof(option.SubmeshSizeMeters), option.SubmeshSizeMeters.Value);
        }
    }

    internal static void ValidateWallAutoMeshOption(WallAutoMeshOption option)
    {
        ArgumentNullException.ThrowIfNull(option);
        RequireIdentifier(nameof(option.UniqueName), option.UniqueName);
        if (string.IsNullOrWhiteSpace(option.MeshOption))
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "Wall auto-mesh MeshOption must not be empty.");
        }

        if (option.Nv.HasValue && option.Nv.Value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Wall auto-mesh Nv must be positive, got {option.Nv.Value}.");
        }

        if (option.Nh.HasValue && option.Nh.Value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Wall auto-mesh Nh must be positive, got {option.Nh.Value}.");
        }
    }

    internal static void ValidateGlobalFloorAutoMeshSettings(GlobalFloorAutoMeshSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.MeshOption))
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, "Global floor auto-mesh MeshOption must not be empty.");
        }

        RequirePositiveFinite(nameof(settings.MaxMeshSizeMeters), settings.MaxMeshSizeMeters);
    }

    internal static AreaStiffnessModifiers MapAreaStiffnessModifiers(double[]? values)
    {
        if (values is null || values.Length != 10)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Expected 10 area stiffness modifiers [f11, f22, f12, m11, m22, m12, v13, v23, Mass, Weight], got {values?.Length ?? 0}.");
        }

        for (var i = 0; i < 10; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Area stiffness modifier at index {i} is non-finite ({values[i]}).");
            }
        }

        return new AreaStiffnessModifiers(
            values[0],
            values[1],
            values[2],
            values[3],
            values[4],
            values[5],
            values[6],
            values[7],
            values[8],
            values[9]);
    }

    // =========================================================================
    // Testable Internal Static Helpers: Opening Polygon Geometry Validation
    // =========================================================================

    internal static (IReadOnlyList<Point3D> Vertices, PolygonGeometryValidation Validation) NormalizeOpeningPolygon(
        IReadOnlyList<Point3D>? vertices,
        bool enforceCounterClockwise = true)
    {
        var validation = ValidateOpeningPolygon(vertices);
        if (!validation.IsValid)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Invalid opening polygon: {validation.FailureReason}");
        }

        if (enforceCounterClockwise && !validation.IsCounterClockwise)
        {
            var reversed = vertices!.Reverse().ToArray();
            var revalidated = ValidateOpeningPolygon(reversed);
            return (reversed, revalidated);
        }

        return (vertices!.ToArray(), validation);
    }

    internal static PolygonGeometryValidation ValidateOpeningPolygon(IReadOnlyList<Point3D>? vertices)
    {
        if (vertices is null || vertices.Count < 3)
        {
            return new PolygonGeometryValidation(false, 0, false, false, "An opening polygon must have at least 3 vertices.");
        }

        var n = vertices.Count;
        for (var i = 0; i < n; i++)
        {
            var p = vertices[i];
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
            {
                return new PolygonGeometryValidation(false, 0, false, false, $"Vertex {i} contains a non-finite coordinate.");
            }
        }

        for (var i = 0; i < n; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % n];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var dz = b.Z - a.Z;
            if (Math.Sqrt(dx * dx + dy * dy + dz * dz) <= PolygonDuplicateVertexToleranceMeters)
            {
                return new PolygonGeometryValidation(false, 0, false, false, $"Consecutive vertices {i} and {(i + 1) % n} are coincident.");
            }
        }

        // Newell's method for 3D polygon normal.
        double nx = 0, ny = 0, nz = 0;
        double cx = 0, cy = 0, cz = 0;
        for (var i = 0; i < n; i++)
        {
            var curr = vertices[i];
            var next = vertices[(i + 1) % n];
            nx += (curr.Y - next.Y) * (curr.Z + next.Z);
            ny += (curr.Z - next.Z) * (curr.X + next.X);
            nz += (curr.X - next.X) * (curr.Y + next.Y);
            cx += curr.X;
            cy += curr.Y;
            cz += curr.Z;
        }

        cx /= n;
        cy /= n;
        cz /= n;

        var normLen = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (normLen <= 1e-12)
        {
            // Fallback for symmetric self-intersecting polygons (e.g. a symmetric bowtie whose
            // opposite-winding lobes cancel Newell's normal to zero): find first non-collinear triplet.
            var p0 = vertices[0];
            for (var i = 1; i < n - 1 && normLen <= 1e-12; i++)
            {
                var ax = vertices[i].X - p0.X;
                var ay = vertices[i].Y - p0.Y;
                var az = vertices[i].Z - p0.Z;
                for (var j = i + 1; j < n && normLen <= 1e-12; j++)
                {
                    var bx = vertices[j].X - p0.X;
                    var by = vertices[j].Y - p0.Y;
                    var bz = vertices[j].Z - p0.Z;
                    var tx = ay * bz - az * by;
                    var ty = az * bx - ax * bz;
                    var tz = ax * by - ay * bx;
                    var tLen = Math.Sqrt(tx * tx + ty * ty + tz * tz);
                    if (tLen > 1e-12)
                    {
                        nx = tx;
                        ny = ty;
                        nz = tz;
                        normLen = tLen;
                    }
                }
            }

            if (normLen <= 1e-12)
            {
                return new PolygonGeometryValidation(false, 0, false, false, "Polygon vertices are collinear or degenerate (zero area).");
            }
        }

        nx /= normLen;
        ny /= normLen;
        nz /= normLen;

        // Planarity check
        for (var i = 0; i < n; i++)
        {
            var p = vertices[i];
            var dist = Math.Abs((p.X - cx) * nx + (p.Y - cy) * ny + (p.Z - cz) * nz);
            if (dist > PolygonPlanarityToleranceMeters)
            {
                return new PolygonGeometryValidation(
                    false,
                    0,
                    false,
                    false,
                    $"Vertex {i} deviates from the polygon plane by {dist:G4} m (tolerance {PolygonPlanarityToleranceMeters:G2} m).");
            }
        }

        // Canonical reference normal in positive dominant hemisphere so CCW is unambiguous
        // for horizontal slabs (+Z), X-facing walls (+X), and Y-facing walls (+Y).
        double rnx = nx, rny = ny, rnz = nz;
        var absX = Math.Abs(nx);
        var absY = Math.Abs(ny);
        var absZ = Math.Abs(nz);
        if (absZ >= absX && absZ >= absY)
        {
            if (rnz < 0) { rnx = -rnx; rny = -rny; rnz = -rnz; }
        }
        else if (absY >= absX)
        {
            if (rny < 0) { rnx = -rnx; rny = -rny; rnz = -rnz; }
        }
        else
        {
            if (rnx < 0) { rnx = -rnx; rny = -rny; rnz = -rnz; }
        }

        // Orthonormal right-handed basis (u, v) with u x v = refN
        double hx = Math.Abs(rnx) < 0.9 ? 1.0 : 0.0;
        double hy = Math.Abs(rnx) < 0.9 ? 0.0 : 1.0;
        double hz = 0.0;

        // u = normalize(helper x refN)
        var ux = hy * rnz - hz * rny;
        var uy = hz * rnx - hx * rnz;
        var uz = hx * rny - hy * rnx;
        var uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
        ux /= uLen;
        uy /= uLen;
        uz /= uLen;

        // v = refN x u
        var vx = rny * uz - rnz * uy;
        var vy = rnz * ux - rnx * uz;
        var vz = rnx * uy - rny * ux;

        var projected = new (double X, double Y)[n];
        for (var i = 0; i < n; i++)
        {
            var dx = vertices[i].X - cx;
            var dy = vertices[i].Y - cy;
            var dz = vertices[i].Z - cz;
            projected[i] = (dx * ux + dy * uy + dz * uz, dx * vx + dy * vy + dz * vz);
        }

        var signedArea2 = 0d;
        for (var i = 0; i < n; i++)
        {
            var a = projected[i];
            var b = projected[(i + 1) % n];
            signedArea2 += a.X * b.Y - b.X * a.Y;
        }

        var signedArea = 0.5 * signedArea2;
        var absArea = Math.Abs(signedArea);

        // Self-intersection check across all non-adjacent edge pairs (run before min-area check
        // so symmetric zero-net-area bowties report self-intersection accurately).
        for (var i = 0; i < n; i++)
        {
            var a1 = projected[i];
            var a2 = projected[(i + 1) % n];
            for (var j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                {
                    continue; // Adjacent wrap-around edge
                }

                var b1 = projected[j];
                var b2 = projected[(j + 1) % n];
                if (SegmentsIntersect2D(a1, a2, b1, b2))
                {
                    return new PolygonGeometryValidation(
                        false,
                        absArea,
                        signedArea > 0,
                        true,
                        $"Polygon edges ({i}->{(i + 1) % n}) and ({j}->{(j + 1) % n}) self-intersect.");
                }
            }
        }

        if (absArea <= PolygonMinAreaSquareMeters)
        {
            return new PolygonGeometryValidation(
                false,
                absArea,
                signedArea > 0,
                true,
                $"Polygon area ({absArea:G4} m2) is below minimum threshold ({PolygonMinAreaSquareMeters:G2} m2).");
        }

        return new PolygonGeometryValidation(true, absArea, signedArea > 0, true, null);
    }

    private static bool SegmentsIntersect2D(
        (double X, double Y) a1,
        (double X, double Y) a2,
        (double X, double Y) b1,
        (double X, double Y) b2)
    {
        var o1 = Cross2D(a1, a2, b1);
        var o2 = Cross2D(a1, a2, b2);
        var o3 = Cross2D(b1, b2, a1);
        var o4 = Cross2D(b1, b2, a2);

        if (((o1 > SegmentIntersectionEpsilon && o2 < -SegmentIntersectionEpsilon)
             || (o1 < -SegmentIntersectionEpsilon && o2 > SegmentIntersectionEpsilon))
            && ((o3 > SegmentIntersectionEpsilon && o4 < -SegmentIntersectionEpsilon)
                || (o3 < -SegmentIntersectionEpsilon && o4 > SegmentIntersectionEpsilon)))
        {
            return true;
        }

        if (Math.Abs(o1) <= SegmentIntersectionEpsilon && OnSegment2D(a1, b1, a2)) return true;
        if (Math.Abs(o2) <= SegmentIntersectionEpsilon && OnSegment2D(a1, b2, a2)) return true;
        if (Math.Abs(o3) <= SegmentIntersectionEpsilon && OnSegment2D(b1, a1, b2)) return true;
        if (Math.Abs(o4) <= SegmentIntersectionEpsilon && OnSegment2D(b1, a2, b2)) return true;

        return false;
    }

    private static double Cross2D((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
        (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool OnSegment2D((double X, double Y) a, (double X, double Y) p, (double X, double Y) b) =>
        p.X <= Math.Max(a.X, b.X) + SegmentIntersectionEpsilon
        && p.X >= Math.Min(a.X, b.X) - SegmentIntersectionEpsilon
        && p.Y <= Math.Max(a.Y, b.Y) + SegmentIntersectionEpsilon
        && p.Y >= Math.Min(a.Y, b.Y) - SegmentIntersectionEpsilon;

    // =========================================================================
    // Testable Internal Static Helpers: DatabaseTables Parsing & Building
    // =========================================================================

    internal static Dictionary<string, AreaSpringNonlinearOption> ParseAreaSpringNonlinearOptionsFromTable(
        string[] fields,
        int numberRecords,
        string[] tableData)
    {
        var result = new Dictionary<string, AreaSpringNonlinearOption>(StringComparer.Ordinal);
        if (numberRecords <= 0 || fields.Length == 0)
        {
            return result;
        }

        ValidateTableGrid(AreaSpringTableKey, fields, numberRecords, tableData);
        var nameCol = FindColumnIndex(fields, "Name");
        var nonlinCol = FindColumnIndex(fields, "NonlinOpt3");
        if (nameCol < 0 || nonlinCol < 0)
        {
            return result;
        }

        var cols = fields.Length;
        for (var r = 0; r < numberRecords; r++)
        {
            var rowOffset = r * cols;
            var name = tableData[rowOffset + nameCol]?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            result[name] = ParseAreaSpringNonlinearOptionToken(tableData[rowOffset + nonlinCol]);
        }

        return result;
    }

    internal static AreaSpringNonlinearOption ParseAreaSpringNonlinearOptionToken(string? token)
    {
        var normalized = token?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(normalized) || string.Equals(normalized, "None", StringComparison.OrdinalIgnoreCase) || normalized == "0")
        {
            return AreaSpringNonlinearOption.None;
        }

        if (string.Equals(normalized, "Compression Only", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "CompressionOnly", StringComparison.OrdinalIgnoreCase)
            || normalized == "1")
        {
            return AreaSpringNonlinearOption.CompressionOnly;
        }

        if (string.Equals(normalized, "Tension Only", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalized, "TensionOnly", StringComparison.OrdinalIgnoreCase)
            || normalized == "2")
        {
            return AreaSpringNonlinearOption.TensionOnly;
        }

        throw new EtabsMcpException(
            ErrorCode.ApiCallFailed,
            $"Unrecognized NonlinOpt3 value '{normalized}' in '{AreaSpringTableKey}'.");
    }

    internal static Dictionary<string, string> ParsePointSpringNonlinearOptionsFromTable(
        string[] fields,
        int numberRecords,
        string[] tableData)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (numberRecords <= 0 || fields.Length == 0)
        {
            return result;
        }

        ValidateTableGrid(PointSpringTableKey, fields, numberRecords, tableData);
        var nameCol = FindColumnIndex(fields, "Name");
        var nonlinCol = FindColumnIndex(fields, "NonlinOpt");
        if (nameCol < 0 || nonlinCol < 0)
        {
            return result;
        }

        var cols = fields.Length;
        for (var r = 0; r < numberRecords; r++)
        {
            var rowOffset = r * cols;
            var name = tableData[rowOffset + nameCol]?.Trim();
            var nonlin = tableData[rowOffset + nonlinCol]?.Trim();
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(nonlin))
            {
                result[name] = nonlin;
            }
        }

        return result;
    }

    internal static List<FloorAutoMeshOption> ParseFloorAutoMeshTable(
        string[] fields,
        int numberRecords,
        string[] tableData,
        eLength lengthUnit)
    {
        if (numberRecords <= 0 || fields.Length == 0)
        {
            return [];
        }

        ValidateTableGrid(FloorAutoMeshTableKey, fields, numberRecords, tableData);
        var cols = fields.Length;
        var colUnique = RequireColumnIndex(FloorAutoMeshTableKey, fields, "UniqueName");
        var colMeshOpt = RequireColumnIndex(FloorAutoMeshTableKey, fields, "MeshOption");
        var colStory = FindColumnIndex(fields, "Story");
        var colLabel = FindColumnIndex(fields, "Label");
        var colN1 = FindColumnIndex(fields, "N1");
        var colN2 = FindColumnIndex(fields, "N2");
        var colAtBeams = FindColumnIndex(fields, "AtBeams");
        var colAtWalls = FindColumnIndex(fields, "AtWalls");
        var colAtGrids = FindColumnIndex(fields, "AtGrids");
        var colSubmesh = FindColumnIndex(fields, "Submesh");
        var colSubmeshSize = FindColumnIndex(fields, "SubmeshSize");
        var colRestraints = FindColumnIndex(fields, "Restraints");

        var rows = new List<FloorAutoMeshOption>(numberRecords);
        for (var r = 0; r < numberRecords; r++)
        {
            var offset = r * cols;
            var uniqueName = ModelTextSanitizer.PreserveIdentifier(tableData[offset + colUnique]);
            var meshOption = ModelTextSanitizer.Sanitize(tableData[offset + colMeshOpt]);
            var submeshSizeModel = ParseOptionalDouble(colSubmeshSize >= 0 ? tableData[offset + colSubmeshSize] : null);

            rows.Add(new FloorAutoMeshOption(
                uniqueName,
                meshOption,
                ParseOptionalInt(colN1 >= 0 ? tableData[offset + colN1] : null),
                ParseOptionalInt(colN2 >= 0 ? tableData[offset + colN2] : null),
                ParseOptionalYesNo(colAtBeams >= 0 ? tableData[offset + colAtBeams] : null),
                ParseOptionalYesNo(colAtWalls >= 0 ? tableData[offset + colAtWalls] : null),
                ParseOptionalYesNo(colAtGrids >= 0 ? tableData[offset + colAtGrids] : null),
                ParseOptionalYesNo(colSubmesh >= 0 ? tableData[offset + colSubmesh] : null),
                submeshSizeModel.HasValue ? CanonicalLength(submeshSizeModel.Value, lengthUnit).Value : null,
                ParseOptionalYesNo(colRestraints >= 0 ? tableData[offset + colRestraints] : null),
                colStory >= 0 ? Optional(tableData[offset + colStory]) : null,
                colLabel >= 0 ? Optional(tableData[offset + colLabel]) : null));
        }

        return rows;
    }

    internal static (int NumberRecords, string[] TableData) BuildFloorAutoMeshTableUpdate(
        string[] fields,
        int existingRecords,
        string[] existingData,
        IReadOnlyList<FloorAutoMeshOption> updates,
        eLength lengthUnit)
    {
        if (fields.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Table '{FloorAutoMeshTableKey}' has no fields.");
        }

        if (existingRecords > 0)
        {
            ValidateTableGrid(FloorAutoMeshTableKey, fields, existingRecords, existingData);
        }

        var cols = fields.Length;
        var colUnique = RequireColumnIndex(FloorAutoMeshTableKey, fields, "UniqueName");
        var colMeshOpt = RequireColumnIndex(FloorAutoMeshTableKey, fields, "MeshOption");
        var colN1 = FindColumnIndex(fields, "N1");
        var colN2 = FindColumnIndex(fields, "N2");
        var colAtBeams = FindColumnIndex(fields, "AtBeams");
        var colAtWalls = FindColumnIndex(fields, "AtWalls");
        var colAtGrids = FindColumnIndex(fields, "AtGrids");
        var colSubmesh = FindColumnIndex(fields, "Submesh");
        var colSubmeshSize = FindColumnIndex(fields, "SubmeshSize");
        var colRestraints = FindColumnIndex(fields, "Restraints");

        var rows = new List<string[]>(existingRecords + updates.Count);
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var r = 0; r < existingRecords; r++)
        {
            var row = new string[cols];
            Array.Copy(existingData, r * cols, row, 0, cols);
            var key = row[colUnique]?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                indexByName[key] = rows.Count;
            }
            rows.Add(row);
        }

        foreach (var update in updates)
        {
            ValidateFloorAutoMeshOption(update);
            string[] row;
            if (indexByName.TryGetValue(update.UniqueName, out var existingIdx))
            {
                row = rows[existingIdx];
            }
            else
            {
                row = Enumerable.Repeat(string.Empty, cols).ToArray();
                indexByName[update.UniqueName] = rows.Count;
                rows.Add(row);
            }

            row[colUnique] = update.UniqueName;
            row[colMeshOpt] = update.MeshOption;
            if (colN1 >= 0 && update.N1.HasValue) row[colN1] = update.N1.Value.ToString(CultureInfo.InvariantCulture);
            if (colN2 >= 0 && update.N2.HasValue) row[colN2] = update.N2.Value.ToString(CultureInfo.InvariantCulture);
            if (colAtBeams >= 0 && update.AtBeams.HasValue) row[colAtBeams] = FormatYesNo(update.AtBeams.Value);
            if (colAtWalls >= 0 && update.AtWalls.HasValue) row[colAtWalls] = FormatYesNo(update.AtWalls.Value);
            if (colAtGrids >= 0 && update.AtGrids.HasValue) row[colAtGrids] = FormatYesNo(update.AtGrids.Value);
            if (colSubmesh >= 0 && update.Submesh.HasValue) row[colSubmesh] = FormatYesNo(update.Submesh.Value);
            if (colSubmeshSize >= 0 && update.SubmeshSizeMeters.HasValue)
            {
                row[colSubmeshSize] = FromCanonicalLength(update.SubmeshSizeMeters.Value, lengthUnit)
                    .ToString("G17", CultureInfo.InvariantCulture);
            }
            if (colRestraints >= 0)
            {
                if (update.Restraints.HasValue)
                {
                    row[colRestraints] = FormatYesNo(update.Restraints.Value);
                }
                else if (string.IsNullOrWhiteSpace(row[colRestraints]))
                {
                    // ETABS 22.7 rejects an empty Restraints cell with ApplyEditedTables error=1.
                    row[colRestraints] = "No";
                }
            }
        }

        return FlattenRows(rows, cols);
    }

    internal static List<WallAutoMeshOption> ParseWallAutoMeshTable(
        string[] fields,
        int numberRecords,
        string[] tableData)
    {
        if (numberRecords <= 0 || fields.Length == 0)
        {
            return [];
        }

        ValidateTableGrid(WallAutoMeshTableKey, fields, numberRecords, tableData);
        var cols = fields.Length;
        var colUnique = RequireColumnIndex(WallAutoMeshTableKey, fields, "UniqueName");
        var colMeshOpt = RequireColumnIndex(WallAutoMeshTableKey, fields, "MeshOption");
        var colStory = FindColumnIndex(fields, "Story");
        var colLabel = FindColumnIndex(fields, "Label");
        var colNv = FindColumnIndex(fields, "Nv");
        var colNh = FindColumnIndex(fields, "Nh");
        var colRestraints = FindColumnIndex(fields, "Restraints");

        var rows = new List<WallAutoMeshOption>(numberRecords);
        for (var r = 0; r < numberRecords; r++)
        {
            var offset = r * cols;
            rows.Add(new WallAutoMeshOption(
                ModelTextSanitizer.PreserveIdentifier(tableData[offset + colUnique]),
                ModelTextSanitizer.Sanitize(tableData[offset + colMeshOpt]),
                ParseOptionalInt(colNv >= 0 ? tableData[offset + colNv] : null),
                ParseOptionalInt(colNh >= 0 ? tableData[offset + colNh] : null),
                ParseOptionalYesNo(colRestraints >= 0 ? tableData[offset + colRestraints] : null),
                colStory >= 0 ? Optional(tableData[offset + colStory]) : null,
                colLabel >= 0 ? Optional(tableData[offset + colLabel]) : null));
        }

        return rows;
    }

    internal static (int NumberRecords, string[] TableData) BuildWallAutoMeshTableUpdate(
        string[] fields,
        int existingRecords,
        string[] existingData,
        IReadOnlyList<WallAutoMeshOption> updates)
    {
        if (fields.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Table '{WallAutoMeshTableKey}' has no fields.");
        }

        if (existingRecords > 0)
        {
            ValidateTableGrid(WallAutoMeshTableKey, fields, existingRecords, existingData);
        }

        var cols = fields.Length;
        var colUnique = RequireColumnIndex(WallAutoMeshTableKey, fields, "UniqueName");
        var colMeshOpt = RequireColumnIndex(WallAutoMeshTableKey, fields, "MeshOption");
        var colNv = FindColumnIndex(fields, "Nv");
        var colNh = FindColumnIndex(fields, "Nh");
        var colRestraints = FindColumnIndex(fields, "Restraints");

        var rows = new List<string[]>(existingRecords + updates.Count);
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var r = 0; r < existingRecords; r++)
        {
            var row = new string[cols];
            Array.Copy(existingData, r * cols, row, 0, cols);
            var key = row[colUnique]?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(key))
            {
                indexByName[key] = rows.Count;
            }
            rows.Add(row);
        }

        foreach (var update in updates)
        {
            ValidateWallAutoMeshOption(update);
            string[] row;
            if (indexByName.TryGetValue(update.UniqueName, out var existingIdx))
            {
                row = rows[existingIdx];
            }
            else
            {
                row = Enumerable.Repeat(string.Empty, cols).ToArray();
                indexByName[update.UniqueName] = rows.Count;
                rows.Add(row);
            }

            row[colUnique] = update.UniqueName;
            row[colMeshOpt] = update.MeshOption;
            if (colNv >= 0 && update.Nv.HasValue) row[colNv] = update.Nv.Value.ToString(CultureInfo.InvariantCulture);
            if (colNh >= 0 && update.Nh.HasValue) row[colNh] = update.Nh.Value.ToString(CultureInfo.InvariantCulture);
            if (colRestraints >= 0)
            {
                if (update.Restraints.HasValue)
                {
                    row[colRestraints] = FormatYesNo(update.Restraints.Value);
                }
                else if (string.IsNullOrWhiteSpace(row[colRestraints]))
                {
                    // ETABS 22.7 rejects an empty Restraints cell with ApplyEditedTables error=1; walls default to Yes.
                    row[colRestraints] = "Yes";
                }
            }
        }

        return FlattenRows(rows, cols);
    }

    internal static GlobalFloorAutoMeshSettings ParseGlobalFloorAutoMeshTable(
        string[] fields,
        int numberRecords,
        string[] tableData,
        eLength lengthUnit)
    {
        if (numberRecords <= 0 || fields.Length == 0)
        {
            throw new EtabsMcpException(
                ErrorCode.NoResults,
                $"Database table '{GlobalFloorAutoMeshTableKey}' returned no records.");
        }

        ValidateTableGrid(GlobalFloorAutoMeshTableKey, fields, numberRecords, tableData);
        var colMeshOpt = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "MeshOpt");
        var colLocalized = FindColumnIndex(fields, "Localized");
        var colMergeJoints = FindColumnIndex(fields, "MergeJoints");
        var colMaxMeshSize = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "MaxMeshSize");

        var meshOpt = ModelTextSanitizer.Sanitize(tableData[colMeshOpt]);
        var localized = colLocalized >= 0 && !string.IsNullOrWhiteSpace(tableData[colLocalized])
            ? ParseOptionalYesNo(tableData[colLocalized])
                ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Invalid Localized flag '{tableData[colLocalized]}' in '{GlobalFloorAutoMeshTableKey}'.")
            : false;
        var mergeJoints = colMergeJoints >= 0 && !string.IsNullOrWhiteSpace(tableData[colMergeJoints])
            ? ParseOptionalYesNo(tableData[colMergeJoints])
                ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Invalid MergeJoints flag '{tableData[colMergeJoints]}' in '{GlobalFloorAutoMeshTableKey}'.")
            : false;
        var maxMeshSizeModel = ParseOptionalDouble(tableData[colMaxMeshSize])
            ?? throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Invalid MaxMeshSize value '{tableData[colMaxMeshSize]}' in '{GlobalFloorAutoMeshTableKey}'.");

        return new GlobalFloorAutoMeshSettings(
            meshOpt,
            localized,
            mergeJoints,
            CanonicalLength(maxMeshSizeModel, lengthUnit).Value);
    }

    internal static (int NumberRecords, string[] TableData) BuildGlobalFloorAutoMeshTableUpdate(
        string[] fields,
        int existingRecords,
        string[] existingData,
        GlobalFloorAutoMeshSettings settings,
        eLength lengthUnit)
    {
        ValidateGlobalFloorAutoMeshSettings(settings);
        if (fields.Length == 0)
        {
            throw new EtabsMcpException(ErrorCode.ApiCallFailed, $"Table '{GlobalFloorAutoMeshTableKey}' has no fields.");
        }

        if (existingRecords > 0)
        {
            ValidateTableGrid(GlobalFloorAutoMeshTableKey, fields, existingRecords, existingData);
        }

        var cols = fields.Length;
        var colMeshOpt = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "MeshOpt");
        var colLocalized = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "Localized");
        var colMergeJoints = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "MergeJoints");
        var colMaxMeshSize = RequireColumnIndex(GlobalFloorAutoMeshTableKey, fields, "MaxMeshSize");

        var row = existingRecords > 0
            ? existingData.Take(cols).ToArray()
            : Enumerable.Repeat(string.Empty, cols).ToArray();

        row[colMeshOpt] = settings.MeshOption;
        row[colLocalized] = FormatYesNo(settings.Localized);
        row[colMergeJoints] = FormatYesNo(settings.MergeJoints);
        row[colMaxMeshSize] = FromCanonicalLength(settings.MaxMeshSizeMeters, lengthUnit)
            .ToString("G17", CultureInfo.InvariantCulture);

        return (1, row);
    }

    internal static bool AreAutoMeshOptionsEquivalent(string? actual, string? requested)
    {
        var a = (actual ?? string.Empty).Trim();
        var r = (requested ?? string.Empty).Trim();
        if (string.Equals(a, r, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(CanonicalizeAutoMeshOption(a), CanonicalizeAutoMeshOption(r), StringComparison.OrdinalIgnoreCase);
    }

    private static string CanonicalizeAutoMeshOption(string meshOption)
    {
        if (meshOption.StartsWith("Auto Cookie Cut", StringComparison.OrdinalIgnoreCase))
        {
            return "Auto Cookie Cut";
        }

        if (meshOption.Equals("Mesh Object into this Number of Objects", StringComparison.OrdinalIgnoreCase)
            || meshOption.Equals("Mesh N1 x N2", StringComparison.OrdinalIgnoreCase)
            || meshOption.Equals("Mesh Nv x Nh", StringComparison.OrdinalIgnoreCase))
        {
            return "Mesh N1 x N2";
        }

        if (meshOption.Equals("No Auto Meshing", StringComparison.OrdinalIgnoreCase)
            || meshOption.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "No Auto Meshing";
        }

        return meshOption;
    }

    internal static void ValidateDatabaseTableApplyResult(
        string tableKey,
        int applyReturnCode,
        DatabaseTableApplyResult result)
    {
        if (applyReturnCode != 0 || result.NumFatalErrors > 0 || result.NumErrorMessages > 0)
        {
            var logSnippet = string.IsNullOrWhiteSpace(result.ImportLog)
                ? "<empty import log>"
                : ModelTextSanitizer.SanitizeDisplayText(result.ImportLog);
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"DatabaseTables.ApplyEditedTables failed for '{tableKey}' (rc={applyReturnCode}, fatal={result.NumFatalErrors}, errors={result.NumErrorMessages}, warnings={result.NumWarningMessages}): {logSnippet}");
        }
    }

    // =========================================================================
    // Low-Level Utility Helpers
    // =========================================================================

    private static string RequireIdentifier(string parameterName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidIdentifier, $"Parameter '{parameterName}' must not be null or whitespace.");
        }

        return value.Trim();
    }

    private static void RequireFinite(string parameterName, double value)
    {
        if (!double.IsFinite(value))
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Parameter '{parameterName}' must be finite, got {value}.");
        }
    }

    private static void RequireNonNegativeFinite(string parameterName, double value)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Parameter '{parameterName}' must be finite and >= 0, got {value}.");
        }
    }

    private static void RequirePositiveFinite(string parameterName, double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new EtabsMcpException(ErrorCode.ChangeSetInvalid, $"Parameter '{parameterName}' must be finite and > 0, got {value}.");
        }
    }

    private static void ValidateTableGrid(string tableKey, string[] fields, int numberRecords, string[] tableData)
    {
        var expected = checked(numberRecords * fields.Length);
        if (tableData is null || tableData.Length < expected)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' returned malformed data: expected at least {expected} cells ({numberRecords} x {fields.Length}), got {tableData?.Length ?? 0}.");
        }
    }

    private static int FindColumnIndex(string[] fields, string columnName)
    {
        for (var i = 0; i < fields.Length; i++)
        {
            if (string.Equals(fields[i]?.Trim(), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static int RequireColumnIndex(string tableKey, string[] fields, string columnName)
    {
        var idx = FindColumnIndex(fields, columnName);
        if (idx < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Database table '{tableKey}' is missing required column '{columnName}'.");
        }

        return idx;
    }

    private static int? ParseOptionalInt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static double? ParseOptionalDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(raw.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private static bool? ParseOptionalYesNo(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var token = raw.Trim();
        if (string.Equals(token, "Yes", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "True", StringComparison.OrdinalIgnoreCase)
            || token == "1")
        {
            return true;
        }

        if (string.Equals(token, "No", StringComparison.OrdinalIgnoreCase)
            || string.Equals(token, "False", StringComparison.OrdinalIgnoreCase)
            || token == "0")
        {
            return false;
        }

        return null;
    }

    private static string FormatYesNo(bool value) => value ? "Yes" : "No";

    private static (int NumberRecords, string[] TableData) FlattenRows(List<string[]> rows, int cols)
    {
        var flat = new string[rows.Count * cols];
        for (var r = 0; r < rows.Count; r++)
        {
            Array.Copy(rows[r], 0, flat, r * cols, cols);
        }

        return (rows.Count, flat);
    }
}
