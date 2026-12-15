using System.Text.Json.Serialization;
using EtabsMcp.Domain.Editing;

namespace EtabsMcp.Domain.Inspection;

public sealed record AreaInfo(
    string Name,
    IReadOnlyList<string> PointNames,
    string Property,
    string Label,
    string Story,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? IsOpening = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpringAssignment = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AreaStiffnessModifiers? Modifiers = null);
