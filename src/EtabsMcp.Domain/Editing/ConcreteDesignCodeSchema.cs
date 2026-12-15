using System.Collections.Frozen;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Domain.Editing;

/// <summary>
/// Metadata descriptor for a concrete frame design preference item.
/// </summary>
public sealed record ConcretePreferenceSpec(
    int Item,
    string Key,
    string Label,
    string ValueType,
    IReadOnlyDictionary<int, string>? EnumLabels = null,
    bool OptionalInEtabs227Aci31819 = false,
    string? Notes = null);

/// <summary>
/// Metadata descriptor for a concrete frame design per-frame overwrite item.
/// </summary>
public sealed record ConcreteOverwriteSpec(
    int Item,
    string Key,
    string Label,
    string ValueType,
    double? ResetValue,
    IReadOnlyDictionary<int, string>? EnumLabels = null,
    string? Notes = null);

/// <summary>
/// Verified ETABS 22.7 concrete frame design preference (1..18) and overwrite (1..13) schemas,
/// semantic key resolution, and code-specific validation rules.
/// </summary>
public static class ConcreteDesignCodeSchema
{
    public const string SourceUserOverwrite = "user_overwrite";
    public const string SourceProgramDefault = "program_default";
    public const string SourceUninitializedDefault = "uninitialized_default";

    public const string PreferenceStatusActive = "active";
    public const string PreferenceStatusNotApplicable = "not_applicable";

    private static readonly IReadOnlyDictionary<int, string> BoolZeroOneLabels =
        new Dictionary<int, string> { [0] = "No", [1] = "Yes" }.ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<int, string> NoYesOneTwoLabels =
        new Dictionary<int, string> { [1] = "No", [2] = "Yes" }.ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<int, string> SdcLabels =
        new Dictionary<int, string>
        {
            [1] = "A",
            [2] = "B",
            [3] = "C",
            [4] = "D",
            [5] = "E",
            [6] = "F"
        }.ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<int, string> MultiResponseLabels =
        new Dictionary<int, string>
        {
            [1] = "Envelopes",
            [2] = "Step-by-step",
            [3] = "Last step",
            [4] = "Envelopes - All",
            [5] = "Step-by-step - All"
        }.ToFrozenDictionary();

    private static readonly IReadOnlyDictionary<int, string> FramingTypeLabels =
        new Dictionary<int, string>
        {
            [0] = "Program Default",
            [1] = "Sway Special",
            [2] = "Sway Intermediate",
            [3] = "Sway Ordinary",
            [4] = "Non-sway"
        }.ToFrozenDictionary();

    public static readonly IReadOnlyList<ConcretePreferenceSpec> Aci318Preferences =
    [
        new(1, "num_interaction_curves", "Number of interaction curves", "int", Notes: ">= 4 and divisible by 4"),
        new(2, "num_interaction_points", "Number of interaction points", "int", Notes: ">= 5 and odd"),
        new(3, "consider_min_eccentricity", "Consider minimum eccentricity", "bool_enum", BoolZeroOneLabels),
        new(4, "design_for_bc_capacity_ratio", "Design for B/C Capacity Ratio?", "enum", NoYesOneTwoLabels),
        new(5, "seismic_design_category", "Seismic design category", "enum", SdcLabels),
        new(6, "design_system_omega0", "Design System Omega0", "double", Notes: "> 0"),
        new(7, "design_system_rho", "Design System Rho", "double", Notes: "> 0"),
        new(8, "design_system_sds", "Design System Sds", "double", Notes: ">= 0"),
        new(9, "consider_icc_esr_2017", "Consider ICC_ESR 2017", "enum", NoYesOneTwoLabels, OptionalInEtabs227Aci31819: true, Notes: "Deprecated/removed in ACI 318-19 on ETABS 22.7 (GetPreference returns ret=1)."),
        new(10, "phi_tension_controlled", "Phi tension controlled", "double", Notes: "> 0"),
        new(11, "phi_compression_controlled_tied", "Phi compression controlled tied", "double", Notes: "> 0"),
        new(12, "phi_compression_controlled_spiral", "Phi compression controlled spiral", "double", Notes: "> 0"),
        new(13, "phi_shear_and_torsion", "Phi shear and/or torsion", "double", Notes: "> 0"),
        new(14, "phi_shear_seismic", "Phi shear seismic", "double", Notes: "> 0"),
        new(15, "phi_joint_shear", "Phi joint shear", "double", Notes: "> 0"),
        new(16, "pattern_live_load_factor", "Pattern live load factor", "double", Notes: ">= 0"),
        new(17, "utilization_factor_limit", "Utilization factor limit", "double", Notes: "> 0"),
        new(18, "multi_response_case_design", "Multi-response case design", "enum", MultiResponseLabels)
    ];

