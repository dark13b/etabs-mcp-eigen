using System.Globalization;
using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Gateway;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Threading;

namespace EtabsMcp.UnitTests;

public sealed class BulkGeometryReaderTests
{
    [Theory]
    [InlineData(EngineeringUnit.Meter)]
    [InlineData(EngineeringUnit.Millimeter)]
    [InlineData(EngineeringUnit.Inch)]
    [InlineData(EngineeringUnit.Foot)]
    public void ReadPoints_AllFourStrategies_ProduceIdenticalCanonicalResultsAcrossUnits(EngineeringUnit unit)
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(unit, withAutoSelect: false);

        var targeted = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Targeted);
        var bulkNative = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.BulkNative);
        var dbTables = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.DatabaseTables);
        var hybrid = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Hybrid);

        Assert.Equal(targeted, bulkNative);
        Assert.Equal(targeted, dbTables);
        Assert.Equal(targeted, hybrid);
        Assert.Equal(4, hybrid.Count);
        Assert.All(hybrid, p => Assert.Equal(EngineeringUnit.Meter, p.X.Unit));
    }

    [Fact]
    public void ReadFrames_WithoutAutoSelect_AllFourStrategiesMatchExactly()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        var targeted = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Targeted);
        var bulkNative = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.BulkNative);
        var dbTables = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.DatabaseTables);
        var hybrid = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid);

        Assert.Equal(targeted, bulkNative);
        Assert.Equal(targeted, dbTables);
        Assert.Equal(targeted, hybrid);
        Assert.Equal(3, hybrid.Count);
        Assert.All(hybrid, f => Assert.Null(f.AutoSelectSection));
    }

    [Fact]
    public void ReadFrames_WithAutoSelect_BulkNativeFailsClosed_HybridAndDbTablesMatchTargeted()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: true);

        var targeted = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Targeted);
        var dbTables = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.DatabaseTables);
        var hybridWithTable = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid);

        Assert.Equal(targeted, dbTables);
        Assert.Equal(targeted, hybridWithTable);
        Assert.Contains(hybridWithTable, f => f.AutoSelectSection == "AUTO-COL");

        // Pure BulkNative must fail closed when AutoSelect sections exist in the model.
        var ex = Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.BulkNative));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
        Assert.Contains("Auto Select List", ex.Message, StringComparison.Ordinal);

        // Hybrid without DB table must fall back to targeted FrameObj.GetSection and still match 100%.
        source.DisableDatabaseTables = true;
        var hybridWithoutTable = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid);
        Assert.Equal(targeted, hybridWithoutTable);

        // Hybrid when DB table omits AutoSelectList column must NOT silently substitute null; must fall back to GetSection.
        source.DisableDatabaseTables = false;
        source.OverrideTable = new DatabaseTableData(
            0, 1, ["UniqueName", "SectionProperty"], 3, ["F1", "W14X90", "F2", "W14X90", "B 1-2", "W18X50"]);
        var hybridWithoutAutoCol = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid);
        Assert.Equal(targeted, hybridWithoutAutoCol);
    }

    [Fact]
    public void ReadAreas_MultiVertexPolygons_HybridAndDbTablesMatchTargeted_BulkNativeFailsClosed()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        var targeted = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Targeted);
        var dbTables = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.DatabaseTables);
        var hybridWithTable = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid);

        AssertAreasEqual(targeted, dbTables);
        AssertAreasEqual(targeted, hybridWithTable);
        Assert.Equal(2, hybridWithTable.Count);
        Assert.Equal(["P1", "P2", "P3"], hybridWithTable[0].PointNames);
        Assert.Equal(["P1", "P2", "P3", "P4"], hybridWithTable[1].PointNames);

        // Pure BulkNative fails closed because ETABS 22.7 has no native bulk API for AreaObj.GetProperty.
        var ex = Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.BulkNative));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);

        // Hybrid with partial DB table supplements ONLY the missing area via AreaObj.GetProperty.
        source.OmitAreaFromPropertyTable = "A2";
        source.ResetCalls();
        var hybridPartial = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid);
        AssertAreasEqual(targeted, hybridPartial);
        Assert.Equal(1, source.Calls.Count(c => c == "AreaObj.GetProperty:A2"));
        Assert.Equal(0, source.Calls.Count(c => c == "AreaObj.GetProperty:A1"));
    }

    [Fact]
    public void ReadRestraints_HybridAndDbTablesMatchTargeted_BulkNativeFailsClosed()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        var targeted = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.Targeted);
        var dbTables = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.DatabaseTables);
        var hybridWithTable = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.Hybrid);

        Assert.Equal(targeted, dbTables);
        Assert.Equal(targeted, hybridWithTable);
        Assert.Equal(2, hybridWithTable.Count);

        var ex = Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.BulkNative));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);

        // Hybrid falls back cleanly to targeted GetRestraint when DB table is unavailable.
        source.DisableDatabaseTables = true;
        var hybridFallback = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.Hybrid);
        Assert.Equal(targeted, hybridFallback);
    }

    [Fact]
    public void LargeModel_1000Objects_HybridReducesNativeOapiCallsByOver99Percent()
    {
        const int count = 1000;
        var source = FakeNativeGeometrySource.CreateLargeModel(count);

        // Points: Targeted = N + 2 = 1002 calls vs Hybrid = 2 calls (99.80% reduction)
        source.ResetCalls();
        var ptsTargeted = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Targeted);
        var ptsTargetedCalls = source.Calls.Count;

        source.ResetCalls();
        var ptsHybrid = BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Hybrid);
        var ptsHybridCalls = source.Calls.Count;

        Assert.Equal(ptsTargeted, ptsHybrid);
        Assert.Equal(count + 2, ptsTargetedCalls);
        Assert.Equal(2, ptsHybridCalls);
        Assert.True(1.0 - (double)ptsHybridCalls / ptsTargetedCalls >= 0.99);

        // Frames: Targeted = 2N + 1 = 2001 calls vs Hybrid = 2 calls (99.90% reduction)
        source.ResetCalls();
        var frmTargeted = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Targeted);
        var frmTargetedCalls = source.Calls.Count;

        source.ResetCalls();
        var frmHybrid = BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid);
        var frmHybridCalls = source.Calls.Count;

        Assert.Equal(frmTargeted, frmHybrid);
        Assert.Equal(2 * count + 1, frmTargetedCalls);
        Assert.Equal(2, frmHybridCalls);
        Assert.True(1.0 - (double)frmHybridCalls / frmTargetedCalls >= 0.99);

        // Areas: Targeted = 3N + 1 = 3001 calls vs Hybrid = 3 calls (99.90% reduction)
        source.ResetCalls();
        var areaTargeted = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Targeted);
        var areaTargetedCalls = source.Calls.Count;

        source.ResetCalls();
        var areaHybrid = BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid);
        var areaHybridCalls = source.Calls.Count;

        AssertAreasEqual(areaTargeted, areaHybrid);
        Assert.Equal(3 * count + 1, areaTargetedCalls);
        Assert.Equal(3, areaHybridCalls);
        Assert.True(1.0 - (double)areaHybridCalls / areaTargetedCalls >= 0.99);

        // Restraints: Targeted = N + 1 = 1001 calls vs Hybrid = 1 call (99.90% reduction)
        source.ResetCalls();
        var restTargeted = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.Targeted);
        var restTargetedCalls = source.Calls.Count;

        source.ResetCalls();
        var restHybrid = BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.Hybrid);
        var restHybridCalls = source.Calls.Count;

        Assert.Equal(restTargeted, restHybrid);
        Assert.Equal(count + 1, restTargetedCalls);
        Assert.Equal(1, restHybridCalls);
        Assert.True(1.0 - (double)restHybridCalls / restTargetedCalls >= 0.99);
    }

    [Fact]
    public void EmptyModel_ReturnsEmptyAcrossAllStrategies()
    {
        var source = FakeNativeGeometrySource.CreateEmptyModel();

        foreach (var strategy in Enum.GetValues<EtabsReadStrategy>())
        {
            Assert.Empty(BulkGeometryReader.ReadPoints(source, strategy));
            Assert.Empty(BulkGeometryReader.ReadFrames(source, strategy));
            Assert.Empty(BulkGeometryReader.ReadAreas(source, strategy));
            if (strategy != EtabsReadStrategy.BulkNative)
            {
                Assert.Empty(BulkGeometryReader.ReadRestraints(source, strategy));
            }
        }
    }

    [Fact]
    public void FailClosed_BulkPoints_RejectsTruncatedDuplicateAndNonFiniteData()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        source.OverrideBulkPoints = new BulkPointsData(2, ["P1"], [0, 1], [0, 0], [0, 0]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Hybrid));

        source.OverrideBulkPoints = new BulkPointsData(2, ["P1", "P1"], [0, 1], [0, 0], [0, 0]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Hybrid));

        source.OverrideBulkPoints = new BulkPointsData(1, ["P1"], [double.NaN], [0], [0]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.Hybrid));
    }

    [Fact]
    public void FailClosed_BulkAreas_RejectsAmbiguousOrInvalidPointDelimiter()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        // Non-monotonic PointDelimiter
        source.OverrideBulkAreas = new BulkAreasData(
            2, ["A1", "A2"], 7, [4, 3], ["P1", "P2", "P3", "P4", "P5", "P6", "P7"], [], [], []);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid));

        // Unconsumed trailing boundary points
        source.OverrideBulkAreas = new BulkAreasData(
            1, ["A1"], 4, [2], ["P1", "P2", "P3", "P4"], [], [], []);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid));

        // Missing label mapping
        source.OverrideBulkAreas = null;
        source.OverrideAreaLabels = new BulkLabelNamesData(1, ["A1"], ["F1"], ["Story1"]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadAreas(source, EtabsReadStrategy.Hybrid));
    }

    [Fact]
    public void FailClosed_DatabaseTables_RejectsMalformedSchemaAndInvalidTokens()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: false);

        // Missing column
        source.OverrideTable = new DatabaseTableData(0, 1, ["UniqueName", "X", "Y"], 1, ["P1", "1.0", "2.0"]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.DatabaseTables));

        // Unaligned cell count
        source.OverrideTable = new DatabaseTableData(0, 1, ["UniqueName", "X", "Y", "Z"], 1, ["P1", "1.0", "2.0"]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadPoints(source, EtabsReadStrategy.DatabaseTables));

        // Invalid restraint boolean token
        source.OverrideTable = new DatabaseTableData(
            0, 1, ["UniqueName", "UX", "UY", "UZ", "RX", "RY", "RZ"], 1, ["P1", "Maybe", "No", "No", "No", "No", "No"]);
        Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadRestraints(source, EtabsReadStrategy.DatabaseTables));
    }

    [Fact]
    public void FailClosed_HybridFrames_RejectsSectionMismatchWithTargetedSupplement()
    {
        var source = FakeNativeGeometrySource.CreateSampleModel(EngineeringUnit.Meter, withAutoSelect: true);
        source.DisableDatabaseTables = true;
        source.ForceFrameSectionMismatch = true;

        var ex = Assert.Throws<EtabsMcpException>(() => BulkGeometryReader.ReadFrames(source, EtabsReadStrategy.Hybrid));
        Assert.Equal(ErrorCode.ApiCallFailed, ex.Code);
        Assert.Contains("section mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EtabsReadStrategyResolver_ParsesValidValuesAndRejectsInvalid()
    {
        Assert.Equal(EtabsReadStrategy.Targeted, EtabsReadStrategyResolver.Parse("Targeted"));
        Assert.Equal(EtabsReadStrategy.BulkNative, EtabsReadStrategyResolver.Parse("bulk_native"));
        Assert.Equal(EtabsReadStrategy.DatabaseTables, EtabsReadStrategyResolver.Parse("database-tables"));
        Assert.Equal(EtabsReadStrategy.Hybrid, EtabsReadStrategyResolver.Parse("HYBRID"));
        Assert.Throws<ArgumentOutOfRangeException>(() => EtabsReadStrategyResolver.Parse("invalid_mode"));
    }

    [Fact]
    public async Task EtabsOperationQueue_PropagatesTelemetryScopeToStaThreadForNativeOapiCounting()
    {
        await using var queue = new EtabsOperationQueue();
        using var scope = TelemetryContext.BeginScope("req-bulk-test");

        await queue.InvokeAsync(() =>
        {
            TelemetryContext.Current?.SetReadStrategy("hybrid");
            TelemetryContext.Current?.RecordNativeOapiCall();
            TelemetryContext.Current?.RecordNativeOapiCall();
            TelemetryContext.Current?.RecordNativeOapiCall();
            return 42;
        }, TimeSpan.FromSeconds(5));

        var snapshot = scope.CaptureSnapshot();
        Assert.Equal(1, snapshot.ComCallCount);        // 1 STA dispatch
        Assert.Equal(3, snapshot.NativeOapiCallCount); // 3 actual native OAPI invocations
        Assert.Equal("hybrid", snapshot.ReadStrategy);
    }

    [Fact]
    public async Task ModelInspectionService_DecouplesPointsFromRestraintsAndPreservesGuiFreshness()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\models\test.edb");

        var reader = new DecoupledSpyGeometryReader();
        using var service = new ModelInspectionService(reader, session, geometryReader: reader);

        var p1 = await service.GetPointsPageAsync(null, 50);
        var p2 = await service.GetPointsPageAsync(null, 50);
        var r1 = await service.GetRestraintsPageAsync(null, 50);

        Assert.Single(p1.Items);
        Assert.Single(p2.Items);
        Assert.Single(r1.Items);
        Assert.Equal(2, reader.ReadPointsCalls);     // Fresh read every call (GUI freshness preserved)
        Assert.Equal(1, reader.ReadRestraintsCalls); // Restraints never fetched during list_points
        Assert.Equal(0, reader.ReadCombinedCalls);   // Legacy coupled path not invoked
    }

    private static void AssertAreasEqual(IReadOnlyList<AreaInfo> expected, IReadOnlyList<AreaInfo> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Name, actual[i].Name);
            Assert.Equal(expected[i].PointNames, actual[i].PointNames);
            Assert.Equal(expected[i].Property, actual[i].Property);
            Assert.Equal(expected[i].Label, actual[i].Label);
            Assert.Equal(expected[i].Story, actual[i].Story);
        }
    }

    private sealed class DecoupledSpyGeometryReader : IEtabsModelReader, IEtabsGeometryReader
    {
        public int ReadPointsCalls { get; private set; }
        public int ReadRestraintsCalls { get; private set; }
        public int ReadCombinedCalls { get; private set; }

        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(
            CancellationToken cancellationToken = default)
        {
            ReadCombinedCalls++;
            throw new InvalidOperationException("Should use decoupled ReadPointsAsync / ReadRestraintsAsync.");
        }

        public Task<IReadOnlyList<PointInfo>> ReadPointsAsync(CancellationToken cancellationToken = default)
        {
            ReadPointsCalls++;
            IReadOnlyList<PointInfo> pts = [new PointInfo("P1", new(0, EngineeringUnit.Meter), new(0, EngineeringUnit.Meter), new(0, EngineeringUnit.Meter))];
            return Task.FromResult(pts);
        }

        public Task<IReadOnlyList<PointRestraintInfo>> ReadRestraintsAsync(CancellationToken cancellationToken = default)
        {
            ReadRestraintsCalls++;
            IReadOnlyList<PointRestraintInfo> restraints = [new PointRestraintInfo("P1", true, true, true, false, false, false)];
            return Task.FromResult(restraints);
        }

        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FrameInfo>>([]);
        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AreaInfo>>([]);
        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LinkInfo>>([]);
        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GridSystemInfo>>([]);
        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken cancellationToken = default) =>
            Task.FromResult<ObjectDetailsInfo?>(null);
        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(IReadOnlyCollection<string> objectTypes, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<(string ObjectType, string Name), string?>>(new Dictionary<(string ObjectType, string Name), string?>());
    }

    private sealed class FakeNativeGeometrySource : IEtabsNativeGeometrySource
    {
        private readonly EngineeringUnit unit;
        private readonly List<(string Name, double X, double Y, double Z, bool[] Restraint)> points = [];
        private readonly List<(string Name, string P1, string P2, string Section, string AutoSelect)> frames = [];
        private readonly List<(string Name, string[] Points, string Property, string Label, string Story)> areas = [];
        private readonly List<string> autoSelectSections = [];

        public List<string> Calls { get; } = [];
        public bool DisableDatabaseTables { get; set; }
        public string? OmitAreaFromPropertyTable { get; set; }
        public bool ForceFrameSectionMismatch { get; set; }
        public BulkPointsData? OverrideBulkPoints { get; set; }
        public BulkAreasData? OverrideBulkAreas { get; set; }
        public BulkLabelNamesData? OverrideAreaLabels { get; set; }
        public DatabaseTableData? OverrideTable { get; set; }

        private FakeNativeGeometrySource(EngineeringUnit unit) => this.unit = unit;

        public void ResetCalls() => Calls.Clear();

        public static FakeNativeGeometrySource CreateEmptyModel() => new(EngineeringUnit.Meter);

        public static FakeNativeGeometrySource CreateSampleModel(EngineeringUnit unit, bool withAutoSelect)
        {
            var src = new FakeNativeGeometrySource(unit);
            src.points.Add(("P1", 0.0, 0.0, 0.0, [true, true, true, true, true, true]));
            src.points.Add(("P2", 6.0, 0.0, 0.0, [true, true, true, false, false, false]));
            src.points.Add(("P3", 6.0, 4.0, 3.5, [false, false, false, false, false, false]));
            src.points.Add(("P4", 0.0, 4.0, 3.5, [false, false, false, false, false, false]));

            if (withAutoSelect)
            {
                src.autoSelectSections.Add("AUTO-COL");
            }

            src.frames.Add(("F1", "P1", "P4", "W14X90", withAutoSelect ? "AUTO-COL" : string.Empty));
            src.frames.Add(("F2", "P2", "P3", "W14X90", withAutoSelect ? "AUTO-COL" : string.Empty));
            src.frames.Add(("B 1-2", "P4", "P3", "W18X50", string.Empty));

            src.areas.Add(("A1", ["P1", "P2", "P3"], "SLAB200", "F1", "Story1"));
            src.areas.Add(("A2", ["P1", "P2", "P3", "P4"], "WALL300", "W1", "Story1"));
            return src;
        }

        public static FakeNativeGeometrySource CreateLargeModel(int count)
        {
            var src = new FakeNativeGeometrySource(EngineeringUnit.Meter);
            for (var i = 0; i < count; i++)
            {
                var pName = $"P{i + 1}";
                var restrained = i < 20;
                src.points.Add((pName, i * 1.5, (i % 10) * 2.0, (i / 100) * 3.0,
                    restrained ? [true, true, true, false, false, false] : [false, false, false, false, false, false]));
            }

            for (var i = 0; i < count; i++)
            {
                src.frames.Add(($"F{i + 1}", $"P{(i % count) + 1}", $"P{((i + 1) % count) + 1}", "C400X400", string.Empty));
            }

            for (var i = 0; i < count; i++)
            {
                src.areas.Add(($"A{i + 1}", ["P1", "P2", "P3", "P4"], "SLAB200", $"F{i + 1}", "Story1"));
            }

            return src;
        }

        public EngineeringUnit GetPresentLengthUnit()
        {
            Calls.Add("GetPresentUnits_2");
            return unit;
        }

        public string[] GetPointNames()
        {
            Calls.Add("PointObj.GetNameList");
            return points.Select(p => p.Name).ToArray();
        }

        public (double X, double Y, double Z) GetPointCoordCartesian(string pointName)
        {
            Calls.Add($"PointObj.GetCoordCartesian:{pointName}");
            var p = points.Single(item => item.Name == pointName);
            return (p.X, p.Y, p.Z);
        }

        public bool[] GetPointRestraint(string pointName)
        {
            Calls.Add($"PointObj.GetRestraint:{pointName}");
            return points.Single(item => item.Name == pointName).Restraint;
        }

        public BulkPointsData GetAllPoints()
        {
            Calls.Add("PointObj.GetAllPoints");
            if (OverrideBulkPoints is not null) return OverrideBulkPoints;
            return new BulkPointsData(
                points.Count,
                points.Select(p => p.Name).ToArray(),
                points.Select(p => p.X).ToArray(),
                points.Select(p => p.Y).ToArray(),
                points.Select(p => p.Z).ToArray());
        }

        public string[] GetFrameNames()
        {
            Calls.Add("FrameObj.GetNameList");
            return frames.Select(f => f.Name).ToArray();
        }

        public (string Point1, string Point2) GetFramePoints(string frameName)
        {
            Calls.Add($"FrameObj.GetPoints:{frameName}");
            var f = frames.Single(item => item.Name == frameName);
            return (f.P1, f.P2);
        }

        public (string PropName, string AutoSelectSection) GetFrameSection(string frameName)
        {
            Calls.Add($"FrameObj.GetSection:{frameName}");
            var f = frames.Single(item => item.Name == frameName);
            return ForceFrameSectionMismatch ? ("MISMATCH", f.AutoSelect) : (f.Section, f.AutoSelect);
        }

        public BulkFramesData GetAllFrames()
        {
            Calls.Add("FrameObj.GetAllFrames");
            return new BulkFramesData(
                frames.Count,
                frames.Select(f => f.Name).ToArray(),
                frames.Select(f => f.Section).ToArray(),
                frames.Select(_ => "Story1").ToArray(),
                frames.Select(f => f.P1).ToArray(),
                frames.Select(f => f.P2).ToArray(),
                [], [], [], [], [], [], [], [], [], [], [], [], [], []);
        }

        public string[] GetAutoSelectFrameSectionNames()
        {
            Calls.Add("PropFrame.GetNameList(Auto)");
            return autoSelectSections.ToArray();
        }

        public string[] GetAreaNames()
        {
            Calls.Add("AreaObj.GetNameList");
            return areas.Select(a => a.Name).ToArray();
        }

        public string[] GetAreaPoints(string areaName)
        {
            Calls.Add($"AreaObj.GetPoints:{areaName}");
            return areas.Single(a => a.Name == areaName).Points;
        }

        public string GetAreaProperty(string areaName)
        {
            Calls.Add($"AreaObj.GetProperty:{areaName}");
            return areas.Single(a => a.Name == areaName).Property;
        }

        public (string Label, string Story) GetAreaLabelFromName(string areaName)
        {
            Calls.Add($"AreaObj.GetLabelFromName:{areaName}");
            var a = areas.Single(item => item.Name == areaName);
            return (a.Label, a.Story);
        }

        public BulkAreasData GetAllAreas()
        {
            Calls.Add("AreaObj.GetAllAreas");
            if (OverrideBulkAreas is not null) return OverrideBulkAreas;

            var allPts = new List<string>();
            var delimiters = new int[areas.Count];
            for (var i = 0; i < areas.Count; i++)
            {
                allPts.AddRange(areas[i].Points);
                delimiters[i] = allPts.Count - 1;
            }

            return new BulkAreasData(
                areas.Count,
                areas.Select(a => a.Name).ToArray(),
                allPts.Count,
                delimiters,
                allPts.ToArray(),
                [], [], []);
        }

        public BulkLabelNamesData GetAreaLabelNameList()
        {
            Calls.Add("AreaObj.GetLabelNameList");
            if (OverrideAreaLabels is not null) return OverrideAreaLabels;
            return new BulkLabelNamesData(
                areas.Count,
                areas.Select(a => a.Name).ToArray(),
                areas.Select(a => a.Label).ToArray(),
                areas.Select(a => a.Story).ToArray());
        }

        public DatabaseTableData GetTableForDisplayArray(string tableKey, string[]? fieldKeyList = null, string groupName = "")
        {
            Calls.Add($"DatabaseTables.GetTableForDisplayArray:{tableKey}");
            if (OverrideTable is not null) return OverrideTable;
            if (DisableDatabaseTables) return new DatabaseTableData(1, 0, [], 0, []);

            return tableKey switch
            {
                BulkGeometryReader.PointConnectivityTableKey => new DatabaseTableData(
                    0, 1, ["UniqueName", "X", "Y", "Z"], points.Count,
                    points.SelectMany(p => new[]
                    {
                        p.Name,
                        p.X.ToString("R", CultureInfo.InvariantCulture),
                        p.Y.ToString("R", CultureInfo.InvariantCulture),
                        p.Z.ToString("R", CultureInfo.InvariantCulture)
                    }).ToArray()),

                BulkGeometryReader.JointRestraintTableKey => BuildRestraintTable(),

                BulkGeometryReader.FrameConnectivityTableKey => new DatabaseTableData(
                    0, 1, ["UniqueName", "UniquePtI", "UniquePtJ"], frames.Count,
                    frames.SelectMany(f => new[] { f.Name, f.P1, f.P2 }).ToArray()),

                BulkGeometryReader.FrameSectionAssignmentsTableKey => new DatabaseTableData(
                    0, 1, ["UniqueName", "SectionProperty", "AutoSelectList"], frames.Count,
                    frames.SelectMany(f => new[] { f.Name, f.Section, string.IsNullOrEmpty(f.AutoSelect) ? "None" : f.AutoSelect }).ToArray()),

                BulkGeometryReader.AreaConnectivityTableKey => new DatabaseTableData(
                    0, 1, ["UniqueName", "Label", "Story", "UniquePtList"], areas.Count,
                    areas.SelectMany(a => new[] { a.Name, a.Label, a.Story, string.Join(",", a.Points) }).ToArray()),

                BulkGeometryReader.AreaSectionAssignmentsTableKey => BuildAreaPropertyTable(),

                _ => new DatabaseTableData(1, 0, [], 0, [])
            };
        }

        private DatabaseTableData BuildRestraintTable()
        {
            var restrained = points.Where(p => p.Restraint.Any(b => b)).ToList();
            return new DatabaseTableData(
                0, 1, ["UniqueName", "UX", "UY", "UZ", "RX", "RY", "RZ"], restrained.Count,
                restrained.SelectMany(p => new[]
                {
                    p.Name,
                    p.Restraint[0] ? "Yes" : "No",
                    p.Restraint[1] ? "Yes" : "No",
                    p.Restraint[2] ? "Yes" : "No",
                    p.Restraint[3] ? "Yes" : "No",
                    p.Restraint[4] ? "Yes" : "No",
                    p.Restraint[5] ? "Yes" : "No"
                }).ToArray());
        }

        private DatabaseTableData BuildAreaPropertyTable()
        {
            var included = areas.Where(a => a.Name != OmitAreaFromPropertyTable).ToList();
            return new DatabaseTableData(
                0, 1, ["UniqueName", "SectionProperty"], included.Count,
                included.SelectMany(a => new[] { a.Name, a.Property }).ToArray());
        }
    }
}
