using EtabsMcp.Domain.Units;

namespace EtabsMcp.Domain.Inspection;

public sealed record PointInfo(string Name, Quantity X, Quantity Y, Quantity Z);
