using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class TargetedReadersAndCacheTests
{
    [Fact]
    public async Task Targeted_reads_never_invoke_full_snapshot_reader()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var targeted = new FakeTargetedReaders();
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        var file = await service.GetFileInfoAsync();
        var units = await service.GetUnitsAsync();
        var summary = await service.GetSummaryAsync();
        var stories = await service.GetStoriesPageAsync(null, 100);
        var mass = await service.GetMassSourceAsync();
        var prefs = await service.GetDesignPreferencesAsync();
        var points = await service.GetPointsPageAsync(null, 100);
        var restraints = await service.GetRestraintsPageAsync(null, 100);
        var frames = await service.GetFramesPageAsync(null, 100);
        var areas = await service.GetAreasPageAsync(null, 100);
        var links = await service.GetLinksPageAsync(null, 100);
        var grids = await service.GetGridSystemsPageAsync(null, 100);
        var details = await service.GetObjectDetailsAsync("frame", "F1");
        var materials = await service.GetMaterialsPageAsync(null, 100);
        var frameSections = await service.GetFrameSectionsPageAsync(null, 100);
        var slabs = await service.GetSlabSectionsPageAsync(null, 100);
        var walls = await service.GetWallSectionsPageAsync(null, 100);
        var linkProps = await service.GetLinkPropertiesPageAsync(null, 100);
        var patterns = await service.GetLoadPatternsPageAsync(null, 100);
        var autoLateral = await service.GetAutoLateralDefinitionsPageAsync(null, 100);
        var cases = await service.GetLoadCasesPageAsync(null, 100);
        var combos = await service.GetLoadCombinationsPageAsync(null, 100);
        var groups = await service.GetGroupsPageAsync(null, 100);
        var diaphragms = await service.GetDiaphragmsPageAsync(null, 100);
        var piers = await service.GetPierLabelsPageAsync(null, 100);
        var spandrels = await service.GetSpandrelLabelsPageAsync(null, 100);
        var loads = await service.GetLoadAssignmentsPageAsync(null, 100, "DEAD", "frame", "F*", "Roof");

        Assert.Equal(0, fullReader.CallCount);
        Assert.Equal(@"C:\Models\building.edb", file.Path);
        Assert.Equal("kN", units.Force);
        Assert.Equal(2, summary.Counts.Stories);
        Assert.Equal(2, stories.Total);
        Assert.True(mass.IncludeElementSelfMass);
        Assert.Equal("ACI 318-19", prefs.ConcreteCode);
        Assert.Equal(2, points.Total);
        Assert.Single(restraints.Items);
        Assert.Single(frames.Items);
        Assert.Single(areas.Items);
        Assert.Single(links.Items);
        Assert.Single(grids.Items);
        Assert.Equal("Roof", details.Story);
        Assert.Single(materials.Items);
        Assert.Single(frameSections.Items);
        Assert.Single(slabs.Items);
        Assert.Single(walls.Items);
        Assert.Single(linkProps.Items);
        Assert.Single(patterns.Items);
        Assert.Single(autoLateral.Items);
        Assert.Single(cases.Items);
        Assert.Single(combos.Items);
        Assert.Single(groups.Items);
        Assert.Single(diaphragms.Items);
        Assert.Single(piers.Items);
        Assert.Single(spandrels.Items);
        Assert.Single(loads.Items);

        // Targeted readers always execute fresh targeted COM calls (never full snapshot)
        // in both Attached and StartedByServer sessions (AUD-17: process ownership != exclusive control).
        Assert.Equal(2, targeted.FileInfoCalls); // GetFileInfoAsync + GetSummaryAsync
        Assert.Equal(2, targeted.UnitsCalls);    // GetUnitsAsync + GetSummaryAsync
        Assert.Equal(1, targeted.CountsCalls);
        Assert.Equal(2, targeted.PointsAndRestraintsCalls); // GetPointsPageAsync + GetRestraintsPageAsync
        Assert.Equal(2, targeted.AreaSectionsCalls);        // GetSlabSectionsPageAsync + GetWallSectionsPageAsync
        Assert.Equal(2, targeted.LoadPatternsCalls);        // GetLoadPatternsPageAsync + GetAutoLateralDefinitionsPageAsync
        Assert.Equal(1, targeted.ObjectDetailsCalls);       // GetObjectDetailsAsync only (story filter uses batch ReadObjectStoriesAsync)
        Assert.Equal(1, targeted.ObjectStoriesCalls);       // GetLoadAssignmentsPageAsync(story)
    }

    [Fact]
    public async Task ServerOwned_cache_persists_beyond_old_2s_ttl_and_records_telemetry()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var targeted = new FakeTargetedReaders();
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        TelemetrySnapshot firstTelemetry;
        using (var scope = TelemetryContext.BeginScope())
        {
            await service.GetStoriesAsync();
            firstTelemetry = scope.CaptureSnapshot();
        }

        await Task.Delay(TimeSpan.FromMilliseconds(2100));

        TelemetrySnapshot secondTelemetry;
        using (var scope = TelemetryContext.BeginScope())
        {
            await service.GetStoriesAsync();
            secondTelemetry = scope.CaptureSnapshot();
        }

        Assert.Equal(2, targeted.StoriesCalls);
        Assert.False(firstTelemetry.CacheHit);
        Assert.False(secondTelemetry.CacheHit);
    }

    [Fact]
    public async Task ServerOwned_cache_invalidates_on_mutation_reopen_analysis_design_and_refresh()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var targeted = new FakeTargetedReaders();
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        // Initial read -> miss
        var initial = await service.GetFileInfoAsync();
        Assert.False(initial.IsLocked);
        Assert.Equal(1, targeted.FileInfoCalls);

        // Second read -> fresh targeted read (process ownership != exclusive control, AUD-17)
        await service.GetFileInfoAsync();
        Assert.Equal(2, targeted.FileInfoCalls);

        // Explicit refresh=true -> fresh read
        targeted.FileInfo = targeted.FileInfo with { SizeBytes = 2048 };
        var refreshed = await service.GetFileInfoAsync(refresh: true);
        Assert.Equal(2048, refreshed.SizeBytes);
        Assert.Equal(3, targeted.FileInfoCalls);

        // Next read also reads fresh
        var cachedRefreshed = await service.GetFileInfoAsync();
        Assert.Equal(2048, cachedRefreshed.SizeBytes);
        Assert.Equal(4, targeted.FileInfoCalls);

        // Mutation
        targeted.FileInfo = targeted.FileInfo with { SizeBytes = 3072 };
        session.MarkModelMutated();
        var afterMutation = await service.GetFileInfoAsync();
        Assert.Equal(3072, afterMutation.SizeBytes);
        Assert.Equal(5, targeted.FileInfoCalls);

        // Analysis completion
        targeted.FileInfo = targeted.FileInfo with { IsLocked = true };
        session.StartAnalysis();
        session.CompleteAnalysis();
        var afterAnalysis = await service.GetFileInfoAsync();
        Assert.True(afterAnalysis.IsLocked);
        Assert.Equal(6, targeted.FileInfoCalls);

        // Design completion
        targeted.FileInfo = targeted.FileInfo with { SizeBytes = 4096 };
        session.StartDesign();
        session.CompleteDesign();
        var afterDesign = await service.GetFileInfoAsync();
        Assert.Equal(4096, afterDesign.SizeBytes);
        Assert.Equal(7, targeted.FileInfoCalls);

        // Reopen
        targeted.FileInfo = targeted.FileInfo with { Path = @"C:\Models\reopened.edb" };
        session.OpenModel(@"C:\Models\reopened.edb");
        var afterReopen = await service.GetFileInfoAsync();
        Assert.Equal(@"C:\Models\reopened.edb", afterReopen.Path);
        Assert.Equal(8, targeted.FileInfoCalls);

        Assert.Equal(0, fullReader.CallCount);
    }

    [Fact]
    public async Task Attached_model_never_serves_stale_cached_data_after_external_gui_edit()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var targeted = new FakeTargetedReaders();
        var session = OpenSession(ConnectionOwnership.Attached);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        TelemetrySnapshot firstTelemetry;
        IReadOnlyList<StoryInfo> firstStories;
        using (var scope = TelemetryContext.BeginScope())
        {
            firstStories = await service.GetStoriesAsync();
            firstTelemetry = scope.CaptureSnapshot();
        }

        Assert.Equal(2, firstStories.Count);
        Assert.Equal(1, targeted.StoriesCalls);
        Assert.False(firstTelemetry.CacheHit);

        // Simulate external GUI edit in ETABS without notifying MCP server
        targeted.Stories =
        [
            .. targeted.Stories,
            new StoryInfo("Penthouse", new Quantity(6.4, EngineeringUnit.Meter), new Quantity(3.2, EngineeringUnit.Meter), false, null)
        ];

        TelemetrySnapshot secondTelemetry;
        IReadOnlyList<StoryInfo> secondStories;
        using (var scope = TelemetryContext.BeginScope())
        {
            secondStories = await service.GetStoriesAsync();
            secondTelemetry = scope.CaptureSnapshot();
        }

        Assert.Equal(3, secondStories.Count);
        Assert.Equal("Penthouse", secondStories[2].Name);
        Assert.Equal(2, targeted.StoriesCalls);
        Assert.False(secondTelemetry.CacheHit);
        Assert.Equal(0, fullReader.CallCount);
    }

    [Fact]
    public async Task Concurrent_identical_reads_coalesce_safely_for_server_owned_and_attached()
    {
        foreach (var ownership in new[] { ConnectionOwnership.StartedByServer, ConnectionOwnership.Attached })
        {
            var fullReader = new ThrowingFullSnapshotReader();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var targeted = new FakeTargetedReaders
            {
                OnReadStories = async () =>
                {
                    started.TrySetResult();
                    await gate.Task.ConfigureAwait(false);
                }
            };
            var session = OpenSession(ownership);
            using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

            var tasks = Enumerable.Range(0, 5)
                .Select(_ => service.GetStoriesAsync())
                .ToArray();

            await started.Task;
            gate.SetResult();
            var results = await Task.WhenAll(tasks);

            Assert.All(results, list => Assert.Equal(2, list.Count));
            Assert.Equal(1, targeted.StoriesCalls);

            // Subsequent sequential read: ServerOwned hits cache (stays 1), Attached reads fresh (becomes 2)
            targeted.OnReadStories = null;
            await service.GetStoriesAsync();
            Assert.Equal(2, targeted.StoriesCalls);
        }
    }

    [Fact]
    public async Task Cancelling_one_coalesced_waiter_does_not_poison_other_waiters()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targeted = new FakeTargetedReaders
        {
            OnReadStories = async () =>
            {
                started.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }
        };
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        using var ctsA = new CancellationTokenSource();
        var waiterA = service.GetStoriesAsync(ctsA.Token);
        var waiterB = service.GetStoriesAsync(CancellationToken.None);

        await started.Task;
        ctsA.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterA);

        gate.SetResult();
        var resultB = await waiterB;
        Assert.Equal(2, resultB.Count);
        Assert.Equal(1, targeted.StoriesCalls);
    }

    [Fact]
    public async Task Mutation_during_inflight_read_prevents_stale_result_from_populating_cache()
    {
        var fullReader = new ThrowingFullSnapshotReader();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var targeted = new FakeTargetedReaders
        {
            OnReadStories = async () =>
            {
                started.TrySetResult();
                await gate.Task.ConfigureAwait(false);
            }
        };
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        using var service = new ModelInspectionService(fullReader, session, targeted, targeted, targeted, targeted);

        var inflightTask = service.GetStoriesAsync();
        await started.Task;

        // Mutate while the read is still in-flight
        targeted.Stories =
        [
            new StoryInfo("Base", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), false, null),
            new StoryInfo("Roof", new Quantity(3.2, EngineeringUnit.Meter), new Quantity(3.2, EngineeringUnit.Meter), true, null),
            new StoryInfo("AddedStory", new Quantity(6.4, EngineeringUnit.Meter), new Quantity(3.2, EngineeringUnit.Meter), false, null)
        ];
        session.MarkModelMutated();

        // Let the pre-mutation read finish
        gate.SetResult();
        await inflightTask;

        // Next read MUST NOT see a stale cached value — it must fetch fresh post-mutation stories
        targeted.OnReadStories = null;
        var freshStories = await service.GetStoriesAsync();
        Assert.Equal(3, freshStories.Count);
        Assert.Equal(2, targeted.StoriesCalls);
    }

    [Fact]
    public void SessionStateMachine_fires_StateInvalidated_with_expected_reasons()
    {
        var session = new SessionStateMachine();
        var reasons = new List<SessionInvalidationReason>();
        session.StateInvalidated += (reason, snapshot) =>
        {
            // Verify subscriber can safely read session.Snapshot without deadlock
            Assert.Equal(snapshot, session.Snapshot);
            reasons.Add(reason);
        };

        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\a.edb");
        session.MarkModelMutated();
        session.StartAnalysis();
        session.CompleteAnalysis();
        session.StartDesign();
        session.CompleteDesign();
        session.MarkMutationUncertain();
        session.ReconcileUncertainMutation();
        session.OpenUnsavedModel();
        session.Disconnect();
        session.MarkConnectionLost();

        Assert.Equal(
        [
            SessionInvalidationReason.ModelOpened,
            SessionInvalidationReason.ModelMutated,
            SessionInvalidationReason.AnalysisCompleted,
            SessionInvalidationReason.DesignCompleted,
            SessionInvalidationReason.MutationUncertain,
            SessionInvalidationReason.ModelMutated,
            SessionInvalidationReason.ModelOpened,
            SessionInvalidationReason.Disconnected,
            SessionInvalidationReason.ConnectionLost
        ], reasons);
    }

    private static SessionStateMachine OpenSession(ConnectionOwnership ownership)
    {
        var session = new SessionStateMachine();
        session.Connect(ownership);
        session.OpenModel(@"C:\Models\building.edb");
        return session;
    }

    private sealed class ThrowingFullSnapshotReader : IEtabsModelReader
    {
        public int CallCount { get; private set; }

        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            throw new InvalidOperationException("ReadSnapshotAsync must not be invoked when targeted readers are available.");
        }
    }

    private sealed class FakeTargetedReaders :
        IEtabsModelMetadataReader,
        IEtabsGeometryReader,
        IEtabsDefinitionsReader,
        IEtabsLoadAssignmentReader
    {
        public int FileInfoCalls { get; private set; }
        public int UnitsCalls { get; private set; }
        public int CountsCalls { get; private set; }
        public int StoriesCalls { get; private set; }
        public int PointsAndRestraintsCalls { get; private set; }
        public int AreaSectionsCalls { get; private set; }
        public int LoadPatternsCalls { get; private set; }
        public int ObjectDetailsCalls { get; private set; }
        public int ObjectStoriesCalls { get; private set; }

        public Func<Task>? OnReadStories { get; set; }

        public ModelFileInfo FileInfo { get; set; } = new(@"C:\Models\building.edb", false, 1024, DateTimeOffset.UnixEpoch);
        public PresentUnitSystem Units { get; set; } = new("kN", "m", "C");
        public ModelObjectCounts Counts { get; set; } = new(2, 2, 1, 1);
        public IReadOnlyList<StoryInfo> Stories { get; set; } =
        [
            new StoryInfo("Base", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), false, null),
            new StoryInfo("Roof", new Quantity(3.2, EngineeringUnit.Meter), new Quantity(3.2, EngineeringUnit.Meter), true, null)
        ];

        public Task<ModelLightProbe> ReadLightProbeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModelLightProbe(FileInfo.Path, FileInfo.IsLocked, FileInfo.SizeBytes, FileInfo.LastModifiedUtc, Counts));

        public Task<ModelFileInfo> ReadFileInfoAsync(CancellationToken cancellationToken = default)
        {
            FileInfoCalls++;
            return Task.FromResult(FileInfo);
        }

        public Task<PresentUnitSystem> ReadUnitsAsync(CancellationToken cancellationToken = default)
        {
            UnitsCalls++;
            return Task.FromResult(Units);
        }

        public Task<ModelObjectCounts> ReadCountsAsync(CancellationToken cancellationToken = default)
        {
            CountsCalls++;
            return Task.FromResult(Counts);
        }

        public async Task<IReadOnlyList<StoryInfo>> ReadStoriesAsync(CancellationToken cancellationToken = default)
        {
            StoriesCalls++;
            var snapshot = Stories;
            if (OnReadStories is not null)
            {
                await OnReadStories().ConfigureAwait(false);
            }

            return snapshot;
        }

        public Task<MassSourceInfo> ReadMassSourceAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new MassSourceInfo(true, true, true, [new MassSourcePattern("DEAD", 1.0)]));

        public Task<DesignPreferencesInfo> ReadDesignPreferencesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DesignPreferencesInfo("ACI 318-19", "AISC 360-22", "AISC 360-22", "AISC 360-22"));

        public Task<(IReadOnlyList<PointInfo> Points, IReadOnlyList<PointRestraintInfo> Restraints)> ReadPointsAndRestraintsAsync(CancellationToken cancellationToken = default)
        {
            PointsAndRestraintsCalls++;
            IReadOnlyList<PointInfo> points =
            [
                new PointInfo("P1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter)),
                new PointInfo("P2", new Quantity(1, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter))
            ];
            IReadOnlyList<PointRestraintInfo> restraints =
            [
                new PointRestraintInfo("P1", true, true, true, true, true, false)
            ];
            return Task.FromResult((points, restraints));
        }

        public Task<IReadOnlyList<FrameInfo>> ReadFramesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FrameInfo>>([new FrameInfo("F1", "P1", "P2", "C400", null)]);

        public Task<IReadOnlyList<AreaInfo>> ReadAreasAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AreaInfo>>([new AreaInfo("A1", ["P1", "P2"], "S200", "A1", "Roof")]);

        public Task<IReadOnlyList<LinkInfo>> ReadLinksAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LinkInfo>>([new LinkInfo("L1", "P1", "P2", "LinearLink")]);

        public Task<IReadOnlyList<GridSystemInfo>> ReadGridSystemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<GridSystemInfo>>([new GridSystemInfo("G1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), 0)]);

        public Task<ObjectDetailsInfo?> ReadObjectDetailsAsync(string objectType, string name, CancellationToken cancellationToken = default)
        {
            ObjectDetailsCalls++;
            if (string.Equals(objectType, "frame", StringComparison.OrdinalIgnoreCase)
                && string.Equals(name, "F1", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<ObjectDetailsInfo?>(new ObjectDetailsInfo(
                    "frame", "F1", "C1", "Roof", [0], false, null, null, null, [1],
                    new FrameReleaseInfo([true], [false], [0], [0]),
                    new FrameEndOffsetInfo(false, new Quantity(0.1, EngineeringUnit.Meter), new Quantity(0.1, EngineeringUnit.Meter), 1)));
            }

            return Task.FromResult<ObjectDetailsInfo?>(null);
        }

        public Task<IReadOnlyDictionary<(string ObjectType, string Name), string?>> ReadObjectStoriesAsync(
            IReadOnlyCollection<string> objectTypes,
            CancellationToken cancellationToken = default)
        {
            ObjectStoriesCalls++;
            var map = new Dictionary<(string ObjectType, string Name), string?>();
            if (objectTypes.Contains("frame", StringComparer.OrdinalIgnoreCase))
            {
                map[("frame", "F1")] = "Roof";
            }

            if (objectTypes.Contains("area", StringComparer.OrdinalIgnoreCase))
            {
                map[("area", "A1")] = "Roof";
            }

            return Task.FromResult<IReadOnlyDictionary<(string ObjectType, string Name), string?>>(map);
        }

        public Task<IReadOnlyList<NamedTypeInfo>> ReadMaterialsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("C30", "Concrete", 0)]);

        public Task<IReadOnlyList<FrameSectionInfo>> ReadFrameSectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FrameSectionInfo>>([new FrameSectionInfo("C400", "Rectangular")]);

        public Task<IReadOnlyList<NamedTypeInfo>> ReadAreaSectionsAsync(CancellationToken cancellationToken = default)
        {
            AreaSectionsCalls++;
            return Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("S200", "Floor", 1), new NamedTypeInfo("W200", "Wall", 0)]);
        }

        public Task<IReadOnlyList<NamedTypeInfo>> ReadLinkPropertiesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("LinearLink", "Linear", 0)]);

        public Task<IReadOnlyList<LoadPatternInfo>> ReadLoadPatternsAsync(CancellationToken cancellationToken = default)
        {
            LoadPatternsCalls++;
            return Task.FromResult<IReadOnlyList<LoadPatternInfo>>([new LoadPatternInfo("DEAD", "Dead")]);
        }

        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCasesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("DEAD", "LinearStatic", 1)]);

        public Task<IReadOnlyList<NamedTypeInfo>> ReadLoadCombinationsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("ENV", "Envelope", 1)]);

        public Task<IReadOnlyList<NamedTypeInfo>> ReadGroupsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("ALL", "Group")]);

        public Task<IReadOnlyList<DiaphragmInfo>> ReadDiaphragmsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DiaphragmInfo>>([new DiaphragmInfo("D1", true)]);

        public Task<IReadOnlyList<NamedTypeInfo>> ReadPierLabelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("P1", "Pier")]);

        public Task<IReadOnlyList<NamedTypeInfo>> ReadSpandrelLabelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<NamedTypeInfo>>([new NamedTypeInfo("S1", "SingleStory")]);

        public Task<IReadOnlyList<LoadAssignmentInfo>> ReadLoadAssignmentsAsync(
            string? objectType = null,
            string? objectName = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LoadAssignmentInfo>>(
            [
                new LoadAssignmentInfo("frame", "F1", "DEAD", "DistributedForce", "Global", 6,
                    new Dictionary<string, CanonicalValue> { ["start"] = new(5, "kN/m"), ["end"] = new(5, "kN/m") }, 0, 1)
            ]);
    }
}
