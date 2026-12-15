using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Analysis;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Session;

namespace EtabsMcp.UnitTests;

public sealed class ModelEditingServiceTests
{
    [Fact]
    public async Task Creation_operations_increment_revision_and_invalidate_results()
    {
        var session = ConnectedSession();
        var service = new ModelEditingService(new FakeEditor(), session, new PathAllowlist([Path.GetTempPath()]));

        await service.CreateModelAsync("kN-m-C");
        await service.AddPointAsync("P1", 0, 0, 0);
        await service.AssignRestraintAsync("P1", [true, true, true, true, true, true]);

        Assert.Equal("r2", session.Snapshot.ModelRevision);
        Assert.False(session.Snapshot.ResultsFresh);
    }

    [Fact]
    public async Task Direct_definition_tools_refuse_attached_existing_model()
    {
        var session = ConnectedSession(); session.OpenModel(@"C:\Models\existing.edb");
        var service = new ModelEditingService(new FakeEditor(), session, new PathAllowlist([Path.GetTempPath()]));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddPointAsync("P1", 0, 0, 0));

        Assert.Equal(ErrorCode.InvalidSessionState, error.Code);
    }

    [Fact]
    public async Task Direct_definition_tools_refuse_an_existing_model_opened_after_create_model()
    {
        var session = ConnectedSession();
        var editor = new FakeEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");
        session.OpenModel(@"C:\Models\existing.edb");

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddPointAsync("P1", 0, 0, 0));

        Assert.Equal(ErrorCode.InvalidSessionState, error.Code);
        Assert.Equal(0, editor.PointCalls);
    }

    [Fact]
    public async Task Save_as_rejects_an_existing_allowlisted_destination_before_the_editor_is_called()
    {
        var root = Path.Combine(Path.GetTempPath(), $"etabs-save-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(root);
            var destination = Path.Combine(root, "existing.edb");
            File.WriteAllText(destination, "existing engineering model");
            var editor = new FakeEditor();
            var service = new ModelEditingService(editor, ConnectedSession(), new PathAllowlist([root]));
            await service.CreateModelAsync("kN-m-C");

            var error = await Assert.ThrowsAsync<EtabsMcpException>(() => service.SaveAsAsync(destination));

            Assert.Equal(ErrorCode.InvalidModelFile, error.Code);
            Assert.Equal(0, editor.SaveAsCalls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Direct_definition_call_is_rejected_before_gateway_while_design_is_running()
    {
        var session = ConnectedSession();
        var editor = new FakeEditor();
        var editing = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await editing.CreateModelAsync("kN-m-C");
        session.StartAnalysis();
        session.CompleteAnalysis();
        var design = new DesignJobService(new PendingDesignGateway(), session);
        design.Start("concrete");

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => editing.AddPointAsync("P1", 0, 0, 0));

        Assert.Equal(ErrorCode.InvalidSessionState, error.Code);
        Assert.Equal(0, editor.PointCalls);
    }

    [Fact]
    public async Task Invalid_restraint_and_load_vector_lengths_are_rejected_before_gateway()
    {
        var editor = new FakeEditor(); var service = new ModelEditingService(editor, ConnectedSession(), new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AssignRestraintAsync("P1", [true]));
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AssignPointLoadAsync("P1", "TIP", [1], true));
        Assert.Equal(0, editor.AssignmentCalls);
    }

    [Fact]
    public async Task Area_uniform_load_requires_one_finite_value_and_delegates_canonical_pressure()
    {
        var session = ConnectedSession(); var editor = new FakeEditor(); var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C"); session.StartAnalysis(); session.CompleteAnalysis();

        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AssignAreaUniformLoadAsync(" A1 ", " DEAD ", [1, 2], true));
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AssignAreaUniformLoadAsync(" A1 ", " DEAD ", [double.NaN], true));
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AssignAreaUniformLoadAsync(" A1 ", " DEAD ", [-2.5], true));
        await service.AssignAreaUniformLoadAsync(" A1 ", " DEAD ", [2.5], true);

        Assert.Equal(["area-load:A1:DEAD:2.5:True"], editor.AreaLoadCalls);
        Assert.Equal("r1", session.Snapshot.ModelRevision); Assert.False(session.Snapshot.ResultsFresh);
    }

    [Fact]
    public async Task Invalid_story_combo_and_mass_arrays_are_rejected_before_gateway()
    {
        var service = new ModelEditingService(new FakeEditor(), ConnectedSession(), new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.SetStoriesAsync(["S1"], []));
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddLoadCombinationAsync("C1", 0, ["L1"], []));
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.SetMassSourceAsync(true, false, true, ["DEAD"], []));
    }

    [Fact]
    public async Task Invalid_area_boundary_is_rejected_before_gateway()
    {
        var editor = new FakeEditor(); var service = new ModelEditingService(editor, ConnectedSession(), new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");
        await Assert.ThrowsAsync<EtabsMcpException>(() => service.AddAreaAsync("A1", ["P1", "P1"], "S1"));
        Assert.Equal(0, editor.AreaCalls);
    }

    [Fact]
    public async Task Shell_attribution_operations_normalize_names_and_invalidate_results()
    {
        var session = ConnectedSession(); var editor = new FakeEditor(); var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C"); session.StartAnalysis(); session.CompleteAnalysis();

        await service.AddDiaphragmAsync(" D1 ", true);
        await service.AddPierLabelAsync(" P1 ");
        await service.AddSpandrelLabelAsync(" S1 ", true);
        await service.AssignAreaDiaphragmAsync(" A1 ", " D1 ");
        await service.AssignAreaPierAsync(" A1 ", " P1 ");
        await service.AssignAreaSpandrelAsync(" A1 ", " S1 ");

        Assert.Equal(["diaphragm:D1:True", "pier:P1", "spandrel:S1:True", "diaphragm-assignment:A1:D1", "pier-assignment:A1:P1", "spandrel-assignment:A1:S1"], editor.ShellCalls);
        Assert.Equal("r6", session.Snapshot.ModelRevision); Assert.False(session.Snapshot.ResultsFresh);
    }

    private static SessionStateMachine ConnectedSession() { var session = new SessionStateMachine(); session.Connect(ConnectionOwnership.StartedByServer); return session; }

    private sealed class FakeEditor : IEtabsModelEditor
    {
        public int PointCalls { get; private set; }
        public int AssignmentCalls { get; private set; }
        public int AreaCalls { get; private set; }
        public int SaveAsCalls { get; private set; }
        public List<string> ShellCalls { get; } = [];
        public List<string> AreaLoadCalls { get; } = [];
        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { PointCalls++; return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) { AreaCalls++; return Task.FromResult(name); }
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) { ShellCalls.Add($"diaphragm:{name}:{semiRigid}"); return Task.CompletedTask; }
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) { ShellCalls.Add($"pier:{name}"); return Task.CompletedTask; }
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) { ShellCalls.Add($"spandrel:{name}:{isMultiStory}"); return Task.CompletedTask; }
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) { ShellCalls.Add($"diaphragm-assignment:{areaName}:{diaphragmName}"); return Task.CompletedTask; }
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) { ShellCalls.Add($"pier-assignment:{areaName}:{pierName}"); return Task.CompletedTask; }
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) { ShellCalls.Add($"spandrel-assignment:{areaName}:{spandrelName}"); return Task.CompletedTask; }
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { AssignmentCalls++; return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) { AssignmentCalls++; return Task.CompletedTask; }
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) { AreaLoadCalls.Add($"area-load:{areaName}:{pattern}:{valueKnPerM2}:{replace}"); return Task.CompletedTask; }
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) { SaveAsCalls++; return Task.CompletedTask; }
    }

    private sealed class PendingDesignGateway : IEtabsDesignGateway
    {
        public Task RunDesignAsync(string designType, CancellationToken cancellationToken = default) => new TaskCompletionSource().Task;
        public Task<bool> GetDesignResultsAvailableAsync(string designType, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<SteelDesignSummary>> ReadSteelDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SteelDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteBeamDesignSummary>> ReadConcreteBeamDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteBeamDesignSummary>>([]);
        public Task<IReadOnlyList<ConcreteColumnDesignSummary>> ReadConcreteColumnDesignSummaryAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ConcreteColumnDesignSummary>>([]);
    }
}
