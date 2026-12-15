using System.Globalization;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Wave 17 retrieval strategies evaluated for numerical and engineering parity against Strategy A.
/// </summary>
public enum BulkComStrategy
{
    StrategyA_Targeted = 0,
    StrategyB_BulkNative = 1,
    StrategyC_DatabaseTables = 2,
    StrategyD_Hybrid = 3
}

/// <summary>
/// Pre-test engineering acceptance tolerances for Bulk COM parity verification.
/// Documented in <c>BULK_COM_PARITY_TOLERANCES.md</c> prior to live execution.
/// </summary>
public sealed record BulkComParityTolerances(
    double RelativeTolerance = 1e-9,
    double ZeroAbsoluteToleranceMeters = 1e-9,
    double ImperialAbsoluteToleranceMeters = 1e-8,
    double AngleToleranceDegrees = 1e-6,
    double ScalarZeroAbsoluteTolerance = 1e-12)
{
    public static BulkComParityTolerances StrictDefault { get; } = new();

    public static BulkComParityTolerances ImperialRoundTrip { get; } = new(
        RelativeTolerance: 1e-9,
        ZeroAbsoluteToleranceMeters: 1e-8,
        ImperialAbsoluteToleranceMeters: 1e-8,
        AngleToleranceDegrees: 1e-6,
        ScalarZeroAbsoluteTolerance: 1e-12);
}

public sealed record BulkComParityViolation(
    string Category,
    string ObjectId,
    string Field,
    string BaselineValue,
    string CandidateValue,
    string Reason);

public sealed record BulkComParityReport(
    string ModelArchetype,
    BulkComStrategy BaselineStrategy,
    BulkComStrategy CandidateStrategy,
    BulkComParityTolerances Tolerances,
    IReadOnlyList<BulkComParityViolation> Violations)
{
    public bool IsMatch => Violations.Count == 0;

    public void AssertParity()
    {
        if (IsMatch) return;

        var preview = string.Join(
            Environment.NewLine,
            Violations.Take(20).Select(v =>
                $"  [{v.Category}] {v.ObjectId}.{v.Field}: baseline='{v.BaselineValue}' vs candidate='{v.CandidateValue}' ({v.Reason})"));
        var suffix = Violations.Count > 20 ? $"{Environment.NewLine}  ... and {Violations.Count - 20} more violation(s)." : string.Empty;
        throw new Xunit.Sdk.XunitException(
            $"Bulk COM engineering parity FAILED for '{ModelArchetype}' ({BaselineStrategy} vs {CandidateStrategy}) with {Violations.Count} violation(s):{Environment.NewLine}{preview}{suffix}");
    }
}

