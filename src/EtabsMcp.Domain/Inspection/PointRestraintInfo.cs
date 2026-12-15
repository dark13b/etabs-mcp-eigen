namespace EtabsMcp.Domain.Inspection;

public sealed record PointRestraintInfo(
    string PointName,
    bool TranslationX,
    bool TranslationY,
    bool TranslationZ,
    bool RotationX,
    bool RotationY,
    bool RotationZ);