    public static readonly IReadOnlyList<ConcreteOverwriteSpec> Aci318Overwrites =
    [
        new(1, "framing_type", "Framing type", "enum", ResetValue: 0.0, EnumLabels: FramingTypeLabels),
        new(2, "live_load_reduction_factor", "Live load reduction factor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(3, "unbraced_length_ratio_major", "Unbraced length ratio, Major", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(4, "unbraced_length_ratio_minor", "Unbraced length ratio, Minor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(5, "effective_length_factor_k_major", "Effective length factor, K Major", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(6, "effective_length_factor_k_minor", "Effective length factor, K Minor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(7, "moment_coefficient_cm_major", "Moment coefficient, Cm Major", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(8, "moment_coefficient_cm_minor", "Moment coefficient, Cm Minor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(9, "nonsway_moment_factor_db_major", "Nonsway moment factor, Db Major", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(10, "nonsway_moment_factor_db_minor", "Nonsway moment factor, Db Minor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(11, "sway_moment_factor_ds_major", "Sway moment factor, Ds Major", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(12, "sway_moment_factor_ds_minor", "Sway moment factor, Ds Minor", "double", ResetValue: 0.0, Notes: ">= 0 (0 = program determined)"),
        new(13, "consider_min_eccentricity", "Consider Minimum Eccentricity", "bool_enum", ResetValue: null, EnumLabels: BoolZeroOneLabels, Notes: "0 = No, non-zero = Yes. Reset-to-default is not supported by ETABS 22.7 OAPI for item 13.")
    ];

    private static readonly FrozenDictionary<int, ConcretePreferenceSpec> Aci318PrefByItem =
        Aci318Preferences.ToFrozenDictionary(s => s.Item);

    private static readonly FrozenDictionary<string, ConcretePreferenceSpec> Aci318PrefByKey =
        Aci318Preferences.ToFrozenDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<int, ConcreteOverwriteSpec> Aci318OverwriteByItem =
        Aci318Overwrites.ToFrozenDictionary(s => s.Item);

    private static readonly FrozenDictionary<string, ConcreteOverwriteSpec> Aci318OverwriteByKey =
        Aci318Overwrites.ToFrozenDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

    public static bool IsAci318CodeKey(string normalizedCodeKey) =>
        normalizedCodeKey is "ACI318_19" or "ACI318_14";

    public static IReadOnlyList<ConcretePreferenceSpec> GetPreferenceSpecs(string normalizedCodeKey) =>
        IsAci318CodeKey(normalizedCodeKey) ? Aci318Preferences : [];

    public static IReadOnlyList<ConcreteOverwriteSpec> GetOverwriteSpecs(string normalizedCodeKey) =>
        IsAci318CodeKey(normalizedCodeKey) ? Aci318Overwrites : [];

    public static ConcretePreferenceSpec? TryGetPreferenceSpec(string normalizedCodeKey, int item) =>
        IsAci318CodeKey(normalizedCodeKey) && Aci318PrefByItem.TryGetValue(item, out var spec) ? spec : null;

    public static ConcreteOverwriteSpec? TryGetOverwriteSpec(string normalizedCodeKey, int item) =>
        IsAci318CodeKey(normalizedCodeKey) && Aci318OverwriteByItem.TryGetValue(item, out var spec) ? spec : null;

    public static int ResolvePreferenceItem(string? key, int? item, string normalizedCodeKey = "ACI318_19")
    {
        if (item.HasValue)
        {
            if (item.Value <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design preference item index must be positive (received {item.Value}).");
            }

            return item.Value;
        }

        if (!string.IsNullOrWhiteSpace(key))
        {
            var normalizedKey = NormalizeSemanticKey(key);
            if (Aci318PrefByKey.TryGetValue(normalizedKey, out var spec))
            {
                return spec.Item;
            }

            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Unknown concrete design preference key '{key}' for code '{normalizedCodeKey}'. Valid keys: [{string.Join(", ", Aci318Preferences.Select(p => p.Key))}].");
        }

        throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design preference requires either positive integer item or semantic key.");
    }

    public static int ResolveOverwriteItem(string? key, int? item, string normalizedCodeKey = "ACI318_19")
    {
        if (item.HasValue)
        {
            if (item.Value <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item.Value}).");
            }

            return item.Value;
        }

        if (!string.IsNullOrWhiteSpace(key))
        {
            var normalizedKey = NormalizeSemanticKey(key);
            if (Aci318OverwriteByKey.TryGetValue(normalizedKey, out var spec))
            {
                return spec.Item;
            }

            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Unknown concrete design overwrite key '{key}' for code '{normalizedCodeKey}'. Valid keys: [{string.Join(", ", Aci318Overwrites.Select(o => o.Key))}].");
        }

        throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design overwrite requires either positive integer item or semantic key.");
    }

    public static void ValidatePreferenceValue(string normalizedCodeKey, int item, double value)
    {
        if (item <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design preference item index must be positive (received {item}).");
        }

        if (!double.IsFinite(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design preference value must be finite.");
        }

        if (!IsAci318CodeKey(normalizedCodeKey))
        {
            return;
        }

        if (!Aci318PrefByItem.TryGetValue(item, out var spec))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"ACI 318 preference item {item} is out of range (valid items: 1..18).");
        }

        if (normalizedCodeKey == "ACI318_19" && spec.OptionalInEtabs227Aci31819)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"{DesignCapabilityStatus.NativeOapiUnsupported}: ACI 318-19 preference item {item} ({spec.Key}) is removed/unsupported in ETABS 22.7.");
        }

        switch (item)
        {
            case 1:
                var curves = RequireInteger(value, spec.Key);
                if (curves < 4 || curves % 4 != 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item 1) must be an integer >= 4 and divisible by 4 (received {value}).");
                }
                break;
            case 2:
                var points = RequireInteger(value, spec.Key);
                if (points < 5 || points % 2 == 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item 2) must be an odd integer >= 5 (received {value}).");
                }
                break;
            case 3:
                var minEcc = RequireInteger(value, spec.Key);
                if (minEcc is not (0 or 1))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item 3) must be 0 (No) or 1 (Yes); received {value}.");
                }
                break;
            case 4:
            case 9:
                var noYes = RequireInteger(value, spec.Key);
                if (noYes is not (1 or 2))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item {item}) must be 1 (No) or 2 (Yes); received {value}.");
                }
                break;
            case 5:
                var sdc = RequireInteger(value, spec.Key);
                if (sdc is < 1 or > 6)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item 5) must be 1..6 (A..F); received {value}.");
                }
                break;
            case 6:
            case 7:
            case 10:
            case 11:
            case 12:
            case 13:
            case 14:
            case 15:
            case 17:
                if (value <= 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item {item}) must be > 0 (received {value}).");
                }
                break;
            case 8:
            case 16:
                if (value < 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item {item}) must be >= 0 (received {value}).");
                }
                break;
            case 18:
                var multi = RequireInteger(value, spec.Key);
                if (multi is < 1 or > 5)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Preference '{spec.Key}' (item 18) must be 1..5; received {value}.");
                }
                break;
        }
    }

    public static void ValidateOverwriteValue(string normalizedCodeKey, int item, double value)
    {
        if (item <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
        }

        if (!double.IsFinite(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design overwrite value must be finite.");
        }

        if (!IsAci318CodeKey(normalizedCodeKey))
        {
            return;
        }

        if (!Aci318OverwriteByItem.TryGetValue(item, out var spec))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"ACI 318 overwrite item {item} is out of range (valid items: 1..13).");
        }

        switch (item)
        {
            case 1:
                var framing = RequireInteger(value, spec.Key);
                if (framing is < 0 or > 4)
                {
                    throw new EtabsMcpException(
                        ErrorCode.InvalidFilter,
                        $"Overwrite '{spec.Key}' (item 1) must be 0 (Program Default), 1 (Sway Special), 2 (Sway Intermediate), 3 (Sway Ordinary), or 4 (Non-sway); received {value}.");
                }
                break;
            case >= 2 and <= 12:
                if (value < 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Overwrite '{spec.Key}' (item {item}) must be >= 0 (0 = program determined); received {value}.");
                }
                break;
            case 13:
                var minEcc = RequireInteger(value, spec.Key);
                if (minEcc is not (0 or 1))
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Overwrite '{spec.Key}' (item 13) must be 0 (No) or 1 (Yes); received {value}.");
                }
                break;
        }
    }

    public static double RequireOverwriteResetValue(string normalizedCodeKey, int item)
    {
        if (item <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
        }

        if (IsAci318CodeKey(normalizedCodeKey))
        {
            if (!Aci318OverwriteByItem.TryGetValue(item, out var spec))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"ACI 318 overwrite item {item} is out of range (valid items: 1..13).");
            }

            if (!spec.ResetValue.HasValue)
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidFilter,
                    $"{DesignCapabilityStatus.NativeOapiUnsupported}: Reset-to-default is not supported for ACI 318 overwrite item {item} ({spec.Key}) because value 0 means 'No' and ETABS 22.7 cDesignConcrete exposes no ResetOverwrites method.");
            }

            return spec.ResetValue.Value;
        }

        return 0.0;
    }

    public static string? FormatDisplayValue(IReadOnlyDictionary<int, string>? enumLabels, double? value)
    {
        if (!value.HasValue || enumLabels is null)
        {
            return null;
        }

        var rounded = (int)Math.Round(value.Value);
        if (Math.Abs(value.Value - rounded) > 1e-9)
        {
            return null;
        }

        return enumLabels.TryGetValue(rounded, out var label) ? label : null;
    }

    private static int RequireInteger(double value, string key)
    {
        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) > 1e-9 || rounded is < int.MinValue or > int.MaxValue)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design parameter '{key}' requires an integer value (received {value}).");
        }

        return (int)rounded;
    }

    private static string NormalizeSemanticKey(string raw) =>
        raw.Trim().Replace('-', '_').Replace(' ', '_').ToLowerInvariant();
}
