using EtabsMcp.Application.Auditing;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Auditing;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Session;
using EtabsMcp.Server.Runtime;
using EtabsMcp.Server.Tools;
using ModelContextProtocol.Protocol;

namespace EtabsMcp.ContractTests;

public sealed class Phase5ToolContractAndSecurityTests
{
    [Fact]
    public void Phase5_preserves_all_four_catalog_profiles_and_exposes_new_inventory_kinds()
    {
        var allTools = CatalogBaselineDiscoveryTests.BuildProtocolTools();
        Assert.Equal(85, allTools.Length);

        Assert.Equal(82, Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.LegacyFull).Length);
        Assert.Equal(25, Program.FilterToolsList(allTools, OperatingMode.EditWithConfirmation, CatalogProfile.CompactWorkflow).Length);
        Assert.Equal(10, Program.FilterToolsList(allTools, OperatingMode.InspectOnly, CatalogProfile.CompactWorkflow).Length);
        Assert.Equal(19, Program.FilterToolsList(allTools, OperatingMode.Analysis, CatalogProfile.CompactWorkflow).Length);

        var queryInventory = allTools.Single(t => t.Name == "query_model_inventory");
        var schemaText = queryInventory.InputSchema.GetRawText();
        Assert.Contains("concrete_design_preferences", schemaText);
        Assert.Contains("concrete_design_overwrites", schemaText);
        Assert.Contains("design_strength_combos", schemaText);
        Assert.Contains("group_memberships", schemaText);

        var addSlab = allTools.Single(t => t.Name == "add_slab_section");
        Assert.Contains("slabType", addSlab.InputSchema.GetRawText());

        var addPattern = allTools.Single(t => t.Name == "add_load_pattern");
        Assert.Contains("addAnalysisCase", addPattern.InputSchema.GetRawText());
    }

    [Theory]
    [InlineData(OperatingMode.InspectOnly)]
    [InlineData(OperatingMode.Analysis)]
    public async Task Editing_tools_forbid_phase5_mutations_below_EditWithConfirmation(OperatingMode mode)
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        session.OpenModel(@"C:\Models\phase5.edb");

        var config = EtabsMcpConfiguration.Create(
            mode,
            [@"C:\Models"],
            Path.Combine(Path.GetTempPath(), $"p5-sec-{Guid.NewGuid():N}.jsonl"));
        var permissions = new PermissionPolicy(mode);
        var executor = new ToolExecutor(new ServerSession(), session, new NullAuditLog(), config);
        var editor = new NoOpEditor();
        var editingService = new ModelEditingService(editor, session, new PathAllowlist([@"C:\Models"]));
        var tools = new ModelEditingTools(editingService, permissions, executor);

        var batchResult = await tools.CreateModelBatch([new BatchModelOperation("delete_load_case", Target: "TORS_X")]);
        Assert.True(batchResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)batchResult.Content[0]).Text);

        var slabResult = await tools.AddSlabSection("RAFT700", "C30", 0.7, "ShellThick", "Mat");
        Assert.True(slabResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)slabResult.Content[0]).Text);

        var patternResult = await tools.AddLoadPattern("TORS_X", "Quake", 0, addAnalysisCase: false);
        Assert.True(patternResult.IsError);
        Assert.Contains("MODE_FORBIDS_OPERATION", ((TextContentBlock)patternResult.Content[0]).Text);
    }

    private sealed class NullAuditLog : IAuditLog
    {
        public Task AppendAsync(AuditRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoOpEditor : IEtabsModelEditor
    {
        public Task CreateModelAsync(string units, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double e, double nu, double a, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddRectangularFrameSectionAsync(string name, string mat, double d, double w, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSlabSectionAsync(string name, string mat, double t, string shellType, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddWallSectionAsync(string name, string mat, double t, string shellType, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> AddPointAsync(string name, double x, double y, double z, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddFrameAsync(string name, string i, string j, string sec, CancellationToken ct = default) => Task.FromResult(name);
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pts, string prop, CancellationToken ct = default) => Task.FromResult(name);
        public Task AddDiaphragmAsync(string name, bool sr, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddPierLabelAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddSpandrelLabelAsync(string name, bool ms, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaDiaphragmAsync(string a, string d, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaPierAsync(string a, string p, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaSpandrelAsync(string a, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignRestraintAsync(string p, IReadOnlyList<bool> dofs, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadPatternAsync(string name, string type, double swm, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddGridSystemAsync(string name, double ox, double oy, double rz, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetStoriesAsync(IReadOnlyList<string> n, IReadOnlyList<double> h, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddStaticLoadCaseAsync(string n, string p, double sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddLoadCombinationAsync(string n, int t, IReadOnlyList<string> c, IReadOnlyList<double> sf, CancellationToken ct = default) => Task.CompletedTask;
        public Task SetMassSourceAsync(bool e, bool a, bool l, IReadOnlyList<string> p, IReadOnlyList<double> m, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignPointLoadAsync(string p, string pat, IReadOnlyList<double> v, bool r, CancellationToken ct = default) => Task.CompletedTask;
        public Task AssignAreaUniformLoadAsync(string a, string pat, double v, bool r, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveAsAsync(string path, CancellationToken ct = default) => Task.CompletedTask;
    }
}
