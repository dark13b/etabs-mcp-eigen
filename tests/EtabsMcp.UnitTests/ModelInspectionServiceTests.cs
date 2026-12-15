using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Inspection;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class ModelInspectionServiceTests
{
    [Fact]
    public async Task Read_without_an_open_model_is_rejected_before_gateway_access()
    {
        var reader = new FakeReader(CreateSnapshot());
        var service = new ModelInspectionService(reader, new SessionStateMachine());

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetSummaryAsync());

        Assert.Equal(ErrorCode.NoModelOpen, error.Code);
        Assert.Equal(0, reader.CallCount);
    }

    [Fact]
    public async Task Summary_projects_consistent_file_units_and_object_counts()
    {
        var reader = new FakeReader(CreateSnapshot());
        var session = OpenSession();
        var service = new ModelInspectionService(reader, session);

        var summary = await service.GetSummaryAsync();

        Assert.Equal(@"C:\Models\building.edb", summary.File.Path);
        Assert.True(summary.File.IsLocked);
        Assert.Equal("kN", summary.PresentUnits.Force);
        Assert.Equal(2, summary.Counts.Stories);
        Assert.Equal(12, summary.Counts.Frames);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    public async Task Stories_preserve_names_and_canonical_meter_quantities()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var stories = await service.GetStoriesAsync();

        Assert.Equal(["Base", "Roof"], stories.Select(story => story.Name));
        Assert.All(stories, story => Assert.Equal(EngineeringUnit.Meter, story.Elevation.Unit));
        Assert.Equal(3.2, stories[1].Height.Value, 10);
    }

    [Fact]
    public async Task Stories_are_paged_with_revision_bound_cursors()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var first = await service.GetStoriesPageAsync(null, 1);
        var second = await service.GetStoriesPageAsync(first.NextCursor, 1);

        Assert.Equal(["Base"], first.Items.Select(story => story.Name));
        Assert.Equal(["Roof"], second.Items.Select(story => story.Name));
        Assert.Equal(2, first.Total);
        Assert.Null(second.NextCursor);
    }

    [Fact]
    public async Task Points_and_restraints_are_paged_independently()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var points = await service.GetPointsPageAsync(null, 1);
        var restraints = await service.GetRestraintsPageAsync(null, 100);

        Assert.Equal(["P1"], points.Items.Select(point => point.Name));
        Assert.NotNull(points.NextCursor);
        Assert.Equal(EngineeringUnit.Meter, points.Items[0].X.Unit);
        Assert.Equal(["P1"], restraints.Items.Select(restraint => restraint.PointName));
        Assert.True(restraints.Items[0].TranslationX);
        Assert.False(restraints.Items[0].RotationZ);
    }

    [Fact]
    public async Task Frames_sections_and_load_patterns_have_independent_pages()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var frames = await service.GetFramesPageAsync(null, 100);
        var sections = await service.GetFrameSectionsPageAsync(null, 100);
        var patterns = await service.GetLoadPatternsPageAsync(null, 100);

        Assert.Equal("P1", Assert.Single(frames.Items).StartPoint);
        Assert.Equal("Rectangular", Assert.Single(sections.Items).Type);
        Assert.Equal("Dead", Assert.Single(patterns.Items).Type);
    }

    [Fact]
    public async Task Name_filters_apply_before_pagination_and_bind_the_cursor()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var first = await service.GetPointsPageAsync(null, 1, "P*");
        var second = await service.GetPointsPageAsync(first.NextCursor, 1, "p*");
        var mismatch = await Assert.ThrowsAsync<EtabsMcpException>(() =>
            service.GetPointsPageAsync(first.NextCursor, 1, "Q*"));

        Assert.Equal(["P1"], first.Items.Select(point => point.Name));
        Assert.Equal(["P2"], second.Items.Select(point => point.Name));
        Assert.Equal(ErrorCode.InvalidCursor, mismatch.Code);
    }

    [Fact]
    public async Task Definition_catalogs_preserve_ETABS_types_and_canonical_grid_units()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        Assert.Equal("Concrete", Assert.Single((await service.GetMaterialsPageAsync(null, 100)).Items).Type);
        Assert.Equal("LinearStatic", Assert.Single((await service.GetLoadCasesPageAsync(null, 100)).Items).Type);
        Assert.Equal("Envelope", Assert.Single((await service.GetLoadCombinationsPageAsync(null, 100)).Items).Type);
        Assert.True(Assert.Single((await service.GetDiaphragmsPageAsync(null, 100)).Items).IsSemiRigid);
        Assert.Equal(EngineeringUnit.Meter, Assert.Single((await service.GetGridSystemsPageAsync(null, 100)).Items).OriginX.Unit);
    }

    [Fact]
    public async Task Conversational_read_burst_reuses_one_snapshot()
    {
        var reader = new FakeReader(CreateSnapshot());
        var service = new ModelInspectionService(reader, OpenSession(ConnectionOwnership.StartedByServer));

        await service.GetSummaryAsync();
        await service.GetStoriesPageAsync(null, 100);
        await service.GetMaterialsPageAsync(null, 100);

        // Process ownership != exclusive control (AUD-17): sequential calls always read fresh.
        Assert.Equal(3, reader.CallCount);
    }

    [Fact]
    public async Task Opening_a_different_model_invalidates_cached_snapshot_key()
    {
        var reader = new FakeReader(CreateSnapshot());
        var session = OpenSession(ConnectionOwnership.StartedByServer);
        var service = new ModelInspectionService(reader, session);
        await service.GetSummaryAsync();

        session.OpenModel(@"C:\Models\other.edb");
        await service.GetSummaryAsync();

        Assert.Equal(2, reader.CallCount);
    }

    [Fact]
    public async Task Area_link_and_property_catalogs_preserve_geometry_and_orientation()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        Assert.Equal(["P1", "P2"], Assert.Single((await service.GetAreasPageAsync(null, 100)).Items).PointNames);
        Assert.Equal("P2", Assert.Single((await service.GetLinksPageAsync(null, 100)).Items).EndPoint);
        Assert.Equal("Floor", Assert.Single((await service.GetSlabSectionsPageAsync(null, 100)).Items).Type);
        Assert.Equal("Wall", Assert.Single((await service.GetWallSectionsPageAsync(null, 100)).Items).Type);
        Assert.Equal("Linear", Assert.Single((await service.GetLinkPropertiesPageAsync(null, 100)).Items).Type);
    }

    [Fact]
    public async Task Mass_source_and_design_preferences_preserve_active_configuration()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var massSource = await service.GetMassSourceAsync();
        var preferences = await service.GetDesignPreferencesAsync();

        Assert.True(massSource.IncludeElementSelfMass);
        Assert.Equal(1.0, Assert.Single(massSource.LoadPatterns).Multiplier);
        Assert.Equal("ACI 318-19", preferences.ConcreteCode);
        Assert.Equal("AISC 360-22", preferences.SteelCode);
    }

    [Fact]
    public async Task Object_details_resolve_by_type_and_name_and_reject_missing_objects()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var frame = await service.GetObjectDetailsAsync("FRAME", "f1");
        var missing = await Assert.ThrowsAsync<EtabsMcpException>(() => service.GetObjectDetailsAsync("point", "missing"));

        Assert.Equal("Roof", frame.Story);
        Assert.True(Assert.Single(frame.Releases!.Start));
        Assert.Equal(EngineeringUnit.Meter, frame.EndOffsets!.StartLength.Unit);
        Assert.Equal(ErrorCode.ObjectNotFound, missing.Code);
    }

    [Fact]
    public async Task Load_assignments_filter_by_pattern_object_and_story_with_canonical_values()
    {
        var service = new ModelInspectionService(new FakeReader(CreateSnapshot()), OpenSession());

        var page = await service.GetLoadAssignmentsPageAsync(null, 100, "dead", "frame", "F*", "roof");

        var assignment = Assert.Single(page.Items);
        Assert.Equal("kN/m", assignment.Components["start"].Unit);
        Assert.Equal(5, assignment.Components["start"].Value);
    }

    private static SessionStateMachine OpenSession(ConnectionOwnership ownership = ConnectionOwnership.Attached)
    {
        var session = new SessionStateMachine();
        session.Connect(ownership);
        session.OpenModel(@"C:\Models\building.edb");
        return session;
    }

    private static ModelInspectionSnapshot CreateSnapshot() => new(
        new ModelFileInfo(@"C:\Models\building.edb", true, 1024, DateTimeOffset.UnixEpoch),
        new PresentUnitSystem("kN", "m", "C"),
        [
            new StoryInfo("Base", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), false, null),
            new StoryInfo("Roof", new Quantity(3.2, EngineeringUnit.Meter), new Quantity(3.2, EngineeringUnit.Meter), true, null)
        ],
        new ModelObjectCounts(2, 8, 12, 1),
        [
            new PointInfo("P1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter)),
            new PointInfo("P2", new Quantity(1, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter))
        ],
        [new PointRestraintInfo("P1", true, true, true, true, true, false)],
        [new FrameInfo("F1", "P1", "P2", "C400", null)],
        [new FrameSectionInfo("C400", "Rectangular")],
        [new LoadPatternInfo("DEAD", "Dead")],
        [new NamedTypeInfo("C30", "Concrete", 0)],
        [new NamedTypeInfo("DEAD", "LinearStatic", 1)],
        [new NamedTypeInfo("ENV", "Envelope", 1)],
        [new NamedTypeInfo("ALL", "Group")],
        [new DiaphragmInfo("D1", true)],
        [new NamedTypeInfo("P1", "Pier")],
        [new NamedTypeInfo("S1", "SingleStory")],
        [new GridSystemInfo("G1", new Quantity(0, EngineeringUnit.Meter), new Quantity(0, EngineeringUnit.Meter), 0)],
        [new AreaInfo("A1", ["P1", "P2"], "S200", "A1", "Roof")],
        [new LinkInfo("L1", "P1", "P2", "LinearLink")],
        [new NamedTypeInfo("S200", "Floor", 1), new NamedTypeInfo("W200", "Wall", 0)],
        [new NamedTypeInfo("LinearLink", "Linear", 0)],
        new MassSourceInfo(true, true, true, [new MassSourcePattern("DEAD", 1.0)]),
        new DesignPreferencesInfo("ACI 318-19", "AISC 360-22", "AISC 360-22", "AISC 360-22"),
        [new ObjectDetailsInfo("frame", "F1", "C1", "Roof", [0], false, null, null, null, [1],
            new FrameReleaseInfo([true], [false], [0], [0]),
            new FrameEndOffsetInfo(false, new Quantity(0.1, EngineeringUnit.Meter), new Quantity(0.1, EngineeringUnit.Meter), 1))],
        [new LoadAssignmentInfo("frame", "F1", "DEAD", "DistributedForce", "Global", 6,
            new Dictionary<string, CanonicalValue> { ["start"] = new(5, "kN/m"), ["end"] = new(5, "kN/m") }, 0, 1)]);

    private sealed class FakeReader(ModelInspectionSnapshot snapshot) : IEtabsModelReader
    {
        public int CallCount { get; private set; }

        public Task<ModelInspectionSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(snapshot);
        }
    }
}
