using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Domain.Analysis;

public sealed record BaseReactionResult(
    string Case,
    string StepType,
    double StepNumber,
    CanonicalValue Fx,
    CanonicalValue Fy,
    CanonicalValue Fz,
    CanonicalValue Mx,
    CanonicalValue My,
    CanonicalValue Mz,
    CanonicalValue CentroidX,
    CanonicalValue CentroidY,
    CanonicalValue CentroidZ);

public sealed record JointDisplacementResult(
    string ObjectName,
    string ElementName,
    string Case,
    string StepType,
    double StepNumber,
    CanonicalValue U1,
    CanonicalValue U2,
    CanonicalValue U3,
    CanonicalValue R1,
    CanonicalValue R2,
    CanonicalValue R3);

public sealed record JointReactionResult(string ObjectName, string ElementName, string Case, string StepType, double StepNumber,
    CanonicalValue F1, CanonicalValue F2, CanonicalValue F3, CanonicalValue M1, CanonicalValue M2, CanonicalValue M3);

public sealed record FrameForceResult(string ObjectName, CanonicalValue ObjectStation, string ElementName, CanonicalValue ElementStation,
    string Case, string StepType, double StepNumber, CanonicalValue P, CanonicalValue V2, CanonicalValue V3,
    CanonicalValue T, CanonicalValue M2, CanonicalValue M3);

public sealed record AreaForceResult(
    string ObjectName,
    string ElementName,
    string PointElementName,
    string Case,
    string StepType,
    double StepNumber,
    CanonicalValue F11,
    CanonicalValue F22,
    CanonicalValue F12,
    CanonicalValue FMax,
    CanonicalValue FMin,
    CanonicalValue FAngle,
    CanonicalValue FVm,
    CanonicalValue M11,
    CanonicalValue M22,
    CanonicalValue M12,
    CanonicalValue MMax,
    CanonicalValue MMin,
    CanonicalValue MAngle,
    CanonicalValue V13,
    CanonicalValue V23,
    CanonicalValue VMax,
    CanonicalValue VAngle);

public sealed record ShellStressResult(
    string ObjectName,
    string ElementName,
    string PointElementName,
    string Case,
    string StepType,
    double StepNumber,
    CanonicalValue S11Top,
    CanonicalValue S22Top,
    CanonicalValue S12Top,
    CanonicalValue SMaxTop,
    CanonicalValue SMinTop,
    CanonicalValue SAngleTop,
    CanonicalValue SVmTop,
    CanonicalValue S11Bottom,
    CanonicalValue S22Bottom,
    CanonicalValue S12Bottom,
    CanonicalValue SMaxBottom,
    CanonicalValue SMinBottom,
    CanonicalValue SAngleBottom,
    CanonicalValue SVmBottom,
    CanonicalValue S13Average,
    CanonicalValue S23Average,
    CanonicalValue SMaxAverage,
    CanonicalValue SAngleAverage);

public sealed record PierForceResult(
    string Story,
    string Label,
    string Case,
    string Location,
    CanonicalValue P,
    CanonicalValue V2,
    CanonicalValue V3,
    CanonicalValue T,
    CanonicalValue M2,
    CanonicalValue M3);

public sealed record SpandrelForceResult(
    string Story,
    string Label,
    string Case,
    string Location,
    CanonicalValue P,
    CanonicalValue V2,
    CanonicalValue V3,
    CanonicalValue T,
    CanonicalValue M2,
    CanonicalValue M3);

public sealed record StoryDriftResult(string Story, string Case, string StepType, double StepNumber, string Direction,
    double DriftRatio, string Label, CanonicalValue X, CanonicalValue Y, CanonicalValue Z);

public sealed record ModalParticipationResult(string Case, string StepType, double Mode, CanonicalValue Period,
    double Ux, double Uy, double Uz, double SumUx, double SumUy, double SumUz,
    double Rx, double Ry, double Rz, double SumRx, double SumRy, double SumRz);

public sealed record SteelDesignSummary(
    string FrameName,
    string DesignOrientation,
    string DesignSection,
    string Status,
    string GoverningPmmCombo,
    CanonicalValue PmmRatio,
    CanonicalValue AxialRatio,
    CanonicalValue MajorMomentRatio,
    CanonicalValue MinorMomentRatio,
    string GoverningMajorShearCombo,
    CanonicalValue MajorShearRatio,
    string GoverningMinorShearCombo,
    CanonicalValue MinorShearRatio,
    bool RequiresEngineerReview);

public sealed record ConcreteBeamDesignSummary(
    string FrameName,
    CanonicalValue Location,
    string TopCombo,
    CanonicalValue TopArea,
    CanonicalValue TopAreaRequired,
    CanonicalValue TopAreaMinimum,
    CanonicalValue TopAreaProvided,
    string BottomCombo,
    CanonicalValue BottomArea,
    CanonicalValue BottomAreaRequired,
    CanonicalValue BottomAreaMinimum,
    CanonicalValue BottomAreaProvided,
    string MajorShearCombo,
    CanonicalValue MajorShearArea,
    CanonicalValue MajorShearAreaRequired,
    CanonicalValue MajorShearAreaMinimum,
    CanonicalValue MajorShearAreaProvided,
    string TorsionLongitudinalCombo,
    CanonicalValue TorsionLongitudinalArea,
    string TorsionTotalCombo,
    CanonicalValue TorsionTotalArea,
    string ErrorSummary,
    string WarningSummary,
    bool RequiresEngineerReview);

public sealed record ConcreteColumnDesignSummary(
    string FrameName,
    int DesignOption,
    CanonicalValue Location,
    string GoverningPmmCombo,
    CanonicalValue PmmArea,
    CanonicalValue PmmRatio,
    string GoverningMajorShearCombo,
    CanonicalValue MajorShearArea,
    string GoverningMinorShearCombo,
    CanonicalValue MinorShearArea,
    string ErrorSummary,
    string WarningSummary,
    bool RequiresEngineerReview);
