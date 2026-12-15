using EtabsMcp.Domain.Units;

namespace EtabsMcp.Domain.Inspection;

public sealed record StoryInfo(
    string Name,
    Quantity Elevation,
    Quantity Height,
    bool IsMasterStory,
    string? SimilarToStory);