/// <summary>
/// Fail-closed parity comparator verifying Strategy B/C/D outputs against Strategy A baseline
/// across object counts, identities, geometry, connectivity, sections, materials, loads,
/// coordinate systems, local axes, canonical units, and numerical values.
/// </summary>
public static class BulkComParityVerifier
{
    public static BulkComParityReport CompareSnapshots(
        string modelArchetype,
        ModelInspectionSnapshot baseline,
        ModelInspectionSnapshot candidate,
        BulkComStrategy candidateStrategy,
        BulkComParityTolerances? tolerances = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        var tol = tolerances ?? BulkComParityTolerances.StrictDefault;
        var violations = new List<BulkComParityViolation>();

        CompareUnits(baseline.PresentUnits, candidate.PresentUnits, violations);
        CompareCounts(baseline.Counts, candidate.Counts, violations);
        CompareStories(baseline.Stories, candidate.Stories, tol, violations);
        ComparePoints(baseline.Points ?? [], candidate.Points ?? [], tol, violations);
        CompareRestraints(baseline.Restraints ?? [], candidate.Restraints ?? [], violations);
        CompareFrames(baseline.Frames ?? [], candidate.Frames ?? [], violations);
        CompareAreas(baseline.Areas ?? [], candidate.Areas ?? [], violations);
        CompareLinks(baseline.Links ?? [], candidate.Links ?? [], violations);
        CompareGridSystems(baseline.GridSystems ?? [], candidate.GridSystems ?? [], tol, violations);
        CompareFrameSections(baseline.FrameSections ?? [], candidate.FrameSections ?? [], violations);
        CompareNamedTypes("Materials", baseline.Materials ?? [], candidate.Materials ?? [], violations);
        CompareNamedTypes("AreaSections", baseline.AreaSections ?? [], candidate.AreaSections ?? [], violations);
        CompareNamedTypes("LinkProperties", baseline.LinkProperties ?? [], candidate.LinkProperties ?? [], violations);
        CompareLoadPatterns(baseline.LoadPatterns ?? [], candidate.LoadPatterns ?? [], violations);
        CompareNamedTypes("LoadCases", baseline.LoadCases ?? [], candidate.LoadCases ?? [], violations);
        CompareNamedTypes("LoadCombinations", baseline.LoadCombinations ?? [], candidate.LoadCombinations ?? [], violations);
        CompareNamedTypes("Groups", baseline.Groups ?? [], candidate.Groups ?? [], violations);
        CompareDiaphragms(baseline.Diaphragms ?? [], candidate.Diaphragms ?? [], violations);
        CompareNamedTypes("PierLabels", baseline.PierLabels ?? [], candidate.PierLabels ?? [], violations);
        CompareNamedTypes("SpandrelLabels", baseline.SpandrelLabels ?? [], candidate.SpandrelLabels ?? [], violations);
        CompareMassSource(baseline.MassSource, candidate.MassSource, tol, violations);
        CompareDesignPreferences(baseline.DesignPreferences, candidate.DesignPreferences, violations);
        CompareObjectDetails(baseline.ObjectDetails ?? [], candidate.ObjectDetails ?? [], tol, violations);
        CompareLoadAssignments(baseline.LoadAssignments ?? [], candidate.LoadAssignments ?? [], tol, violations);

        return new BulkComParityReport(
            modelArchetype,
            BulkComStrategy.StrategyA_Targeted,
            candidateStrategy,
            tol,
            violations);
    }

    /// <summary>
    /// Fail-closed guard for raw bulk OAPI array payloads: throws <see cref="EtabsMcpException"/>
    /// instead of silently truncating, skipping, or substituting defaults when arrays are incomplete.
    /// </summary>
    public static void ValidateBulkPayloadCompleteness(
        string apiName,
        int reportedCount,
        params (string ArrayName, int Length)[] arrays)
    {
        if (reportedCount < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"{apiName} returned negative count {reportedCount}.");
        }

