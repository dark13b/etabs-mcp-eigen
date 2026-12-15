using System.Text.Json.Serialization;
using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Domain.Inspection;

public sealed record FrameSectionInfo(
    string Name,
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Material = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? DepthT3 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? WidthT2 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? Tf = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? Tw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? Area = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? I22 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? I33 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CanonicalValue? TorsionJ = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ConcreteRebarDesignType? ConcreteDesignType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FrameSectionRebarSummary? RebarSummary = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FrameSectionStiffnessModifiers? Modifiers = null);
