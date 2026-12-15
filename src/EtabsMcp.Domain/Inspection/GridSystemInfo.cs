using EtabsMcp.Domain.Units;

namespace EtabsMcp.Domain.Inspection;

public sealed record GridLineInfo(
    string Id,
    string LineType,
    Quantity? Ordinate,
    Quantity? X1,
    Quantity? Y1,
    Quantity? X2,
    Quantity? Y2,
    string BubbleLocation,
    bool Visible);

public sealed record GridSystemInfo(
    string Name,
    Quantity OriginX,
    Quantity OriginY,
    double RotationDegrees,
    IReadOnlyList<GridLineInfo>? XLines = null,
    IReadOnlyList<GridLineInfo>? YLines = null,
    IReadOnlyList<GridLineInfo>? GeneralLines = null,
    Quantity? BubbleSize = null);