        foreach (var (arrayName, length) in arrays)
        {
            if (length < reportedCount)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"{apiName} returned incomplete bulk array '{arrayName}': length {length} < reported count {reportedCount}.");
            }
        }
    }

    private static void CompareUnits(PresentUnitSystem b, PresentUnitSystem c, List<BulkComParityViolation> v)
    {
        CheckOrdinal("Units", "PresentUnits", "Force", b.Force, c.Force, v);
        CheckOrdinal("Units", "PresentUnits", "Length", b.Length, c.Length, v);
        CheckOrdinal("Units", "PresentUnits", "Temperature", b.Temperature, c.Temperature, v);
    }

    private static void CompareCounts(ModelObjectCounts b, ModelObjectCounts c, List<BulkComParityViolation> v)
    {
        if (b.Stories != c.Stories) v.Add(new("Counts", "Model", "Stories", b.Stories.ToString(), c.Stories.ToString(), "Exact count mismatch"));
        if (b.Points != c.Points) v.Add(new("Counts", "Model", "Points", b.Points.ToString(), c.Points.ToString(), "Exact count mismatch"));
        if (b.Frames != c.Frames) v.Add(new("Counts", "Model", "Frames", b.Frames.ToString(), c.Frames.ToString(), "Exact count mismatch"));
        if (b.Areas != c.Areas) v.Add(new("Counts", "Model", "Areas", b.Areas.ToString(), c.Areas.ToString(), "Exact count mismatch"));
    }

    private static void CompareStories(IReadOnlyList<StoryInfo> baseline, IReadOnlyList<StoryInfo> candidate, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        CompareByKey("Stories", baseline, candidate, s => s.Name, (b, c) =>
        {
            CheckQuantity("Stories", b.Name, "Elevation", b.Elevation, c.Elevation, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            CheckQuantity("Stories", b.Name, "Height", b.Height, c.Height, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            if (b.IsMasterStory != c.IsMasterStory)
                v.Add(new("Stories", b.Name, "IsMasterStory", b.IsMasterStory.ToString(), c.IsMasterStory.ToString(), "Boolean mismatch"));
            CheckOrdinal("Stories", b.Name, "SimilarToStory", b.SimilarToStory, c.SimilarToStory, v);
        }, v);
    }

    private static void ComparePoints(IReadOnlyList<PointInfo> baseline, IReadOnlyList<PointInfo> candidate, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        CompareByKey("Points", baseline, candidate, p => p.Name, (b, c) =>
        {
            CheckQuantity("Points", b.Name, "X", b.X, c.X, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            CheckQuantity("Points", b.Name, "Y", b.Y, c.Y, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            CheckQuantity("Points", b.Name, "Z", b.Z, c.Z, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
        }, v);
    }

    private static void CompareRestraints(IReadOnlyList<PointRestraintInfo> baseline, IReadOnlyList<PointRestraintInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("Restraints", baseline, candidate, r => r.PointName, (b, c) =>
        {
            if (b.TranslationX != c.TranslationX) v.Add(new("Restraints", b.PointName, "UX", b.TranslationX.ToString(), c.TranslationX.ToString(), "DOF restraint mismatch"));
            if (b.TranslationY != c.TranslationY) v.Add(new("Restraints", b.PointName, "UY", b.TranslationY.ToString(), c.TranslationY.ToString(), "DOF restraint mismatch"));
            if (b.TranslationZ != c.TranslationZ) v.Add(new("Restraints", b.PointName, "UZ", b.TranslationZ.ToString(), c.TranslationZ.ToString(), "DOF restraint mismatch"));
            if (b.RotationX != c.RotationX) v.Add(new("Restraints", b.PointName, "RX", b.RotationX.ToString(), c.RotationX.ToString(), "DOF restraint mismatch"));
            if (b.RotationY != c.RotationY) v.Add(new("Restraints", b.PointName, "RY", b.RotationY.ToString(), c.RotationY.ToString(), "DOF restraint mismatch"));
            if (b.RotationZ != c.RotationZ) v.Add(new("Restraints", b.PointName, "RZ", b.RotationZ.ToString(), c.RotationZ.ToString(), "DOF restraint mismatch"));
        }, v);
    }

    private static void CompareFrames(IReadOnlyList<FrameInfo> baseline, IReadOnlyList<FrameInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("Frames", baseline, candidate, f => f.Name, (b, c) =>
        {
            CheckOrdinal("Frames", b.Name, "StartPoint", b.StartPoint, c.StartPoint, v);
            CheckOrdinal("Frames", b.Name, "EndPoint", b.EndPoint, c.EndPoint, v);
            CheckOrdinal("Frames", b.Name, "Section", b.Section, c.Section, v);
            CheckOrdinal("Frames", b.Name, "AutoSelectSection", b.AutoSelectSection, c.AutoSelectSection, v);
        }, v);
    }

    private static void CompareAreas(IReadOnlyList<AreaInfo> baseline, IReadOnlyList<AreaInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("Areas", baseline, candidate, a => a.Name, (b, c) =>
        {
            // Area vertex order is engineering-critical: reversing vertex winding flips local axis 3 normal.
            if (b.PointNames.Count != c.PointNames.Count || !b.PointNames.SequenceEqual(c.PointNames, StringComparer.Ordinal))
            {
                v.Add(new("Areas", b.Name, "PointNames", string.Join(",", b.PointNames), string.Join(",", c.PointNames),
                    "Area connectivity or polygon winding order mismatch"));
            }
            CheckOrdinal("Areas", b.Name, "Property", b.Property, c.Property, v);
            CheckOrdinal("Areas", b.Name, "Label", b.Label, c.Label, v);
            CheckOrdinal("Areas", b.Name, "Story", b.Story, c.Story, v);
        }, v);
    }

    private static void CompareLinks(IReadOnlyList<LinkInfo> baseline, IReadOnlyList<LinkInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("Links", baseline, candidate, l => l.Name, (b, c) =>
        {
            CheckOrdinal("Links", b.Name, "StartPoint", b.StartPoint, c.StartPoint, v);
            CheckOrdinal("Links", b.Name, "EndPoint", b.EndPoint, c.EndPoint, v);
            CheckOrdinal("Links", b.Name, "Property", b.Property, c.Property, v);
        }, v);
    }

    private static void CompareGridSystems(IReadOnlyList<GridSystemInfo> baseline, IReadOnlyList<GridSystemInfo> candidate, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        CompareByKey("GridSystems", baseline, candidate, g => g.Name, (b, c) =>
        {
            CheckQuantity("GridSystems", b.Name, "OriginX", b.OriginX, c.OriginX, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            CheckQuantity("GridSystems", b.Name, "OriginY", b.OriginY, c.OriginY, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            CheckAngle("GridSystems", b.Name, "RotationDegrees", b.RotationDegrees, c.RotationDegrees, tol.AngleToleranceDegrees, v);
        }, v);
    }

    private static void CompareFrameSections(IReadOnlyList<FrameSectionInfo> baseline, IReadOnlyList<FrameSectionInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("FrameSections", baseline, candidate, s => s.Name, (b, c) =>
        {
            CheckOrdinal("FrameSections", b.Name, "Type", b.Type, c.Type, v);
        }, v);
    }

    private static void CompareNamedTypes(string category, IReadOnlyList<NamedTypeInfo> baseline, IReadOnlyList<NamedTypeInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey(category, baseline, candidate, item => item.Name, (b, c) =>
        {
            CheckOrdinal(category, b.Name, "Type", b.Type, c.Type, v);
            if (b.Subtype != c.Subtype)
                v.Add(new(category, b.Name, "Subtype", b.Subtype?.ToString() ?? "<null>", c.Subtype?.ToString() ?? "<null>", "Subtype mismatch"));
        }, v);
    }

    private static void CompareLoadPatterns(IReadOnlyList<LoadPatternInfo> baseline, IReadOnlyList<LoadPatternInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("LoadPatterns", baseline, candidate, p => p.Name, (b, c) =>
        {
            CheckOrdinal("LoadPatterns", b.Name, "Type", b.Type, c.Type, v);
        }, v);
    }

    private static void CompareDiaphragms(IReadOnlyList<DiaphragmInfo> baseline, IReadOnlyList<DiaphragmInfo> candidate, List<BulkComParityViolation> v)
    {
        CompareByKey("Diaphragms", baseline, candidate, d => d.Name, (b, c) =>
        {
            if (b.IsSemiRigid != c.IsSemiRigid)
                v.Add(new("Diaphragms", b.Name, "IsSemiRigid", b.IsSemiRigid.ToString(), c.IsSemiRigid.ToString(), "Diaphragm rigidity mismatch"));
        }, v);
    }

    private static void CompareObjectDetails(IReadOnlyList<ObjectDetailsInfo> baseline, IReadOnlyList<ObjectDetailsInfo> candidate, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        CompareByKey("ObjectDetails", baseline, candidate, d => $"{d.ObjectType}:{d.Name}", (b, c) =>
        {
            var id = $"{b.ObjectType}:{b.Name}";
            CheckOrdinal("ObjectDetails", id, "Label", b.Label, c.Label, v);
            CheckOrdinal("ObjectDetails", id, "Story", b.Story, c.Story, v);
            if (b.UsesAdvancedLocalAxes != c.UsesAdvancedLocalAxes)
                v.Add(new("ObjectDetails", id, "UsesAdvancedLocalAxes", b.UsesAdvancedLocalAxes.ToString(), c.UsesAdvancedLocalAxes.ToString(), "Advanced local axes flag mismatch"));

            if (b.LocalAxesDegrees.Count != c.LocalAxesDegrees.Count)
            {
                v.Add(new("ObjectDetails", id, "LocalAxesDegrees.Count", b.LocalAxesDegrees.Count.ToString(), c.LocalAxesDegrees.Count.ToString(), "Local axis angle vector length mismatch"));
            }
            else
            {
                for (var i = 0; i < b.LocalAxesDegrees.Count; i++)
                {
                    CheckAngle("ObjectDetails", id, $"LocalAxesDegrees[{i}]", b.LocalAxesDegrees[i], c.LocalAxesDegrees[i], tol.AngleToleranceDegrees, v);
                }
            }

            CheckOrdinal("ObjectDetails", id, "Diaphragm", b.Diaphragm, c.Diaphragm, v);
            CheckOrdinal("ObjectDetails", id, "PierLabel", b.PierLabel, c.PierLabel, v);
            CheckOrdinal("ObjectDetails", id, "SpandrelLabel", b.SpandrelLabel, c.SpandrelLabel, v);

            if (b.Modifiers.Count != c.Modifiers.Count)
            {
                v.Add(new("ObjectDetails", id, "Modifiers.Count", b.Modifiers.Count.ToString(), c.Modifiers.Count.ToString(), "Stiffness modifier array length mismatch"));
            }
            else
            {
                for (var i = 0; i < b.Modifiers.Count; i++)
                {
                    CheckScalar("ObjectDetails", id, $"Modifiers[{i}]", b.Modifiers[i], c.Modifiers[i], tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);
                }
            }

            CompareReleases(id, b.Releases, c.Releases, tol, v);
            CompareEndOffsets(id, b.EndOffsets, c.EndOffsets, tol, v);
        }, v);
    }

    private static void CompareReleases(string id, FrameReleaseInfo? b, FrameReleaseInfo? c, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        if (b is null && c is null) return;
        if (b is null || c is null)
        {
            v.Add(new("ObjectDetails", id, "Releases", b is null ? "<null>" : "present", c is null ? "<null>" : "present", "Release presence mismatch"));
            return;
        }

        if (!b.Start.SequenceEqual(c.Start))
            v.Add(new("ObjectDetails", id, "Releases.Start", string.Join(",", b.Start), string.Join(",", c.Start), "Start release flags mismatch"));
        if (!b.End.SequenceEqual(c.End))
            v.Add(new("ObjectDetails", id, "Releases.End", string.Join(",", b.End), string.Join(",", c.End), "End release flags mismatch"));

        if (b.PartialFixityStart.Count != c.PartialFixityStart.Count)
            v.Add(new("ObjectDetails", id, "Releases.PartialFixityStart.Count", b.PartialFixityStart.Count.ToString(), c.PartialFixityStart.Count.ToString(), "Partial fixity start length mismatch"));
        else
            for (var i = 0; i < b.PartialFixityStart.Count; i++)
                CheckScalar("ObjectDetails", id, $"Releases.PartialFixityStart[{i}]", b.PartialFixityStart[i], c.PartialFixityStart[i], tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);

        if (b.PartialFixityEnd.Count != c.PartialFixityEnd.Count)
            v.Add(new("ObjectDetails", id, "Releases.PartialFixityEnd.Count", b.PartialFixityEnd.Count.ToString(), c.PartialFixityEnd.Count.ToString(), "Partial fixity end length mismatch"));
        else
            for (var i = 0; i < b.PartialFixityEnd.Count; i++)
                CheckScalar("ObjectDetails", id, $"Releases.PartialFixityEnd[{i}]", b.PartialFixityEnd[i], c.PartialFixityEnd[i], tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);
    }

    private static void CompareEndOffsets(string id, FrameEndOffsetInfo? b, FrameEndOffsetInfo? c, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        if (b is null && c is null) return;
        if (b is null || c is null)
        {
            v.Add(new("ObjectDetails", id, "EndOffsets", b is null ? "<null>" : "present", c is null ? "<null>" : "present", "End offset presence mismatch"));
            return;
        }

        if (b.IsAutomatic != c.IsAutomatic)
            v.Add(new("ObjectDetails", id, "EndOffsets.IsAutomatic", b.IsAutomatic.ToString(), c.IsAutomatic.ToString(), "Automatic offset flag mismatch"));
        CheckQuantity("ObjectDetails", id, "EndOffsets.StartLength", b.StartLength, c.StartLength, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
        CheckQuantity("ObjectDetails", id, "EndOffsets.EndLength", b.EndLength, c.EndLength, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
        CheckScalar("ObjectDetails", id, "EndOffsets.RigidZoneFactor", b.RigidZoneFactor, c.RigidZoneFactor, tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);
    }

    private static void CompareMassSource(MassSourceInfo? b, MassSourceInfo? c, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        if (b is null && c is null) return;
        if (b is null || c is null)
        {
            v.Add(new("MassSource", "Model", "MassSource", b is null ? "<null>" : "present", c is null ? "<null>" : "present", "MassSource presence mismatch"));
            return;
        }

        if (b.IncludeElementSelfMass != c.IncludeElementSelfMass)
            v.Add(new("MassSource", "Model", "IncludeElementSelfMass", b.IncludeElementSelfMass.ToString(), c.IncludeElementSelfMass.ToString(), "Boolean mismatch"));
        if (b.IncludeAdditionalMass != c.IncludeAdditionalMass)
            v.Add(new("MassSource", "Model", "IncludeAdditionalMass", b.IncludeAdditionalMass.ToString(), c.IncludeAdditionalMass.ToString(), "Boolean mismatch"));
        if (b.IncludeLoadPatterns != c.IncludeLoadPatterns)
            v.Add(new("MassSource", "Model", "IncludeLoadPatterns", b.IncludeLoadPatterns.ToString(), c.IncludeLoadPatterns.ToString(), "Boolean mismatch"));

        CompareByKey("MassSourcePatterns", b.LoadPatterns, c.LoadPatterns, p => p.Name, (bp, cp) =>
        {
            CheckScalar("MassSourcePatterns", bp.Name, "Multiplier", bp.Multiplier, cp.Multiplier, tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);
        }, v);
    }

    private static void CompareDesignPreferences(DesignPreferencesInfo? b, DesignPreferencesInfo? c, List<BulkComParityViolation> v)
    {
        if (b is null && c is null) return;
        if (b is null || c is null)
        {
            v.Add(new("DesignPreferences", "Model", "DesignPreferences", b is null ? "<null>" : "present", c is null ? "<null>" : "present", "DesignPreferences presence mismatch"));
            return;
        }

        CheckOrdinal("DesignPreferences", "Model", "ConcreteCode", b.ConcreteCode, c.ConcreteCode, v);
        CheckOrdinal("DesignPreferences", "Model", "SteelCode", b.SteelCode, c.SteelCode, v);
        CheckOrdinal("DesignPreferences", "Model", "CompositeBeamCode", b.CompositeBeamCode, c.CompositeBeamCode, v);
        CheckOrdinal("DesignPreferences", "Model", "CompositeColumnCode", b.CompositeColumnCode, c.CompositeColumnCode, v);
    }

    private static void CompareLoadAssignments(IReadOnlyList<LoadAssignmentInfo> baseline, IReadOnlyList<LoadAssignmentInfo> candidate, BulkComParityTolerances tol, List<BulkComParityViolation> v)
    {
        if (baseline.Count != candidate.Count)
        {
            v.Add(new("LoadAssignments", "Collection", "Count", baseline.Count.ToString(), candidate.Count.ToString(), "Exact load assignment count mismatch"));
        }

        static string LoadKey(LoadAssignmentInfo l) =>
            $"{l.ObjectType}|{l.ObjectName}|{l.Pattern}|{l.LoadType}|{l.CoordinateSystem}|{l.Direction?.ToString(CultureInfo.InvariantCulture) ?? ""}|{l.RelativeStart?.ToString("G9", CultureInfo.InvariantCulture) ?? ""}|{l.RelativeEnd?.ToString("G9", CultureInfo.InvariantCulture) ?? ""}";

        CompareByKey("LoadAssignments", baseline, candidate, LoadKey, (b, c) =>
        {
            var id = LoadKey(b);
            if (b.Components.Count != c.Components.Count)
            {
                v.Add(new("LoadAssignments", id, "Components.Count", b.Components.Count.ToString(), c.Components.Count.ToString(), "Load component count mismatch"));
            }

            foreach (var (compName, bVal) in b.Components)
            {
                if (!c.Components.TryGetValue(compName, out var cVal))
                {
                    v.Add(new("LoadAssignments", id, $"Components[{compName}]", $"{bVal.Value} {bVal.Unit}", "<missing>", "Missing load component"));
                    continue;
                }

                CheckCanonicalValue("LoadAssignments", id, $"Components[{compName}]", bVal, cVal, tol.RelativeTolerance, tol.ScalarZeroAbsoluteTolerance, v);
            }

            if (b.AbsoluteStart is not null || c.AbsoluteStart is not null)
            {
                if (b.AbsoluteStart is null || c.AbsoluteStart is null)
                    v.Add(new("LoadAssignments", id, "AbsoluteStart", b.AbsoluteStart?.ToString() ?? "<null>", c.AbsoluteStart?.ToString() ?? "<null>", "AbsoluteStart presence mismatch"));
                else
                    CheckCanonicalValue("LoadAssignments", id, "AbsoluteStart", b.AbsoluteStart, c.AbsoluteStart, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            }

            if (b.AbsoluteEnd is not null || c.AbsoluteEnd is not null)
            {
                if (b.AbsoluteEnd is null || c.AbsoluteEnd is null)
                    v.Add(new("LoadAssignments", id, "AbsoluteEnd", b.AbsoluteEnd?.ToString() ?? "<null>", c.AbsoluteEnd?.ToString() ?? "<null>", "AbsoluteEnd presence mismatch"));
                else
                    CheckCanonicalValue("LoadAssignments", id, "AbsoluteEnd", b.AbsoluteEnd, c.AbsoluteEnd, tol.RelativeTolerance, tol.ZeroAbsoluteToleranceMeters, v);
            }
        }, v);
    }

    private static void CompareByKey<T>(
        string category,
        IReadOnlyList<T> baseline,
        IReadOnlyList<T> candidate,
        Func<T, string> keySelector,
        Action<T, T> comparePair,
        List<BulkComParityViolation> v)
    {
        if (baseline.Count != candidate.Count)
        {
            v.Add(new(category, "Collection", "Count", baseline.Count.ToString(), candidate.Count.ToString(), "Exact object count mismatch"));
        }

        var baselineMap = new Dictionary<string, T>(baseline.Count, StringComparer.Ordinal);
        foreach (var item in baseline)
        {
            var key = keySelector(item);
            if (!baselineMap.TryAdd(key, item))
            {
                v.Add(new(category, key, "Identity", "unique", "duplicate", "Duplicate identity in baseline"));
            }
        }

        var candidateMap = new Dictionary<string, T>(candidate.Count, StringComparer.Ordinal);
        foreach (var item in candidate)
        {
            var key = keySelector(item);
            if (!candidateMap.TryAdd(key, item))
            {
                v.Add(new(category, key, "Identity", "unique", "duplicate", "Duplicate identity in candidate bulk output"));
            }
        }

        foreach (var (key, bItem) in baselineMap)
        {
            if (!candidateMap.TryGetValue(key, out var cItem))
            {
                v.Add(new(category, key, "Identity", "present", "<missing>", "Missing object in candidate bulk output"));
                continue;
            }

            comparePair(bItem, cItem);
        }

        foreach (var key in candidateMap.Keys)
        {
            if (!baselineMap.ContainsKey(key))
            {
                v.Add(new(category, key, "Identity", "<missing>", "present", "Unexpected extra object in candidate bulk output"));
            }
        }
    }

    private static void CheckOrdinal(string category, string id, string field, string? b, string? c, List<BulkComParityViolation> v)
    {
        if (!string.Equals(b, c, StringComparison.Ordinal))
        {
            v.Add(new(category, id, field, b ?? "<null>", c ?? "<null>", "Exact ordinal string mismatch"));
        }
    }

    private static void CheckQuantity(string category, string id, string field, Quantity b, Quantity c, double relTol, double absTol, List<BulkComParityViolation> v)
    {
        if (b.Unit != c.Unit)
        {
            v.Add(new(category, id, $"{field}.Unit", b.Unit.ToString(), c.Unit.ToString(), "Engineering unit mismatch"));
            return;
        }

        CheckScalar(category, id, field, b.Value, c.Value, relTol, absTol, v);
    }

    private static void CheckCanonicalValue(string category, string id, string field, CanonicalValue b, CanonicalValue c, double relTol, double absTol, List<BulkComParityViolation> v)
    {
        if (!string.Equals(b.Unit, c.Unit, StringComparison.Ordinal))
        {
            v.Add(new(category, id, $"{field}.Unit", b.Unit, c.Unit, "Canonical unit string mismatch"));
            return;
        }

        CheckScalar(category, id, field, b.Value, c.Value, relTol, absTol, v);
    }

    private static void CheckScalar(string category, string id, string field, double b, double c, double relTol, double absTol, List<BulkComParityViolation> v)
    {
        if (!double.IsFinite(b) || !double.IsFinite(c))
        {
            v.Add(new(category, id, field, b.ToString("R"), c.ToString("R"), "Non-finite (NaN/Infinity) value"));
            return;
        }

        var absErr = Math.Abs(c - b);
        var scale = Math.Abs(b);
        if (scale == 0.0)
        {
            if (absErr > absTol)
            {
                v.Add(new(category, id, field, b.ToString("R"), c.ToString("R"), $"Absolute error {absErr:E3} > {absTol:E3}"));
            }
            return;
        }

        var relErr = absErr / scale;
        if (relErr > relTol && absErr > absTol)
        {
            v.Add(new(category, id, field, b.ToString("R"), c.ToString("R"), $"Relative error {relErr:E3} > {relTol:E3} (abs {absErr:E3})"));
        }
    }

    private static void CheckAngle(string category, string id, string field, double b, double c, double tolDeg, List<BulkComParityViolation> v)
    {
        if (!double.IsFinite(b) || !double.IsFinite(c))
        {
            v.Add(new(category, id, field, b.ToString("R"), c.ToString("R"), "Non-finite angle"));
            return;
        }

        var diff = Math.Abs((c - b) % 360.0);
        if (diff > 180.0) diff = 360.0 - diff;
        if (diff > tolDeg)
        {
            v.Add(new(category, id, field, b.ToString("R"), c.ToString("R"), $"Angle difference {diff:E3} deg > {tolDeg:E3} deg"));
        }
    }
}
