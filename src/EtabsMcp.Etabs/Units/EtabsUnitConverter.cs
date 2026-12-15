using ETABSv1;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;

namespace EtabsMcp.Etabs.Units;

public static class EtabsUnitConverter
{
    public static eUnits ParseUnits(string units)
    {
        if (string.IsNullOrWhiteSpace(units))
        {
            throw new EtabsMcpException(ErrorCode.InvalidUnits, UnsupportedUnitsMessage(units));
        }

        var normalized = units.Trim().Replace('_', '-').ToLowerInvariant();
        return normalized switch
        {
            "lb-in-f" => eUnits.lb_in_F,
            "lb-ft-f" => eUnits.lb_ft_F,
            "kip-in-f" => eUnits.kip_in_F,
            "kip-ft-f" => eUnits.kip_ft_F,
            "kn-mm-c" => eUnits.kN_mm_C,
            "kn-m-c" => eUnits.kN_m_C,
            "kgf-mm-c" => eUnits.kgf_mm_C,
            "kgf-m-c" => eUnits.kgf_m_C,
            "n-mm-c" => eUnits.N_mm_C,
            "n-m-c" => eUnits.N_m_C,
            "ton-mm-c" or "tonf-mm-c" => eUnits.Ton_mm_C,
            "ton-m-c" or "tonf-m-c" => eUnits.Ton_m_C,
            "kn-cm-c" => eUnits.kN_cm_C,
            "kgf-cm-c" => eUnits.kgf_cm_C,
            "n-cm-c" => eUnits.N_cm_C,
            "ton-cm-c" or "tonf-cm-c" => eUnits.Ton_cm_C,
            _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, UnsupportedUnitsMessage(units))
        };
    }

    public static (eForce Force, eLength Length, eTemperature Temperature) ToComponents(eUnits units) => units switch
    {
        eUnits.lb_in_F => (eForce.lb, eLength.inch, eTemperature.F),
        eUnits.lb_ft_F => (eForce.lb, eLength.ft, eTemperature.F),
        eUnits.kip_in_F => (eForce.kip, eLength.inch, eTemperature.F),
        eUnits.kip_ft_F => (eForce.kip, eLength.ft, eTemperature.F),
        eUnits.kN_mm_C => (eForce.kN, eLength.mm, eTemperature.C),
        eUnits.kN_m_C => (eForce.kN, eLength.m, eTemperature.C),
        eUnits.kgf_mm_C => (eForce.kgf, eLength.mm, eTemperature.C),
        eUnits.kgf_m_C => (eForce.kgf, eLength.m, eTemperature.C),
        eUnits.N_mm_C => (eForce.N, eLength.mm, eTemperature.C),
        eUnits.N_m_C => (eForce.N, eLength.m, eTemperature.C),
        eUnits.Ton_mm_C => (eForce.tonf, eLength.mm, eTemperature.C),
        eUnits.Ton_m_C => (eForce.tonf, eLength.m, eTemperature.C),
        eUnits.kN_cm_C => (eForce.kN, eLength.cm, eTemperature.C),
        eUnits.kgf_cm_C => (eForce.kgf, eLength.cm, eTemperature.C),
        eUnits.N_cm_C => (eForce.N, eLength.cm, eTemperature.C),
        eUnits.Ton_cm_C => (eForce.tonf, eLength.cm, eTemperature.C),
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS unit system: {units}.")
    };

    private static string UnsupportedUnitsMessage(string? units) =>
        $"Unsupported CSI ETABS units '{units}'. Supported units: lb-in-F, lb-ft-F, kip-in-F, kip-ft-F, kN-mm-C, kN-m-C, kN-cm-C, kgf-mm-C, kgf-m-C, kgf-cm-C, N-mm-C, N-m-C, N-cm-C, Ton-mm-C, Ton-m-C, Ton-cm-C.";

    public static CanonicalValue CanonicalForce(double value, eForce unit) => new(value * ForceFactor(unit), "kN");
    public static CanonicalValue CanonicalLength(double value, eLength unit) => new(value * LengthFactor(unit), "m");
    public static CanonicalValue CanonicalMoment(double value, eForce force, eLength length) => new(value * ForceFactor(force) * LengthFactor(length), "kN-m");
    public static CanonicalValue CanonicalForcePerLength(double value, eForce force, eLength length) => new(value * ForceFactor(force) / LengthFactor(length), "kN/m");
    public static CanonicalValue CanonicalMomentPerLength(double value, eForce force, eLength length) => new(value * ForceFactor(force), "kN-m/m");
    public static CanonicalValue CanonicalForcePerArea(double value, eForce force, eLength length) => new(value * ForceFactor(force) / Math.Pow(LengthFactor(length), 2), "kN/m2");
    public static CanonicalValue CanonicalArea(double value, eLength length) => new(value * Math.Pow(LengthFactor(length), 2), "m2");
    public static CanonicalValue CanonicalAreaPerLength(double value, eLength length) => new(value * LengthFactor(length), "m2/m");
    public static CanonicalValue CanonicalTemperatureChange(double value, eTemperature unit) => unit switch
    {
        eTemperature.C => new(value, "C"),
        eTemperature.F => new(value * 5 / 9, "C"),
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS temperature unit: {unit}.")
    };
    public static CanonicalValue CanonicalTemperatureGradient(double value, eTemperature temperature, eLength length) =>
        new(CanonicalTemperatureChange(value, temperature).Value / LengthFactor(length), "C/m");
    public static double FromCanonicalLength(double meters, eLength target) => meters / LengthFactor(target);
    public static double FromCanonicalForce(double kilonewtons, eForce target) => kilonewtons / ForceFactor(target);
    public static double FromCanonicalMoment(double kilonewtonMeters, eForce force, eLength length) => kilonewtonMeters / (ForceFactor(force) * LengthFactor(length));
    public static double FromCanonicalStress(double kilonewtonsPerSquareMeter, eForce force, eLength length) =>
        kilonewtonsPerSquareMeter / (ForceFactor(force) / Math.Pow(LengthFactor(length), 2));
    public static double FromCanonicalThermalCoefficient(double perCelsius, eTemperature target) => target switch
    {
        eTemperature.C => perCelsius,
        eTemperature.F => perCelsius * 5 / 9,
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS temperature unit: {target}.")
    };

    private static double ForceFactor(eForce unit) => unit switch
    {
        eForce.lb => 0.0044482216152605,
        eForce.kip => 4.4482216152605,
        eForce.N => 0.001,
        eForce.kN => 1,
        eForce.kgf => 0.00980665,
        eForce.tonf => 9.80665,
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS force unit: {unit}.")
    };

    private static double LengthFactor(eLength unit) => unit switch
    {
        eLength.inch => 0.0254,
        eLength.ft => 0.3048,
        eLength.micron => 0.000001,
        eLength.mm => 0.001,
        eLength.cm => 0.01,
        eLength.m => 1,
        _ => throw new EtabsMcpException(ErrorCode.InvalidUnits, $"Unsupported ETABS length unit: {unit}.")
    };
}
