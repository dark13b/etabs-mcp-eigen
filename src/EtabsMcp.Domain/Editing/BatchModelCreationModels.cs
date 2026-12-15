using System.Text.Json;
using System.Text.Json.Serialization;

namespace EtabsMcp.Domain.Editing;

public enum BatchExecutionStatus
{
    Complete,
    FailedBeforeMutation,
    PartialMutation
}

public sealed record BatchModelOperation(
    string Op,
    string? Name = null,
    string? Type = null,
    string? Target = null,
    string? Ref = null,
    IReadOnlyList<string>? Names = null,
    IReadOnlyList<double>? Values = null,
    IReadOnlyList<bool>? Flags = null,
    int? ComboType = null,
    IReadOnlyList<double>? Xs = null,
    IReadOnlyList<double>? Ys = null,
    IReadOnlyList<double>? Zs = null,
    IReadOnlyList<int>? Grid = null,
    bool? ReuseOrUpdateExisting = null,
    IReadOnlyList<double>? Modifiers = null,
    double? LocalAxisDegrees = null,
    double? UnitWeight = null,
    double? MassDensity = null,
    double? Fc = null,
    bool? IsLightweight = null,
    double? FcsFactor = null,
    double? Fy = null,
    double? Fu = null,
    double? EFy = null,
    double? EFu = null,
    string? ConcreteDesignType = null,
    JsonElement? RebarBeam = null,
    JsonElement? RebarColumn = null,
    JsonElement? Loads = null,
    int? MaxModes = null,
    int? MinModes = null,
    JsonElement? Config = null)
{
    public static BatchModelOperation AddMaterial(
        string name, string type, double elasticModulusKnPerM2, double poissonRatio, double thermalCoefficientPerC) =>
        new("add_material", Name: name, Type: type, Values: [elasticModulusKnPerM2, poissonRatio, thermalCoefficientPerC]);

    public static BatchModelOperation AddFrameSection(
        string name, string material, double depthMeters, double widthMeters) =>
        new("add_frame_section", Name: name, Ref: material, Values: [depthMeters, widthMeters]);

    public static BatchModelOperation AddSlabSection(
        string name, string material, double thicknessMeters, string shellType) =>
        new("add_slab_section", Name: name, Type: shellType, Ref: material, Values: [thicknessMeters]);

    public static BatchModelOperation AddWallSection(
        string name, string material, double thicknessMeters, string shellType) =>
        new("add_wall_section", Name: name, Type: shellType, Ref: material, Values: [thicknessMeters]);

    public static BatchModelOperation AddStories(
        IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters) =>
        new("add_stories", Names: names, Values: heightsMeters);

    public static BatchModelOperation AddPoint(
        string name, double xMeters, double yMeters, double zMeters) =>
        new("add_point", Name: name, Values: [xMeters, yMeters, zMeters]);

    public static BatchModelOperation AddFrame(
        string name, string startPoint, string endPoint, string section) =>
        new("add_frame", Name: name, Ref: section, Names: [startPoint, endPoint]);

    public static BatchModelOperation AddArea(
        string name, IReadOnlyList<string> pointNames, string property) =>
        new("add_area", Name: name, Ref: property, Names: pointNames);

    public static BatchModelOperation AssignRestraint(
        string pointName, IReadOnlyList<bool> degreesOfFreedom) =>
        new("assign_restraint", Target: pointName, Flags: degreesOfFreedom);

    public static BatchModelOperation AddDiaphragm(
        string name, bool semiRigid) =>
        new("add_diaphragm", Name: name, Flags: [semiRigid]);

    public static BatchModelOperation AssignDiaphragm(
        string areaName, string diaphragmName) =>
        new("assign_diaphragm", Target: areaName, Ref: diaphragmName);

    public static BatchModelOperation AddLoadPattern(
        string name, string type, double selfWeightMultiplier) =>
        new("add_load_pattern", Name: name, Type: type, Values: [selfWeightMultiplier]);

    public static BatchModelOperation AddLoadCase(
        string name, string loadPattern, double scaleFactor) =>
        new("add_load_case", Name: name, Ref: loadPattern, Values: [scaleFactor]);

    public static BatchModelOperation AddLoadCombo(
        string name, int comboType, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors) =>
        new("add_load_combo", Name: name, Names: cases, Values: scaleFactors, ComboType: comboType);

    public static BatchModelOperation AssignPointLoad(
        string pointName, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_point_load", Target: pointName, Ref: loadPattern, Values: forceMomentVector, Flags: [replace]);

    public static BatchModelOperation AssignAreaLoad(
        string areaName, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_area_load", Target: areaName, Ref: loadPattern, Values: forceMomentVector, Flags: [replace]);

    public static BatchModelOperation SetMassSource(
        bool elementMass, bool additionalMass, bool includeLoadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers) =>
        new("set_mass_source", Names: patterns, Values: multipliers, Flags: [elementMass, additionalMass, includeLoadPatterns]);

    public static BatchModelOperation AddGridSystem(
        string name, double originXMeters, double originYMeters, double rotationDegrees) =>
        new("add_grid_system", Name: name, Values: [originXMeters, originYMeters, rotationDegrees]);

    public static BatchModelOperation AddPierLabel(string name) =>
        new("add_pier_label", Name: name);

    public static BatchModelOperation AddSpandrelLabel(string name, bool isMultiStory) =>
        new("add_spandrel_label", Name: name, Flags: [isMultiStory]);

    public static BatchModelOperation AssignPierLabel(string areaName, string pierName) =>
        new("assign_pier_label", Target: areaName, Ref: pierName);

    public static BatchModelOperation AssignSpandrelLabel(string areaName, string spandrelName) =>
        new("assign_spandrel_label", Target: areaName, Ref: spandrelName);

    // Wave 18 declarative, bounded, zero-inference batch primitives
    public static BatchModelOperation AddPointGrid(
        string namePrefix, IReadOnlyList<double> xs, IReadOnlyList<double> ys, IReadOnlyList<double> zs) =>
        new("add_point_grid", Name: namePrefix, Xs: xs, Ys: ys, Zs: zs);

    public static BatchModelOperation AddFrameGrid(
        string namePrefix, string orientation, string pointPrefix, string section, int nx, int ny, int zStart, int zEnd) =>
        new("add_frame_grid", Name: namePrefix, Type: orientation, Target: pointPrefix, Ref: section, Grid: [nx, ny, zStart, zEnd]);

    public static BatchModelOperation AddAreaGrid(
        string namePrefix, string pointPrefix, string property, int nx, int ny, int zStart, int zEnd) =>
        new("add_area_grid", Name: namePrefix, Target: pointPrefix, Ref: property, Grid: [nx, ny, zStart, zEnd]);

    public static BatchModelOperation AddFrames(
        string namePrefix, string section, IReadOnlyList<string> pointPairs) =>
        new("add_frames", Name: namePrefix, Ref: section, Names: pointPairs);

    public static BatchModelOperation AssignRestraints(
        IReadOnlyList<string> pointNames, IReadOnlyList<bool> degreesOfFreedom) =>
        new("assign_restraints", Names: pointNames, Flags: degreesOfFreedom);

    public static BatchModelOperation AssignRestraintsGrid(
        string pointPrefix, int nx, int ny, int zStart, int zEnd, IReadOnlyList<bool> degreesOfFreedom) =>
        new("assign_restraints", Target: pointPrefix, Flags: degreesOfFreedom, Grid: [nx, ny, zStart, zEnd]);

    public static BatchModelOperation AssignDiaphragms(
        IReadOnlyList<string> areaNames, string diaphragmName) =>
        new("assign_diaphragms", Ref: diaphragmName, Names: areaNames);

    public static BatchModelOperation AssignDiaphragmsGrid(
        string areaPrefix, int nx, int ny, int zStart, int zEnd, string diaphragmName) =>
        new("assign_diaphragms", Target: areaPrefix, Ref: diaphragmName, Grid: [nx, ny, zStart, zEnd]);

    public static BatchModelOperation AssignPointLoads(
        IReadOnlyList<string> pointNames, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_point_loads", Ref: loadPattern, Names: pointNames, Values: forceMomentVector, Flags: [replace]);

    public static BatchModelOperation AssignPointLoadsGrid(
        string pointPrefix, int nx, int ny, int zStart, int zEnd, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_point_loads", Target: pointPrefix, Ref: loadPattern, Values: forceMomentVector, Flags: [replace], Grid: [nx, ny, zStart, zEnd]);

    public static BatchModelOperation AssignAreaLoads(
        IReadOnlyList<string> areaNames, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_area_loads", Ref: loadPattern, Names: areaNames, Values: forceMomentVector, Flags: [replace]);

    public static BatchModelOperation AssignAreaLoadsGrid(
        string areaPrefix, int nx, int ny, int zStart, int zEnd, string loadPattern, IReadOnlyList<double> forceMomentVector, bool replace = true) =>
        new("assign_area_loads", Target: areaPrefix, Ref: loadPattern, Values: forceMomentVector, Flags: [replace], Grid: [nx, ny, zStart, zEnd]);
}

public sealed record BatchValidationError(
    int StepIndex,
    string Op,
    string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Code = null);

public sealed record BatchAppliedStep(
    int StepIndex,
    string Op,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyName("reused_existing_default")] bool? ReusedExistingDefault = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonPropertyName("updated_existing_default")] bool? UpdatedExistingDefault = null);

public sealed record BatchModelCreationResult(
    BatchExecutionStatus Status,
    int RequestedCount,
    int AppliedCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FailedStepIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FailedExecutionIndex = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FailedOp = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<BatchValidationError>? ValidationErrors = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<BatchAppliedStep>? AppliedSteps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpandedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, int>? CountsByOp = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? RemappedNames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? AppliedStepsOmitted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, IReadOnlyList<string>>? CreatedNamesByOp = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ErrorCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? ReusedExistingDefaults = null);
