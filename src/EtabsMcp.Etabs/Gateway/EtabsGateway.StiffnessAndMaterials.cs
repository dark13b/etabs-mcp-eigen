using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway : IEtabsStiffnessGateway
{
    internal const double StandardGravityMetersPerSecondSquared = 9.80665;
    internal const double DefaultModifierTolerance = 1e-6;
    internal const double DefaultAngleToleranceDegrees = 1e-6;
    internal const double DefaultMaterialRelativeTolerance = 1e-4;

    // -------------------------------------------------------------------------
    // P0-01: Frame & Area Stiffness Modifiers (GAP-03)
    // -------------------------------------------------------------------------

    public Task<FrameStiffnessModifiers> ReadFrameSectionModifiersAsync(string sectionName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(sectionName, nameof(sectionName));
        return ExecuteModelReadAsync(model => ReadFrameSectionModifiersCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<FrameStiffnessModifierWriteResult> SetFrameSectionModifiersAsync(
        string sectionName,
        FrameStiffnessModifiers modifiers,
        CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(sectionName, nameof(sectionName));
        ArgumentNullException.ThrowIfNull(modifiers);
        var values = modifiers.ToOapiArray();

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("PropFrame.SetModifiers", model.PropFrame.SetModifiers(validatedName, ref values));
            var readback = ReadFrameSectionModifiersCore(model, validatedName);
            return BuildFrameModifierWriteResult(validatedName, "FrameSection", modifiers, readback);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<FrameStiffnessModifiers> ReadFrameObjectModifiersAsync(string frameName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        return ExecuteModelReadAsync(model => ReadFrameObjectModifiersCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<FrameStiffnessModifierWriteResult> SetFrameObjectModifiersAsync(
        string frameName,
        FrameStiffnessModifiers modifiers,
        CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        ArgumentNullException.ThrowIfNull(modifiers);
        var values = modifiers.ToOapiArray();

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("FrameObj.SetModifiers", model.FrameObj.SetModifiers(validatedName, ref values, eItemType.Objects));
            var readback = ReadFrameObjectModifiersCore(model, validatedName);
            return BuildFrameModifierWriteResult(validatedName, "FrameObject", modifiers, readback);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<FrameStiffnessModifierDeleteResult> DeleteFrameObjectModifiersAsync(string frameName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("FrameObj.DeleteModifiers", model.FrameObj.DeleteModifiers(validatedName, eItemType.Objects));
            var readback = ReadFrameObjectModifiersCore(model, validatedName);
            return new FrameStiffnessModifierDeleteResult(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                readback,
                readback.Matches(FrameStiffnessModifiers.Unmodified, DefaultModifierTolerance));
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<EffectiveFrameStiffnessModifiers> ReadEffectiveFrameModifiersAsync(string frameName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        return ExecuteModelReadAsync(model =>
        {
            var sectionName = string.Empty;
            var autoSelect = string.Empty;
            RequireSuccess("FrameObj.GetSection", model.FrameObj.GetSection(validatedName, ref sectionName, ref autoSelect));
            var cleanSection = ModelTextSanitizer.PreserveIdentifier(sectionName);
            if (string.IsNullOrWhiteSpace(cleanSection) || string.Equals(cleanSection, "None", StringComparison.OrdinalIgnoreCase))
            {
                throw new EtabsMcpException(
                    ErrorCode.ObjectNotFound,
                    $"Frame '{validatedName}' has no assigned frame section property.");
            }

            var sectionModifiers = ReadFrameSectionModifiersCore(model, sectionName);
            var objectModifiers = ReadFrameObjectModifiersCore(model, validatedName);
            return ComputeEffectiveFrameModifiers(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                cleanSection,
                sectionModifiers,
                objectModifiers);
        }, isFullSnapshot: false, cancellationToken);
    }

    public Task<AreaStiffnessModifiers> ReadAreaSectionModifiersAsync(string sectionName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(sectionName, nameof(sectionName));
        return ExecuteModelReadAsync(model => ReadAreaSectionModifiersCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<AreaStiffnessModifierWriteResult> SetAreaSectionModifiersAsync(
        string sectionName,
        AreaStiffnessModifiers modifiers,
        CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(sectionName, nameof(sectionName));
        ArgumentNullException.ThrowIfNull(modifiers);
        var values = modifiers.ToOapiArray();

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("PropArea.SetModifiers", model.PropArea.SetModifiers(validatedName, ref values));
            var readback = ReadAreaSectionModifiersCore(model, validatedName);
            return BuildAreaModifierWriteResult(validatedName, "AreaSection", modifiers, readback);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AreaStiffnessModifiers> ReadAreaObjectModifiersAsync(string areaName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(areaName, nameof(areaName));
        return ExecuteModelReadAsync(model => ReadAreaObjectModifiersCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<AreaStiffnessModifierWriteResult> SetAreaObjectModifiersAsync(
        string areaName,
        AreaStiffnessModifiers modifiers,
        CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(areaName, nameof(areaName));
        ArgumentNullException.ThrowIfNull(modifiers);
        var values = modifiers.ToOapiArray();

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("AreaObj.SetModifiers", model.AreaObj.SetModifiers(validatedName, ref values, eItemType.Objects));
            var readback = ReadAreaObjectModifiersCore(model, validatedName);
            return BuildAreaModifierWriteResult(validatedName, "AreaObject", modifiers, readback);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<AreaStiffnessModifierDeleteResult> DeleteAreaObjectModifiersAsync(string areaName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(areaName, nameof(areaName));
        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("AreaObj.DeleteModifiers", model.AreaObj.DeleteModifiers(validatedName, eItemType.Objects));
            var readback = ReadAreaObjectModifiersCore(model, validatedName);
            return new AreaStiffnessModifierDeleteResult(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                readback,
                readback.Matches(AreaStiffnessModifiers.Unmodified, DefaultModifierTolerance));
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    public Task<EffectiveAreaStiffnessModifiers> ReadEffectiveAreaModifiersAsync(string areaName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(areaName, nameof(areaName));
        return ExecuteModelReadAsync(model =>
        {
            var sectionName = string.Empty;
            RequireSuccess("AreaObj.GetProperty", model.AreaObj.GetProperty(validatedName, ref sectionName));
            var cleanSection = ModelTextSanitizer.PreserveIdentifier(sectionName);
            if (string.IsNullOrWhiteSpace(cleanSection) || string.Equals(cleanSection, "None", StringComparison.OrdinalIgnoreCase))
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidFilter,
                    $"Area '{validatedName}' has no assigned section property ('None'); it may be an opening.");
            }

            var sectionModifiers = ReadAreaSectionModifiersCore(model, sectionName);
            var objectModifiers = ReadAreaObjectModifiersCore(model, validatedName);
            return ComputeEffectiveAreaModifiers(
                ModelTextSanitizer.PreserveIdentifier(validatedName),
                cleanSection,
                sectionModifiers,
                objectModifiers);
        }, isFullSnapshot: false, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // P0-05: Frame Local Axes & I/J Connectivity (GAP-04)
    // -------------------------------------------------------------------------

    public Task<FrameLocalAxesInfo> ReadFrameLocalAxesAsync(string frameName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        return ExecuteModelReadAsync(model => ReadFrameLocalAxesCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<FrameLocalAxesWriteResult> SetFrameLocalAxesAsync(
        string frameName,
        double angleDegrees,
        string? expectedPointI = null,
        string? expectedPointJ = null,
        CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(frameName, nameof(frameName));
        ValidateFiniteAngleDegrees(angleDegrees);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("FrameObj.SetLocalAxes", model.FrameObj.SetLocalAxes(validatedName, angleDegrees, eItemType.Objects));
            var readback = ReadFrameLocalAxesCore(model, validatedName);
            return BuildFrameLocalAxesWriteResult(
                validatedName,
                angleDegrees,
                readback.AngleDegrees,
                readback.IsAdvanced,
                readback.PointI,
                readback.PointJ,
                expectedPointI,
                expectedPointJ);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // P0-08: Material Engineering Properties (GAP-08)
    // -------------------------------------------------------------------------

    public Task<MaterialEngineeringProperties> ReadMaterialEngineeringPropertiesAsync(string materialName, CancellationToken cancellationToken = default)
    {
        var validatedName = ValidateIdentifier(materialName, nameof(materialName));
        return ExecuteModelReadAsync(model => ReadMaterialEngineeringPropertiesCore(model, validatedName), isFullSnapshot: false, cancellationToken);
    }

    public Task<MaterialEngineeringWriteResult> WriteMaterialEngineeringPropertiesAsync(
        MaterialEngineeringWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prepared = PrepareMaterialWrite(request);

        return queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnitsAll(model, out var force, out var length, out var temperature);

            RequireSuccess("PropMaterial.SetMaterial", model.PropMaterial.SetMaterial(prepared.Name, prepared.MaterialType));

            var modelE = FromCanonicalStress(prepared.ElasticModulus, force, length);
            var modelA = FromCanonicalThermalCoefficient(prepared.ThermalCoeff, temperature);
            RequireSuccess(
                "PropMaterial.SetMPIsotropic",
                model.PropMaterial.SetMPIsotropic(prepared.Name, modelE, prepared.PoissonRatio, modelA));

            var modelWeightOrMass = prepared.WeightMassOption == 1
                ? FromCanonicalUnitWeight(prepared.UnitWeight, force, length)
                : FromCanonicalMassDensity(prepared.MassDensity, force, length);
            RequireSuccess(
                "PropMaterial.SetWeightAndMass",
                model.PropMaterial.SetWeightAndMass(prepared.Name, prepared.WeightMassOption, modelWeightOrMass));

            switch (prepared.MaterialType)
            {
                case eMatType.Concrete:
                {
                    var ss = prepared.ConcreteStressStrain!;
                    var modelFc = FromCanonicalStress(prepared.ConcreteFc!.Value, force, length);
                    RequireSuccess(
                        "PropMaterial.SetOConcrete_1",
                        model.PropMaterial.SetOConcrete_1(
                            prepared.Name,
                            modelFc,
                            prepared.IsLightweight!.Value,
                            prepared.FcsFactor!.Value,
                            ss.SsType,
                            ss.SsHysType,
                            ss.StrainAtFc,
                            ss.StrainUltimate,
                            ss.FinalSlope,
                            ss.FrictionAngle,
                            ss.DilatationalAngle));
                    break;
                }
                case eMatType.Steel:
                {
                    var ss = prepared.SteelStressStrain!;
                    RequireSuccess(
                        "PropMaterial.SetOSteel_1",
                        model.PropMaterial.SetOSteel_1(
                            prepared.Name,
                            FromCanonicalStress(prepared.SteelFy!.Value, force, length),
                            FromCanonicalStress(prepared.SteelFu!.Value, force, length),
                            FromCanonicalStress(prepared.SteelEFy!.Value, force, length),
                            FromCanonicalStress(prepared.SteelEFu!.Value, force, length),
                            ss.SsType,
                            ss.SsHysType,
                            ss.StrainAtHardening,
                            ss.StrainAtMaxStress,
                            ss.StrainAtRupture,
                            ss.FinalSlope));
                    break;
                }
                case eMatType.Rebar:
                {
                    var ss = prepared.RebarStressStrain!;
                    RequireSuccess(
                        "PropMaterial.SetORebar_1",
                        model.PropMaterial.SetORebar_1(
                            prepared.Name,
                            FromCanonicalStress(prepared.RebarFy!.Value, force, length),
                            FromCanonicalStress(prepared.RebarFu!.Value, force, length),
                            FromCanonicalStress(prepared.RebarEFy!.Value, force, length),
                            FromCanonicalStress(prepared.RebarEFu!.Value, force, length),
                            ss.SsType,
                            ss.SsHysType,
                            ss.StrainAtHardening,
                            ss.StrainUltimate,
                            ss.FinalSlope,
                            ss.UseCaltransSsDefaults));
                    break;
                }
            }

            var readback = ReadMaterialEngineeringPropertiesCore(model, prepared.Name);
            return BuildMaterialWriteResult(prepared.ExpectedCanonical, readback, prepared.Notices);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);
    }

    // -------------------------------------------------------------------------
    // Core OAPI Helpers (private)
    // -------------------------------------------------------------------------

    private static FrameStiffnessModifiers ReadFrameSectionModifiersCore(cSapModel model, string sectionName)
    {
        double[] values = [];
        RequireSuccess("PropFrame.GetModifiers", model.PropFrame.GetModifiers(sectionName, ref values));
        return FrameStiffnessModifiers.FromOapiArray(values);
    }

    private static FrameStiffnessModifiers ReadFrameObjectModifiersCore(cSapModel model, string frameName)
    {
        double[] values = [];
        RequireSuccess("FrameObj.GetModifiers", model.FrameObj.GetModifiers(frameName, ref values));
        return FrameStiffnessModifiers.FromOapiArray(values);
    }

    private static AreaStiffnessModifiers ReadAreaSectionModifiersCore(cSapModel model, string sectionName)
    {
        double[] values = [];
        RequireSuccess("PropArea.GetModifiers", model.PropArea.GetModifiers(sectionName, ref values));
        return AreaStiffnessModifiers.FromOapiArray(values);
    }

    private static AreaStiffnessModifiers ReadAreaObjectModifiersCore(cSapModel model, string areaName)
    {
        double[] values = [];
        RequireSuccess("AreaObj.GetModifiers", model.AreaObj.GetModifiers(areaName, ref values));
        return AreaStiffnessModifiers.FromOapiArray(values);
    }

    private static FrameLocalAxesInfo ReadFrameLocalAxesCore(cSapModel model, string frameName)
    {
        var angleDegrees = 0d;
        var isAdvanced = false;
        RequireSuccess("FrameObj.GetLocalAxes", model.FrameObj.GetLocalAxes(frameName, ref angleDegrees, ref isAdvanced));

        var pointI = string.Empty;
        var pointJ = string.Empty;
        RequireSuccess("FrameObj.GetPoints", model.FrameObj.GetPoints(frameName, ref pointI, ref pointJ));

        double[] matrix = [];
        var matrixCode = model.FrameObj.GetTransformationMatrix(frameName, ref matrix, true);
        IReadOnlyList<double>? transformationMatrix = matrixCode == 0 && matrix is { Length: 9 }
            ? matrix.ToArray()
            : null;

        return new FrameLocalAxesInfo(
            ModelTextSanitizer.PreserveIdentifier(frameName),
            angleDegrees,
            isAdvanced,
            ModelTextSanitizer.PreserveIdentifier(pointI),
            ModelTextSanitizer.PreserveIdentifier(pointJ),
            transformationMatrix,
            AdvancedAxesSupportedInOapi: false,
            FrameLocalAxesInfo.AdvancedAxesUnsupportedMessage,
            FrameLocalAxesInfo.CanonicalizationBehaviorMessage);
    }

    private static MaterialEngineeringProperties ReadMaterialEngineeringPropertiesCore(cSapModel model, string materialName)
    {
        ReadPresentUnitsAll(model, out var force, out var length, out var temperature);

        eMatType matType = default;
        var subtype = 0;
        RequireSuccess("PropMaterial.GetTypeOAPI", model.PropMaterial.GetTypeOAPI(materialName, ref matType, ref subtype));

        double e = 0, u = 0, a = 0, g = 0;
        RequireSuccess("PropMaterial.GetMPIsotropic", model.PropMaterial.GetMPIsotropic(materialName, ref e, ref u, ref a, ref g));

        double w = 0, m = 0;
        RequireSuccess("PropMaterial.GetWeightAndMass", model.PropMaterial.GetWeightAndMass(materialName, ref w, ref m));

        double? concreteFc = null;
        bool? isLightweight = null;
        double? fcsFactor = null;
        ConcreteStressStrainParameters? concreteSs = null;

        double? steelFy = null, steelFu = null, steelEFy = null, steelEFu = null;
        SteelStressStrainParameters? steelSs = null;

        double? rebarFy = null, rebarFu = null, rebarEFy = null, rebarEFu = null;
        RebarStressStrainParameters? rebarSs = null;

        switch (matType)
        {
            case eMatType.Concrete:
            {
                double fc = 0, fcs = 0, epsAtFc = 0, epsUlt = 0, finalSlope = 0, frictionAngle = 0, dilatationalAngle = 0;
                bool lw = false;
                int ssType = 0, ssHysType = 0;
                RequireSuccess(
                    "PropMaterial.GetOConcrete_1",
                    model.PropMaterial.GetOConcrete_1(
                        materialName, ref fc, ref lw, ref fcs, ref ssType, ref ssHysType,
                        ref epsAtFc, ref epsUlt, ref finalSlope, ref frictionAngle, ref dilatationalAngle));
                concreteFc = CanonicalForcePerArea(fc, force, length).Value;
                isLightweight = lw;
                fcsFactor = fcs;
                concreteSs = new ConcreteStressStrainParameters(
                    ssType, ssHysType, epsAtFc, epsUlt, finalSlope, frictionAngle, dilatationalAngle);
                break;
            }
            case eMatType.Steel:
            {
                double fy = 0, fu = 0, efy = 0, efu = 0, epsHard = 0, epsMax = 0, epsRupt = 0, finalSlope = 0;
                int ssType = 0, ssHysType = 0;
                RequireSuccess(
                    "PropMaterial.GetOSteel_1",
                    model.PropMaterial.GetOSteel_1(
                        materialName, ref fy, ref fu, ref efy, ref efu, ref ssType, ref ssHysType,
                        ref epsHard, ref epsMax, ref epsRupt, ref finalSlope));
                steelFy = CanonicalForcePerArea(fy, force, length).Value;
                steelFu = CanonicalForcePerArea(fu, force, length).Value;
                steelEFy = CanonicalForcePerArea(efy, force, length).Value;
                steelEFu = CanonicalForcePerArea(efu, force, length).Value;
                steelSs = new SteelStressStrainParameters(
                    ssType, ssHysType, epsHard, epsMax, epsRupt, finalSlope);
                break;
            }
            case eMatType.Rebar:
            {
                double fy = 0, fu = 0, efy = 0, efu = 0, epsHard = 0, epsUlt = 0, finalSlope = 0;
                int ssType = 0, ssHysType = 0;
                bool useCaltrans = false;
                RequireSuccess(
                    "PropMaterial.GetORebar_1",
                    model.PropMaterial.GetORebar_1(
                        materialName, ref fy, ref fu, ref efy, ref efu, ref ssType, ref ssHysType,
                        ref epsHard, ref epsUlt, ref finalSlope, ref useCaltrans));
                rebarFy = CanonicalForcePerArea(fy, force, length).Value;
                rebarFu = CanonicalForcePerArea(fu, force, length).Value;
                rebarEFy = CanonicalForcePerArea(efy, force, length).Value;
                rebarEFu = CanonicalForcePerArea(efu, force, length).Value;
                rebarSs = new RebarStressStrainParameters(
                    ssType, ssHysType, epsHard, epsUlt, finalSlope, useCaltrans);
                break;
            }
        }

        return new MaterialEngineeringProperties(
            ModelTextSanitizer.PreserveIdentifier(materialName),
            matType.ToString(),
            subtype,
            CanonicalForcePerArea(e, force, length).Value,
            u,
            ToCanonicalThermalCoefficient(a, temperature),
            CanonicalForcePerArea(g, force, length).Value,
            ToCanonicalUnitWeight(w, force, length),
            ToCanonicalMassDensity(m, force, length),
            concreteFc,
            isLightweight,
            fcsFactor,
            concreteSs,
            steelFy,
            steelFu,
            steelEFy,
            steelEFu,
            rebarFy,
            rebarFu,
            rebarEFy,
            rebarEFu,
            steelSs,
            rebarSs);
    }

    // -------------------------------------------------------------------------
    // Internal Pure/Static Helpers (unit-testable without live ETABS)
    // -------------------------------------------------------------------------

    internal static string ValidateIdentifier(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidIdentifier,
                $"Parameter '{parameterName}' must be a non-empty ETABS identifier.");
        }

        return value.Trim();
    }

    internal static void ValidateFiniteAngleDegrees(double angleDegrees)
    {
        if (!double.IsFinite(angleDegrees))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Frame local-axis angle must be finite (degrees), got {angleDegrees}.");
        }
    }

    internal static double NormalizeAngleDegrees(double angleDegrees)
    {
        var normalized = angleDegrees % 360.0;
        if (normalized < 0)
        {
            normalized += 360.0;
        }
        return Math.Abs(normalized - 360.0) <= 1e-12 ? 0.0 : normalized;
    }

    internal static double AngularDifferenceDegrees(double firstDegrees, double secondDegrees)
    {
        var diff = Math.Abs(NormalizeAngleDegrees(firstDegrees) - NormalizeAngleDegrees(secondDegrees));
        return Math.Min(diff, 360.0 - diff);
    }

    internal static EffectiveFrameStiffnessModifiers ComputeEffectiveFrameModifiers(
        string frameName,
        string sectionName,
        FrameStiffnessModifiers sectionModifiers,
        FrameStiffnessModifiers objectModifiers) =>
        new(frameName, sectionName, sectionModifiers, objectModifiers, sectionModifiers.CombineWith(objectModifiers));

    internal static EffectiveAreaStiffnessModifiers ComputeEffectiveAreaModifiers(
        string areaName,
        string sectionName,
        AreaStiffnessModifiers sectionModifiers,
        AreaStiffnessModifiers objectModifiers) =>
        new(areaName, sectionName, sectionModifiers, objectModifiers, sectionModifiers.CombineWith(objectModifiers));

    internal static FrameStiffnessModifierWriteResult BuildFrameModifierWriteResult(
        string targetName,
        string targetKind,
        FrameStiffnessModifiers requested,
        FrameStiffnessModifiers readback)
    {
        var verified = requested.Matches(readback, DefaultModifierTolerance);
        var warnings = verified
            ? Array.Empty<string>()
            : [$"ETABS readback modifiers for {targetKind} '{targetName}' differed from requested values."];
        return new FrameStiffnessModifierWriteResult(
            ModelTextSanitizer.PreserveIdentifier(targetName),
            targetKind,
            requested,
            readback,
            verified,
            warnings);
    }

    internal static AreaStiffnessModifierWriteResult BuildAreaModifierWriteResult(
        string targetName,
        string targetKind,
        AreaStiffnessModifiers requested,
        AreaStiffnessModifiers readback)
    {
        var verified = requested.Matches(readback, DefaultModifierTolerance);
        var warnings = verified
            ? Array.Empty<string>()
            : [$"ETABS readback modifiers for {targetKind} '{targetName}' differed from requested values."];
        return new AreaStiffnessModifierWriteResult(
            ModelTextSanitizer.PreserveIdentifier(targetName),
            targetKind,
            requested,
            readback,
            verified,
            warnings);
    }

    internal static FrameLocalAxesWriteResult BuildFrameLocalAxesWriteResult(
        string frameName,
        double requestedAngleDegrees,
        double readbackAngleDegrees,
        bool readbackIsAdvanced,
        string readbackPointI,
        string readbackPointJ,
        string? expectedPointI = null,
        string? expectedPointJ = null)
    {
        var notices = new List<string> { FrameLocalAxesInfo.CanonicalizationBehaviorMessage };
        var angleMatches = AngularDifferenceDegrees(requestedAngleDegrees, readbackAngleDegrees) <= DefaultAngleToleranceDegrees;
        if (!angleMatches)
        {
            notices.Add(
                $"Readback local-axis angle ({readbackAngleDegrees:G9} deg) differed from requested ({requestedAngleDegrees:G9} deg).");
        }

        bool? wasCanonicalized = null;
        if (!string.IsNullOrWhiteSpace(expectedPointI) && !string.IsNullOrWhiteSpace(expectedPointJ))
        {
            var expI = expectedPointI.Trim();
            var expJ = expectedPointJ.Trim();
            if (string.Equals(readbackPointI, expJ, StringComparison.Ordinal)
                && string.Equals(readbackPointJ, expI, StringComparison.Ordinal))
            {
                wasCanonicalized = true;
                notices.Add(
                    $"ETABS canonicalized frame '{frameName}' connectivity from ({expI} -> {expJ}) to ({readbackPointI} -> {readbackPointJ}).");
            }
            else if (string.Equals(readbackPointI, expI, StringComparison.Ordinal)
                && string.Equals(readbackPointJ, expJ, StringComparison.Ordinal))
            {
                wasCanonicalized = false;
            }
            else
            {
                wasCanonicalized = null;
                notices.Add(
                    $"Readback connectivity ({readbackPointI} -> {readbackPointJ}) does not match expected points ({expI}, {expJ}).");
            }
        }

        return new FrameLocalAxesWriteResult(
            ModelTextSanitizer.PreserveIdentifier(frameName),
            requestedAngleDegrees,
            readbackAngleDegrees,
            readbackIsAdvanced,
            readbackPointI,
            readbackPointJ,
            expectedPointI?.Trim(),
            expectedPointJ?.Trim(),
            wasCanonicalized,
            angleMatches,
            AdvancedAxesSupportedInOapi: false,
            FrameLocalAxesInfo.AdvancedAxesUnsupportedMessage,
            notices);
    }

    internal static double ToCanonicalUnitWeight(double modelValue, eForce force, eLength length)
    {
        var forceFactor = CanonicalForce(1.0, force).Value;
        var lengthFactor = CanonicalLength(1.0, length).Value;
        return modelValue * forceFactor / (lengthFactor * lengthFactor * lengthFactor);
    }

    internal static double FromCanonicalUnitWeight(double knPerM3, eForce force, eLength length)
    {
        var forceFactor = CanonicalForce(1.0, force).Value;
        var lengthFactor = CanonicalLength(1.0, length).Value;
        return knPerM3 / (forceFactor / (lengthFactor * lengthFactor * lengthFactor));
    }

    internal static double ToCanonicalMassDensity(double modelValue, eForce force, eLength length)
    {
        var forceFactor = CanonicalForce(1.0, force).Value;
        var lengthFactor = CanonicalLength(1.0, length).Value;
        var length4 = lengthFactor * lengthFactor * lengthFactor * lengthFactor;
        return modelValue * forceFactor / length4;
    }

    internal static double FromCanonicalMassDensity(double knS2PerM4, eForce force, eLength length)
    {
        var forceFactor = CanonicalForce(1.0, force).Value;
        var lengthFactor = CanonicalLength(1.0, length).Value;
        var length4 = lengthFactor * lengthFactor * lengthFactor * lengthFactor;
        return knS2PerM4 / (forceFactor / length4);
    }

    internal static double ToCanonicalThermalCoefficient(double modelValue, eTemperature temperature) => temperature switch
    {
        eTemperature.C => modelValue,
        eTemperature.F => modelValue * 9.0 / 5.0,
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS temperature unit: {temperature}.")
    };

    internal sealed record PreparedMaterialWrite(
        string Name,
        eMatType MaterialType,
        double ElasticModulus,
        double PoissonRatio,
        double ThermalCoeff,
        int WeightMassOption,
        double UnitWeight,
        double MassDensity,
        double? ConcreteFc,
        bool? IsLightweight,
        double? FcsFactor,
        ConcreteStressStrainParameters? ConcreteStressStrain,
        double? SteelFy,
        double? SteelFu,
        double? SteelEFy,
        double? SteelEFu,
        SteelStressStrainParameters? SteelStressStrain,
        double? RebarFy,
        double? RebarFu,
        double? RebarEFy,
        double? RebarEFu,
        RebarStressStrainParameters? RebarStressStrain,
        MaterialEngineeringProperties ExpectedCanonical,
        IReadOnlyList<string> Notices);

    internal static PreparedMaterialWrite PrepareMaterialWrite(MaterialEngineeringWriteRequest request)
    {
        var name = ValidateIdentifier(request.Name, nameof(request.Name));

        if (string.IsNullOrWhiteSpace(request.MaterialType)
            || int.TryParse(request.MaterialType, out _)
            || !Enum.TryParse<eMatType>(request.MaterialType.Trim(), ignoreCase: true, out var matType)
            || !Enum.IsDefined(matType))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Unknown ETABS material type '{request.MaterialType}'.");
        }

        RequirePositiveFinite(request.ElasticModulusKnPerM2, nameof(request.ElasticModulusKnPerM2));
        if (!double.IsFinite(request.PoissonRatio) || request.PoissonRatio < 0 || request.PoissonRatio >= 0.5)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"PoissonRatio must be finite and in [0, 0.5), got {request.PoissonRatio}.");
        }

        if (!double.IsFinite(request.ThermalCoeffPerC) || request.ThermalCoeffPerC < 0)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"ThermalCoeffPerC must be finite and non-negative (>= 0), got {request.ThermalCoeffPerC}.");
        }

        int weightMassOption;
        double unitWeight;
        double massDensity;
        var notices = new List<string>();

        if (request.UnitWeightKnPerM3.HasValue)
        {
            RequirePositiveFinite(request.UnitWeightKnPerM3.Value, nameof(request.UnitWeightKnPerM3));
            weightMassOption = 1;
            unitWeight = request.UnitWeightKnPerM3.Value;
            massDensity = unitWeight / StandardGravityMetersPerSecondSquared;
            if (request.MassDensityKnS2PerM4.HasValue)
            {
                RequirePositiveFinite(request.MassDensityKnS2PerM4.Value, nameof(request.MassDensityKnS2PerM4));
                var relDiff = RelativeDifference(massDensity, request.MassDensityKnS2PerM4.Value);
                if (relDiff > 1e-2)
                {
                    notices.Add(
                        $"Both UnitWeightKnPerM3 ({unitWeight:G6}) and MassDensityKnS2PerM4 ({request.MassDensityKnS2PerM4.Value:G6}) were supplied; ETABS couples them via g = {StandardGravityMetersPerSecondSquared} m/s^2, so UnitWeightKnPerM3 was applied (derived MassDensity = {massDensity:G6}).");
                }
            }
        }
        else if (request.MassDensityKnS2PerM4.HasValue)
        {
            RequirePositiveFinite(request.MassDensityKnS2PerM4.Value, nameof(request.MassDensityKnS2PerM4));
            weightMassOption = 2;
            massDensity = request.MassDensityKnS2PerM4.Value;
            unitWeight = massDensity * StandardGravityMetersPerSecondSquared;
        }
        else
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                "Either UnitWeightKnPerM3 or MassDensityKnS2PerM4 must be explicitly supplied; ETABS defaults are not silently substituted.");
        }

        double? concreteFc = null;
        bool? isLightweight = null;
        double? fcsFactor = null;
        ConcreteStressStrainParameters? concreteSs = null;

        double? steelFy = null, steelFu = null, steelEFy = null, steelEFu = null;
        SteelStressStrainParameters? steelSs = null;

        double? rebarFy = null, rebarFu = null, rebarEFy = null, rebarEFu = null;
        RebarStressStrainParameters? rebarSs = null;

        switch (matType)
        {
            case eMatType.Concrete:
            {
                if (!request.ConcreteFcKnPerM2.HasValue)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        "ConcreteFcKnPerM2 is required for Concrete materials; ETABS defaults are not silently substituted.");
                }

                RequirePositiveFinite(request.ConcreteFcKnPerM2.Value, nameof(request.ConcreteFcKnPerM2));
                concreteFc = request.ConcreteFcKnPerM2.Value;
                isLightweight = request.IsLightweight ?? false;
                fcsFactor = request.FcsFactor ?? 1.0;
                RequirePositiveFinite(fcsFactor.Value, nameof(request.FcsFactor));

                concreteSs = request.ConcreteStressStrainParams
                    ?? new ConcreteStressStrainParameters(
                        SsType: 2,
                        SsHysType: 4,
                        StrainAtFc: 0.002219,
                        StrainUltimate: 0.005,
                        FinalSlope: -0.1,
                        FrictionAngle: 0,
                        DilatationalAngle: 0);
                ValidateConcreteStressStrain(concreteSs);
                break;
            }
            case eMatType.Steel:
            {
                if (!request.SteelFyKnPerM2.HasValue || !request.SteelFuKnPerM2.HasValue)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        "SteelFyKnPerM2 and SteelFuKnPerM2 are required for Steel materials; ETABS defaults are not silently substituted.");
                }

                RequirePositiveFinite(request.SteelFyKnPerM2.Value, nameof(request.SteelFyKnPerM2));
                RequirePositiveFinite(request.SteelFuKnPerM2.Value, nameof(request.SteelFuKnPerM2));
                if (request.SteelFuKnPerM2.Value < request.SteelFyKnPerM2.Value)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        $"SteelFuKnPerM2 ({request.SteelFuKnPerM2.Value}) must be >= SteelFyKnPerM2 ({request.SteelFyKnPerM2.Value}).");
                }

                steelFy = request.SteelFyKnPerM2.Value;
                steelFu = request.SteelFuKnPerM2.Value;
                steelEFy = request.SteelEFyKnPerM2 ?? steelFy;
                steelEFu = request.SteelEFuKnPerM2 ?? steelFu;
                RequirePositiveFinite(steelEFy.Value, nameof(request.SteelEFyKnPerM2));
                RequirePositiveFinite(steelEFu.Value, nameof(request.SteelEFuKnPerM2));
                if (steelEFu.Value < steelEFy.Value)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        $"SteelEFuKnPerM2 ({steelEFu.Value}) must be >= SteelEFyKnPerM2 ({steelEFy.Value}).");
                }

                steelSs = request.SteelStressStrainParams
                    ?? new SteelStressStrainParameters(
                        SsType: 1,
                        SsHysType: 1,
                        StrainAtHardening: 0.015,
                        StrainAtMaxStress: 0.11,
                        StrainAtRupture: 0.17,
                        FinalSlope: -0.1);
                ValidateSteelStressStrain(steelSs);
                break;
            }
            case eMatType.Rebar:
            {
                if (!request.RebarFyKnPerM2.HasValue || !request.RebarFuKnPerM2.HasValue)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        "RebarFyKnPerM2 and RebarFuKnPerM2 are required for Rebar materials; ETABS defaults are not silently substituted.");
                }

                RequirePositiveFinite(request.RebarFyKnPerM2.Value, nameof(request.RebarFyKnPerM2));
                RequirePositiveFinite(request.RebarFuKnPerM2.Value, nameof(request.RebarFuKnPerM2));
                if (request.RebarFuKnPerM2.Value < request.RebarFyKnPerM2.Value)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        $"RebarFuKnPerM2 ({request.RebarFuKnPerM2.Value}) must be >= RebarFyKnPerM2 ({request.RebarFyKnPerM2.Value}).");
                }

                rebarFy = request.RebarFyKnPerM2.Value;
                rebarFu = request.RebarFuKnPerM2.Value;
                rebarEFy = request.RebarEFyKnPerM2 ?? rebarFy;
                rebarEFu = request.RebarEFuKnPerM2 ?? rebarFu;
                RequirePositiveFinite(rebarEFy.Value, nameof(request.RebarEFyKnPerM2));
                RequirePositiveFinite(rebarEFu.Value, nameof(request.RebarEFuKnPerM2));
                if (rebarEFu.Value < rebarEFy.Value)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        $"RebarEFuKnPerM2 ({rebarEFu.Value}) must be >= RebarEFyKnPerM2 ({rebarEFy.Value}).");
                }

                rebarSs = request.RebarStressStrainParams
                    ?? new RebarStressStrainParameters(
                        SsType: 1,
                        SsHysType: 1,
                        StrainAtHardening: 0.01,
                        StrainUltimate: 0.09,
                        FinalSlope: -0.1,
                        UseCaltransSsDefaults: false);
                ValidateRebarStressStrain(rebarSs);
                break;
            }
        }

        var expectedG = request.ElasticModulusKnPerM2 / (2.0 * (1.0 + request.PoissonRatio));
        var expectedCanonical = new MaterialEngineeringProperties(
            ModelTextSanitizer.PreserveIdentifier(name),
            matType.ToString(),
            0,
            request.ElasticModulusKnPerM2,
            request.PoissonRatio,
            request.ThermalCoeffPerC,
            expectedG,
            unitWeight,
            massDensity,
            concreteFc,
            isLightweight,
            fcsFactor,
            concreteSs,
            steelFy,
            steelFu,
            steelEFy,
            steelEFu,
            rebarFy,
            rebarFu,
            rebarEFy,
            rebarEFu,
            steelSs,
            rebarSs);

        return new PreparedMaterialWrite(
            name,
            matType,
            request.ElasticModulusKnPerM2,
            request.PoissonRatio,
            request.ThermalCoeffPerC,
            weightMassOption,
            unitWeight,
            massDensity,
            concreteFc,
            isLightweight,
            fcsFactor,
            concreteSs,
            steelFy,
            steelFu,
            steelEFy,
            steelEFu,
            steelSs,
            rebarFy,
            rebarFu,
            rebarEFy,
            rebarEFu,
            rebarSs,
            expectedCanonical,
            notices);
    }

    internal static MaterialEngineeringWriteResult BuildMaterialWriteResult(
        MaterialEngineeringProperties expected,
        MaterialEngineeringProperties readback,
        IReadOnlyList<string> priorNotices)
    {
        var notices = new List<string>(priorNotices);
        var verified = true;

        void CheckRelative(string label, double exp, double actual)
        {
            if (RelativeDifference(exp, actual) > DefaultMaterialRelativeTolerance)
            {
                verified = false;
                notices.Add($"Readback mismatch for {label}: expected {exp:G9}, got {actual:G9}.");
            }
        }

        if (!string.Equals(expected.MaterialType, readback.MaterialType, StringComparison.OrdinalIgnoreCase))
        {
            verified = false;
            notices.Add($"Readback mismatch for MaterialType: expected '{expected.MaterialType}', got '{readback.MaterialType}'.");
        }

        CheckRelative(nameof(expected.ElasticModulus), expected.ElasticModulus, readback.ElasticModulus);
        CheckRelative(nameof(expected.PoissonRatio), expected.PoissonRatio, readback.PoissonRatio);
        CheckRelative(nameof(expected.ThermalCoeff), expected.ThermalCoeff, readback.ThermalCoeff);
        CheckRelative(nameof(expected.UnitWeight), expected.UnitWeight, readback.UnitWeight);
        CheckRelative(nameof(expected.MassDensity), expected.MassDensity, readback.MassDensity);

        if (expected.ConcreteFc.HasValue)
        {
            if (!readback.ConcreteFc.HasValue)
            {
                verified = false;
                notices.Add("Readback missing ConcreteFc.");
            }
            else
            {
                CheckRelative(nameof(expected.ConcreteFc), expected.ConcreteFc.Value, readback.ConcreteFc.Value);
            }

            if (expected.IsLightweight != readback.IsLightweight)
            {
                verified = false;
                notices.Add($"Readback mismatch for IsLightweight: expected {expected.IsLightweight}, got {readback.IsLightweight}.");
            }

            if (expected.FcsFactor.HasValue && readback.FcsFactor.HasValue)
            {
                CheckRelative(nameof(expected.FcsFactor), expected.FcsFactor.Value, readback.FcsFactor.Value);
            }
        }

        if (expected.SteelFy.HasValue && expected.SteelFu.HasValue)
        {
            if (!readback.SteelFy.HasValue || !readback.SteelFu.HasValue)
            {
                verified = false;
                notices.Add("Readback missing SteelFy/SteelFu.");
            }
            else
            {
                CheckRelative(nameof(expected.SteelFy), expected.SteelFy.Value, readback.SteelFy.Value);
                CheckRelative(nameof(expected.SteelFu), expected.SteelFu.Value, readback.SteelFu.Value);
                if (expected.SteelEFy.HasValue && readback.SteelEFy.HasValue)
                {
                    CheckRelative(nameof(expected.SteelEFy), expected.SteelEFy.Value, readback.SteelEFy.Value);
                }
                if (expected.SteelEFu.HasValue && readback.SteelEFu.HasValue)
                {
                    CheckRelative(nameof(expected.SteelEFu), expected.SteelEFu.Value, readback.SteelEFu.Value);
                }
            }
        }

        if (expected.RebarFy.HasValue && expected.RebarFu.HasValue)
        {
            if (!readback.RebarFy.HasValue || !readback.RebarFu.HasValue)
            {
                verified = false;
                notices.Add("Readback missing RebarFy/RebarFu.");
            }
            else
            {
                CheckRelative(nameof(expected.RebarFy), expected.RebarFy.Value, readback.RebarFy.Value);
                CheckRelative(nameof(expected.RebarFu), expected.RebarFu.Value, readback.RebarFu.Value);
                if (expected.RebarEFy.HasValue && readback.RebarEFy.HasValue)
                {
                    CheckRelative(nameof(expected.RebarEFy), expected.RebarEFy.Value, readback.RebarEFy.Value);
                }
                if (expected.RebarEFu.HasValue && readback.RebarEFu.HasValue)
                {
                    CheckRelative(nameof(expected.RebarEFu), expected.RebarEFu.Value, readback.RebarEFu.Value);
                }
            }
        }

        return new MaterialEngineeringWriteResult(
            readback.Name,
            expected,
            readback,
            verified,
            notices);
    }

    private static double RelativeDifference(double expected, double actual)
    {
        var scale = Math.Max(1e-12, Math.Abs(expected));
        return Math.Abs(expected - actual) / scale;
    }

    private static void RequirePositiveFinite(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Material property '{name}' must be finite and strictly positive (> 0), got {value}.");
        }
    }

    private static void ValidateConcreteStressStrain(ConcreteStressStrainParameters ss)
    {
        RequirePositiveFinite(ss.StrainAtFc, nameof(ss.StrainAtFc));
        RequirePositiveFinite(ss.StrainUltimate, nameof(ss.StrainUltimate));
        if (ss.StrainUltimate <= ss.StrainAtFc)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Concrete StrainUltimate ({ss.StrainUltimate}) must be > StrainAtFc ({ss.StrainAtFc}).");
        }
        if (!double.IsFinite(ss.FinalSlope) || !double.IsFinite(ss.FrictionAngle) || !double.IsFinite(ss.DilatationalAngle))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete stress-strain parameters must be finite.");
        }
    }

    private static void ValidateSteelStressStrain(SteelStressStrainParameters ss)
    {
        RequirePositiveFinite(ss.StrainAtHardening, nameof(ss.StrainAtHardening));
        RequirePositiveFinite(ss.StrainAtMaxStress, nameof(ss.StrainAtMaxStress));
        RequirePositiveFinite(ss.StrainAtRupture, nameof(ss.StrainAtRupture));
        if (ss.StrainAtMaxStress <= ss.StrainAtHardening || ss.StrainAtRupture <= ss.StrainAtMaxStress)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                "Steel strains must satisfy 0 < StrainAtHardening < StrainAtMaxStress < StrainAtRupture.");
        }
        if (!double.IsFinite(ss.FinalSlope))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Steel FinalSlope must be finite.");
        }
    }

    private static void ValidateRebarStressStrain(RebarStressStrainParameters ss)
    {
        RequirePositiveFinite(ss.StrainAtHardening, nameof(ss.StrainAtHardening));
        RequirePositiveFinite(ss.StrainUltimate, nameof(ss.StrainUltimate));
        if (ss.StrainUltimate <= ss.StrainAtHardening)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Rebar StrainUltimate ({ss.StrainUltimate}) must be > StrainAtHardening ({ss.StrainAtHardening}).");
        }
        if (!double.IsFinite(ss.FinalSlope))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Rebar FinalSlope must be finite.");
        }
    }
}
