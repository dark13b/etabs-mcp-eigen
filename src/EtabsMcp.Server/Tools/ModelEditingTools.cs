using System.ComponentModel;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Contracts;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Results;
using EtabsMcp.Domain.Security;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Server.Runtime;
using ModelContextProtocol.Server;

namespace EtabsMcp.Server.Tools;

[McpServerToolType]
public sealed class ModelEditingTools(ModelEditingService editing, PermissionPolicy permissions, ToolExecutor executor)
{
    [McpServerTool(Name = "create_model", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Initialize a new blank ETABS structural model with specified units (enables direct creation tools; use preview_change_set for existing models).")]
    public Task<CallToolResult> CreateModel(string units = "kN-m-C", CancellationToken cancellationToken = default) => Execute("create_model", async token => { await editing.CreateModelAsync(units, token); return new { created = true, units }; }, cancellationToken);
    [McpServerTool(Name = "create_model_batch", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: apply dependency-ordered batch operations (materials, sections, modifiers, rebar, stories, grids, points, frames, local axes, areas, openings, springs, auto-mesh, diaphragms, piers, spandrels, restraints, loads, seismic/RS/modal, combos, mass, P-Delta, design).")]
    public Task<CallToolResult> CreateModelBatch(BatchModelOperation[] operations, ResultDetail detail = ResultDetail.Summary, CancellationToken cancellationToken = default) => Execute("create_model_batch", token => editing.ExecuteBatchAsync(operations, detail, token), cancellationToken);
    [McpServerTool(Name = "add_material", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a concrete, steel, or rebar material property.")]
    public Task<CallToolResult> AddMaterial(string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC, CancellationToken cancellationToken = default) => Execute("add_material", async token => { await editing.AddMaterialAsync(name, type, elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC, token); return new { name }; }, cancellationToken);
    [McpServerTool(Name = "add_frame_section", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a rectangular frame cross-section property.")]
    public Task<CallToolResult> AddFrameSection(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) => Execute("add_frame_section", async token => { await editing.AddFrameSectionAsync(name, material, depthMeters, widthMeters, token); return new { name }; }, cancellationToken);
    [McpServerTool(Name = "add_slab_section", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a floor/mat slab area section property with explicit thickness, shellType (ShellThin, ShellThick, Membrane), and optional slabType (Slab, Drop, Ribbed, Waffle, Mat, Footing).")]
    public Task<CallToolResult> AddSlabSection(string name, string material, double thicknessMeters, string shellType, string slabType = "Slab", CancellationToken cancellationToken = default) => Execute("add_slab_section", async token => { await editing.AddSlabSectionAsync(name, material, thicknessMeters, shellType, slabType, token); return new { name, shell_type = shellType, slab_type = slabType }; }, cancellationToken);
    [McpServerTool(Name = "add_wall_section", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a shear wall area section property with explicit thickness and shellType (e.g. ShellThin, ShellThick, Membrane).")]
    public Task<CallToolResult> AddWallSection(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) => Execute("add_wall_section", async token => { await editing.AddWallSectionAsync(name, material, thicknessMeters, shellType, token); return new { name, shell_type = shellType }; }, cancellationToken);
    [McpServerTool(Name = "add_point", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: create a joint point object at global coordinates.")]
    public Task<CallToolResult> AddPoint(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) => Execute("add_point", async token => new { name = await editing.AddPointAsync(name, xMeters, yMeters, zMeters, token) }, cancellationToken);
    [McpServerTool(Name = "add_frame", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: create a beam, column, or brace frame between two points.")]
    public Task<CallToolResult> AddFrame(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) => Execute("add_frame", async token => new { name = await editing.AddFrameAsync(name, startPoint, endPoint, section, token) }, cancellationToken);
    [McpServerTool(Name = "add_area", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: create a planar slab or wall area from ordered point names.")]
    public Task<CallToolResult> AddArea(string name, string[] pointNames, string property, CancellationToken cancellationToken = default) => Execute("add_area", async token => new { name = await editing.AddAreaAsync(name, pointNames, property, token) }, cancellationToken);
    [McpServerTool(Name = "add_diaphragm", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a rigid or semi-rigid diaphragm constraint with explicit semiRigid flag.")]
    public Task<CallToolResult> AddDiaphragm(string name, bool semiRigid, CancellationToken cancellationToken = default) => Execute("add_diaphragm", async token => { await editing.AddDiaphragmAsync(name, semiRigid, token); return new { name, semi_rigid = semiRigid }; }, cancellationToken);
    [McpServerTool(Name = "add_pier_label", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a shear wall pier label for design integration.")]
    public Task<CallToolResult> AddPierLabel(string name, CancellationToken cancellationToken = default) => Execute("add_pier_label", async token => { await editing.AddPierLabelAsync(name, token); return new { name }; }, cancellationToken);
    [McpServerTool(Name = "add_spandrel_label", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a shear wall spandrel label with explicit isMultiStory flag.")]
    public Task<CallToolResult> AddSpandrelLabel(string name, bool isMultiStory, CancellationToken cancellationToken = default) => Execute("add_spandrel_label", async token => { await editing.AddSpandrelLabelAsync(name, isMultiStory, token); return new { name, is_multi_story = isMultiStory }; }, cancellationToken);
    [McpServerTool(Name = "assign_diaphragm", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: assign a rigid or semi-rigid diaphragm constraint to an area.")]
    public Task<CallToolResult> AssignDiaphragm(string areaName, string diaphragmName, CancellationToken cancellationToken = default) => Execute("assign_diaphragm", async token => { await editing.AssignAreaDiaphragmAsync(areaName, diaphragmName, token); return new { area_name = areaName }; }, cancellationToken);
    [McpServerTool(Name = "assign_pier_label", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: assign a pier label to an area wall object.")]
    public Task<CallToolResult> AssignPierLabel(string areaName, string pierName, CancellationToken cancellationToken = default) => Execute("assign_pier_label", async token => { await editing.AssignAreaPierAsync(areaName, pierName, token); return new { area_name = areaName }; }, cancellationToken);
    [McpServerTool(Name = "assign_spandrel_label", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: assign a spandrel label to an area object.")]
    public Task<CallToolResult> AssignSpandrelLabel(string areaName, string spandrelName, CancellationToken cancellationToken = default) => Execute("assign_spandrel_label", async token => { await editing.AssignAreaSpandrelAsync(areaName, spandrelName, token); return new { area_name = areaName }; }, cancellationToken);
    [McpServerTool(Name = "assign_restraint", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: assign support boundary fixity conditions to a point.")]
    public Task<CallToolResult> AssignRestraint(string pointName, bool[] degreesOfFreedom, CancellationToken cancellationToken = default) => Execute("assign_restraint", async token => { await editing.AssignRestraintAsync(pointName, degreesOfFreedom, token); return new { point_name = pointName }; }, cancellationToken);
    [McpServerTool(Name = "add_load_pattern", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a load pattern with explicit type, selfWeightMultiplier, and optional addAnalysisCase (default true; pass false to suppress auto static load case).")]
    public Task<CallToolResult> AddLoadPattern(string name, string type, double selfWeightMultiplier, bool addAnalysisCase = true, CancellationToken cancellationToken = default) => Execute("add_load_pattern", async token => { await editing.AddLoadPatternAsync(name, type, selfWeightMultiplier, reuseOrUpdateExisting: false, addAnalysisCase: addAnalysisCase, token: token); return new { name, type, self_weight_multiplier = selfWeightMultiplier, add_analysis_case = addAnalysisCase }; }, cancellationToken);
    [McpServerTool(Name = "add_grid_system", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a Cartesian or cylindrical grid system origin and rotation.")]
    public Task<CallToolResult> AddGridSystem(string name, double originXMeters = 0, double originYMeters = 0, double rotationDegrees = 0, CancellationToken cancellationToken = default) => Execute("add_grid_system", async token => { await editing.AddGridSystemAsync(name, originXMeters, originYMeters, rotationDegrees, token); return new { name }; }, cancellationToken);
    [McpServerTool(Name = "add_stories", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define story levels, names, and heights in the new model.")]
    public Task<CallToolResult> AddStories(string[] names, double[] heightsMeters, CancellationToken cancellationToken = default) => Execute("add_stories", async token => { await editing.SetStoriesAsync(names, heightsMeters, token); return new { names }; }, cancellationToken);
    [McpServerTool(Name = "add_load_case", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a linear static analysis load case from a pattern with explicit scaleFactor.")]
    public Task<CallToolResult> AddLoadCase(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) => Execute("add_load_case", async token => { await editing.AddStaticLoadCaseAsync(name, loadPattern, scaleFactor, token); return new { name, load_pattern = loadPattern, scale_factor = scaleFactor }; }, cancellationToken);
    [McpServerTool(Name = "add_load_combo", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: define a load combination from case scale factors.")]
    public Task<CallToolResult> AddLoadCombo(string name, int type, string[] cases, double[] scaleFactors, CancellationToken cancellationToken = default) => Execute("add_load_combo", async token => { await editing.AddLoadCombinationAsync(name, type, cases, scaleFactors, token); return new { name }; }, cancellationToken);
    [McpServerTool(Name = "set_mass_source", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: configure seismic mass source flags, patterns, and multipliers.")]
    public Task<CallToolResult> SetMassSource(bool elementMass, bool additionalMass, bool loadPatterns, string[] patterns, double[] multipliers, CancellationToken cancellationToken = default) => Execute("set_mass_source", async token => { await editing.SetMassSourceAsync(elementMass, additionalMass, loadPatterns, patterns, multipliers, token); return new { updated = true }; }, cancellationToken);
    [McpServerTool(Name = "assign_load", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: assign concentrated point or uniform area loads for a pattern.")]
    public Task<CallToolResult> AssignLoad(string objectType, string objectName, string pattern, double[] forceMomentVector, bool replace = true, CancellationToken cancellationToken = default) => Execute("assign_load", async token =>
    {
        if (objectType.Equals("point", StringComparison.OrdinalIgnoreCase)) { await editing.AssignPointLoadAsync(objectName, pattern, forceMomentVector, replace, token); return new { object_type = "point", object_name = objectName }; }
        if (objectType.Equals("area", StringComparison.OrdinalIgnoreCase)) { await editing.AssignAreaUniformLoadAsync(objectName, pattern, forceMomentVector, replace, token); return new { object_type = "area", object_name = objectName }; }
        throw new EtabsMcpException(ErrorCode.InvalidFilter, "assign_load supports objectType=point or objectType=area.");
    }, cancellationToken);
    [McpServerTool(Name = "save_model_as", ReadOnly = false, OpenWorld = false)]
    [Description("create_model session only: save to a new allowlisted .EDB path, or pass empty/current path to save in-place and preserve solver caches.")]
    public Task<CallToolResult> SaveAs(string? path = null, CancellationToken cancellationToken = default) => Execute("save_model_as", async token =>
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (object)await editing.SaveModelInPlaceAsync(token).ConfigureAwait(false);
        }

        return (object)await editing.SaveAsWithDetailsAsync(path, token).ConfigureAwait(false);
    }, cancellationToken);

    private Task<CallToolResult> Execute<T>(string operation, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken) => executor.ExecuteAsync(operation, async token => { permissions.Demand(PermissionOperation.EditModel); return (object)(await action(token))!; }, cancellationToken);
}
