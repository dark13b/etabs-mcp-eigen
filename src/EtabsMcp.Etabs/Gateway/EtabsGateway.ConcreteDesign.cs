using System.Globalization;
using ETABSv1;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Etabs.Threading;
using static EtabsMcp.Etabs.Units.EtabsUnitConverter;

namespace EtabsMcp.Etabs.Gateway;

public sealed partial class EtabsGateway : IEtabsConcreteDesignGateway
{
    internal const string PunchingShearTableKey = "Concrete Slab Design - Punching Shear Data";
    internal const string ConcreteStrengthComboTableKey = "Concrete Frame Design Load Combination Data";
    internal const string ShearWallStrengthComboTableKey = "Shear Wall Design Load Combination Data";

    private static readonly string[] PreferredMainRebarSizes =
    [
        "16", "20", "18", "14", "12", "22", "25",
        "#5", "#6", "#7", "#4", "#8",
        "16M", "20M", "15M"
    ];

    private static readonly string[] PreferredTieRebarSizes =
    [
        "10", "8", "12", "6",
        "#3", "#4", "#2",
        "10M"
    ];

    // =========================================================================
    // P0-07: Concrete Rebar Discovery, Beam/Column Rebar, & Native Readback
    // =========================================================================

    public Task<IReadOnlyList<RebarBarDefinition>> ReadAvailableRebarSizesAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<RebarBarDefinition>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            var count = 0;
            string[] names = [];
            double[] areas = [];
            double[] diameters = [];
            string[] guids = [];
            RequireSuccess("PropRebar.GetNameListWithData", model.PropRebar.GetNameListWithData(ref count, ref names, ref areas, ref diameters, ref guids));
            if (count <= 0)
            {
                return [];
            }

            return Enumerable.Range(0, count)
                .Select(index => new RebarBarDefinition(
                    ModelTextSanitizer.PreserveIdentifier(names[index]),
                    CanonicalArea(areas[index], length),
                    CanonicalLength(diameters[index], length)))
                .ToArray();
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteBeamRebarReadback> SetConcreteBeamRebarAsync(
        ConcreteBeamRebarDefinition definition,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            ValidateBeamRebarDefinition(definition);
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var coverTop = FromCanonicalLength(definition.CoverTopMeters, length);
            var coverBot = FromCanonicalLength(definition.CoverBottomMeters, length);
            var topLeft = FromCanonicalArea(definition.TopLeftAreaSquareMeters, length);
            var topRight = FromCanonicalArea(definition.TopRightAreaSquareMeters, length);
            var botLeft = FromCanonicalArea(definition.BottomLeftAreaSquareMeters, length);
            var botRight = FromCanonicalArea(definition.BottomRightAreaSquareMeters, length);

            RequireSuccess("PropFrame.SetRebarBeam", model.PropFrame.SetRebarBeam(
                definition.SectionName,
                definition.LongitudinalRebarMaterial,
                definition.ConfinementRebarMaterial,
                coverTop,
                coverBot,
                topLeft,
                topRight,
                botLeft,
                botRight));

            // Never trust COM ret=0 alone: verify actual ETABS classification and rebar readback.
            var readback = ReadConcreteBeamRebarCore(model, definition.SectionName, length);
            if (readback.VerifiedRebarType != ConcreteRebarDesignType.Beam)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"PropFrame.SetRebarBeam succeeded for '{definition.SectionName}', but GetTypeRebar readback reported '{readback.VerifiedRebarType}' instead of Beam.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteBeamRebarReadback> ReadConcreteBeamRebarAsync(
        string sectionName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(sectionName, nameof(sectionName));
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            return ReadConcreteBeamRebarCore(model, sectionName, length);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteColumnRebarReadback> SetConcreteColumnRebarAsync(
        ConcreteColumnRebarDefinition definition,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            ValidateColumnRebarDefinition(definition);
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var availableBars = ReadNames(model.PropRebar.GetNameList, "PropRebar.GetNameList");
            var (resolvedRebarSize, resolvedTieSize) = ResolveColumnRebarSizes(
                definition.RebarSize,
                definition.TieSize,
                availableBars);

            var cover = FromCanonicalLength(definition.CoverMeters, length);
            var tieSpacing = FromCanonicalLength(definition.TieSpacingMeters, length);

            RequireSuccess("PropFrame.SetRebarColumn", model.PropFrame.SetRebarColumn(
                definition.SectionName,
                definition.LongitudinalRebarMaterial,
                definition.ConfinementRebarMaterial,
                (int)definition.Pattern,
                (int)definition.ConfinementType,
                cover,
                definition.NumberCircularBars,
                definition.NumberBarsAlong3Axis,
                definition.NumberBarsAlong2Axis,
                resolvedRebarSize,
                resolvedTieSize,
                tieSpacing,
                definition.Number2DirTieBars,
                definition.Number3DirTieBars,
                definition.ToBeDesigned));

            // Never trust COM ret=0 alone: verify actual ETABS classification and rebar readback.
            var readback = ReadConcreteColumnRebarCore(model, definition.SectionName, length);
            if (readback.VerifiedRebarType != ConcreteRebarDesignType.Column)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"PropFrame.SetRebarColumn succeeded for '{definition.SectionName}', but GetTypeRebar readback reported '{readback.VerifiedRebarType}' instead of Column.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteColumnRebarReadback> ReadConcreteColumnRebarAsync(
        string sectionName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(sectionName, nameof(sectionName));
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            return ReadConcreteColumnRebarCore(model, sectionName, length);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteRebarDesignType> ReadSectionRebarTypeAsync(
        string sectionName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(sectionName, nameof(sectionName));
            var model = RequireModel();
            return ReadSectionRebarTypeCore(model, sectionName);
        }, FastCallTimeout, cancellationToken);

    public Task<FrameDesignClassificationInfo> ReadFrameDesignClassificationAsync(
        string frameName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            var model = RequireModel();
            return ReadFrameDesignClassificationCore(model, frameName);
        }, FastCallTimeout, cancellationToken);

    public Task<FrameDesignClassificationInfo> SetFrameDesignProcedureAsync(
        string frameName,
        FrameDesignProcedure procedure,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            if (!Enum.IsDefined(procedure))
            {
                throw new EtabsMcpException(ErrorCode.InvalidDesignType, $"Unsupported frame design procedure: '{procedure}'.");
            }

            var model = RequireModel();
            RequireSuccess("FrameObj.SetDesignProcedure", model.FrameObj.SetDesignProcedure(frameName, (int)procedure, eItemType.Objects));

            var verified = ReadFrameDesignClassificationCore(model, frameName);
            if (verified.DesignProcedureCode != (int)procedure)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"FrameObj.SetDesignProcedure succeeded for '{frameName}', but readback reported procedure {verified.DesignProcedureCode} ({verified.DesignProcedureName}) instead of {(int)procedure} ({procedure}).");
            }

            return verified;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    // =========================================================================
    // P0-07: Design Codes, Strength Combos, Preferences, & Overwrites
    // =========================================================================

    public Task<ConcreteDesignCodeInfo> ReadDesignCodeAsync(
        ConcreteDesignDomain domain,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (domain == ConcreteDesignDomain.ShearWall)
            {
                return new ConcreteDesignCodeInfo(
                    domain.ToString(),
                    string.Empty,
                    IsSupported: false,
                    StatusCode: DesignCapabilityStatus.NativeOapiUnsupported,
                    Notes: "ETABSv1.dll 22.7 cDesignShearWall does not expose GetCode() or SetCode().");
            }

            if (domain == ConcreteDesignDomain.ConcreteSlab)
            {
                return new ConcreteDesignCodeInfo(
                    domain.ToString(),
                    string.Empty,
                    IsSupported: false,
                    StatusCode: DesignCapabilityStatus.NativeOapiUnsupported,
                    Notes: "ETABSv1.dll 22.7 cDesignConcreteSlab does not expose GetCode() or SetCode().");
            }

            var model = RequireModel();
            var codeName = string.Empty;
            if (domain == ConcreteDesignDomain.Concrete)
            {
                RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref codeName));
            }
            else if (domain == ConcreteDesignDomain.Steel)
            {
                RequireSuccess("DesignSteel.GetCode", model.DesignSteel.GetCode(ref codeName));
            }
            else
            {
                throw new EtabsMcpException(ErrorCode.InvalidDesignType, $"Unsupported design domain: '{domain}'.");
            }

            return new ConcreteDesignCodeInfo(domain.ToString(), ModelTextSanitizer.Sanitize(codeName));
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteDesignCodeInfo> SetDesignCodeAsync(
        ConcreteDesignDomain domain,
        string codeName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(codeName, nameof(codeName));

            if (domain is ConcreteDesignDomain.ShearWall or ConcreteDesignDomain.ConcreteSlab)
            {
                return new ConcreteDesignCodeInfo(
                    domain.ToString(),
                    string.Empty,
                    IsSupported: false,
                    StatusCode: DesignCapabilityStatus.NativeOapiUnsupported,
                    Notes: $"ETABSv1.dll 22.7 does not expose SetCode() for {domain} design.");
            }

            var model = RequireModel();
            var verifiedCode = string.Empty;
            if (domain == ConcreteDesignDomain.Concrete)
            {
                RequireSuccess("DesignConcrete.SetCode", model.DesignConcrete.SetCode(codeName));
                RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref verifiedCode));
            }
            else if (domain == ConcreteDesignDomain.Steel)
            {
                RequireSuccess("DesignSteel.SetCode", model.DesignSteel.SetCode(codeName));
                RequireSuccess("DesignSteel.GetCode", model.DesignSteel.GetCode(ref verifiedCode));
            }
            else
            {
                throw new EtabsMcpException(ErrorCode.InvalidDesignType, $"Unsupported design domain: '{domain}'.");
            }

            return new ConcreteDesignCodeInfo(domain.ToString(), ModelTextSanitizer.Sanitize(verifiedCode));
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<DesignStrengthComboSelection> ReadDesignStrengthCombosAsync(
        ConcreteDesignDomain domain,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (domain == ConcreteDesignDomain.ConcreteSlab)
            {
                return new DesignStrengthComboSelection(
                    domain.ToString(),
                    [],
                    "Unavailable",
                    IsSupported: false,
                    StatusCode: DesignCapabilityStatus.NativeOapiUnsupported,
                    Notes: "ETABSv1.dll 22.7 cDesignConcreteSlab does not expose GetComboStrength().");
            }

            var model = RequireModel();
            if (domain == ConcreteDesignDomain.Steel)
            {
                var count = 0;
                string[] combos = [];
                RequireSuccess("DesignSteel.GetComboStrength", model.DesignSteel.GetComboStrength(ref count, ref combos));
                var items = count > 0
                    ? combos.Take(count).Select(ModelTextSanitizer.PreserveIdentifier).ToArray()
                    : [];
                return new DesignStrengthComboSelection(domain.ToString(), items, "NativeOAPI");
            }

            // cDesignConcrete and cDesignShearWall expose SetComboStrength only; read back via DatabaseTables.
            var tableKey = domain == ConcreteDesignDomain.Concrete
                ? ConcreteStrengthComboTableKey
                : ShearWallStrengthComboTableKey;
            var (ret, fields, recordCount, data) = ReadDisplayTable(model, tableKey, string.Empty);
            if (ret != 0 || recordCount <= 0)
            {
                return new DesignStrengthComboSelection(
                    domain.ToString(),
                    [],
                    $"DatabaseTables:{tableKey}",
                    IsSupported: true,
                    Notes: $"No strength design combinations were returned from '{tableKey}'.");
            }

            var parsed = ParseStrengthCombosFromTable(fields, recordCount, data);
            return new DesignStrengthComboSelection(domain.ToString(), parsed, $"DatabaseTables:{tableKey}");
        }, FastCallTimeout, cancellationToken);

    public Task SetDesignStrengthComboAsync(
        ConcreteDesignDomain domain,
        string comboName,
        bool selected,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(comboName, nameof(comboName));
            var model = RequireModel();

            switch (domain)
            {
                case ConcreteDesignDomain.Concrete:
                    RequireSuccess("DesignConcrete.SetComboStrength", model.DesignConcrete.SetComboStrength(comboName, selected));
                    break;
                case ConcreteDesignDomain.Steel:
                    RequireSuccess("DesignSteel.SetComboStrength", model.DesignSteel.SetComboStrength(comboName, selected));
                    break;
                case ConcreteDesignDomain.ShearWall:
                    RequireSuccess("DesignShearWall.SetComboStrength", model.DesignShearWall.SetComboStrength(comboName, selected));
                    break;
                case ConcreteDesignDomain.ConcreteSlab:
                    throw new EtabsMcpException(
                        ErrorCode.InvalidDesignType,
                        $"{DesignCapabilityStatus.NativeOapiUnsupported}: ETABSv1.dll 22.7 cDesignConcreteSlab does not expose SetComboStrength().");
                default:
                    throw new EtabsMcpException(ErrorCode.InvalidDesignType, $"Unsupported design domain: '{domain}'.");
            }

            return true;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignOverwriteInfo> ReadConcreteDesignOverwriteAsync(
        string frameName,
        int item,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            if (item <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var (value, progDet) = ReadConcreteOverwriteForActiveCode(model, activeCode, frameName, item);
            return new ConcreteDesignOverwriteInfo(
                ModelTextSanitizer.PreserveIdentifier(frameName),
                ModelTextSanitizer.Sanitize(activeCode),
                item,
                value,
                progDet);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteDesignOverwriteInfo> SetConcreteDesignOverwriteAsync(
        string frameName,
        int item,
        double value,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            if (item <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
            }

            if (!double.IsFinite(value))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design overwrite value must be finite.");
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            ConcreteDesignCodeSchema.ValidateOverwriteValue(normalizedKey, item, value);
            SetConcreteOverwriteForActiveCode(model, activeCode, frameName, item, value, eItemType.Objects);

            var (readbackValue, progDet) = ReadConcreteOverwriteForActiveCode(model, activeCode, frameName, item);
            return new ConcreteDesignOverwriteInfo(
                ModelTextSanitizer.PreserveIdentifier(frameName),
                ModelTextSanitizer.Sanitize(activeCode),
                item,
                readbackValue,
                progDet);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignPreferenceInfo> ReadConcreteDesignPreferenceAsync(
        int item,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (item <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design preference item index must be positive (received {item}).");
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var value = ReadConcretePreferenceForActiveCode(model, activeCode, item);
            return new ConcreteDesignPreferenceInfo(ModelTextSanitizer.Sanitize(activeCode), item, value);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteDesignPreferenceInfo> SetConcreteDesignPreferenceAsync(
        int item,
        double value,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (item <= 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design preference item index must be positive (received {item}).");
            }

            if (!double.IsFinite(value))
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "Concrete design preference value must be finite.");
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            ConcreteDesignCodeSchema.ValidatePreferenceValue(normalizedKey, item, value);
            SetConcretePreferenceForActiveCode(model, activeCode, item, value);

            var readbackValue = ReadConcretePreferenceForActiveCode(model, activeCode, item);
            return new ConcreteDesignPreferenceInfo(ModelTextSanitizer.Sanitize(activeCode), item, readbackValue);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignPreferencesReport> ReadAllConcreteDesignPreferencesAsync(
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            var specs = ConcreteDesignCodeSchema.GetPreferenceSpecs(normalizedKey);
            var items = new List<ConcreteDesignPreferenceItemInfo>(specs.Count);

            foreach (var spec in specs)
            {
                if (TryReadConcretePreferenceForActiveCode(model, normalizedKey, spec.Item, out var val))
                {
                    items.Add(new ConcreteDesignPreferenceItemInfo(
                        sanitizedCode,
                        spec.Item,
                        spec.Key,
                        spec.Label,
                        val,
                        ConcreteDesignCodeSchema.FormatDisplayValue(spec.EnumLabels, val),
                        ConcreteDesignCodeSchema.PreferenceStatusActive,
                        spec.Notes));
                }
                else if (normalizedKey == "ACI318_19" && spec.OptionalInEtabs227Aci31819)
                {
                    // QUIRK-01: ACI 318-19 Item 9 returns ret=1 in ETABS 22.7; report as not_applicable.
                    items.Add(new ConcreteDesignPreferenceItemInfo(
                        sanitizedCode,
                        spec.Item,
                        spec.Key,
                        spec.Label,
                        Value: null,
                        DisplayValue: null,
                        Status: ConcreteDesignCodeSchema.PreferenceStatusNotApplicable,
                        Notes: spec.Notes));
                }
                else
                {
                    items.Add(new ConcreteDesignPreferenceItemInfo(
                        sanitizedCode,
                        spec.Item,
                        spec.Key,
                        spec.Label,
                        Value: null,
                        DisplayValue: null,
                        Status: ConcreteDesignCodeSchema.PreferenceStatusNotApplicable,
                        Notes: $"ETABS returned non-zero status reading item {spec.Item} for code '{sanitizedCode}'."));
                }
            }

            // Also include selected strength combos from DatabaseTables (QUIRK-04).
            IReadOnlyList<string>? strengthCombos = null;
            var (ret, fields, recordCount, data) = ReadDisplayTable(model, ConcreteStrengthComboTableKey, string.Empty);
            if (ret == 0 && recordCount > 0)
            {
                strengthCombos = ParseStrengthCombosFromTable(fields, recordCount, data);
            }

            return new ConcreteDesignPreferencesReport(sanitizedCode, normalizedKey, items, strengthCombos);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteDesignFrameOverwritesReport> ReadConcreteDesignFrameOverwritesAsync(
        string frameName,
        IReadOnlyList<int>? items = null,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);

            var targetItems = items is { Count: > 0 }
                ? items.Distinct().ToArray()
                : ConcreteDesignCodeSchema.GetOverwriteSpecs(normalizedKey).Select(s => s.Item).ToArray();

            if (targetItems.Length == 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidFilter,
                    $"No overwrite item indices were specified and no built-in schema exists for concrete code '{sanitizedCode}'.");
            }

            var results = new List<ConcreteDesignOverwriteItemInfo>(targetItems.Length);
            foreach (var item in targetItems)
            {
                if (item <= 0)
                {
                    throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Concrete design overwrite item index must be positive (received {item}).");
                }

                results.Add(ReadConcreteOverwriteItemCore(model, sanitizedCode, normalizedKey, frameName, item));
            }

            return new ConcreteDesignFrameOverwritesReport(
                ModelTextSanitizer.PreserveIdentifier(frameName),
                sanitizedCode,
                normalizedKey,
                results);
        }, FastCallTimeout, cancellationToken);

    public Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwritesBulkAsync(
        IReadOnlyList<string> frameNames,
        int item,
        double value,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            if (frameNames is null || frameNames.Count == 0)
            {
                throw new EtabsMcpException(ErrorCode.InvalidFilter, "Bulk concrete design overwrite requires at least one frame name.");
            }

            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            ConcreteDesignCodeSchema.ValidateOverwriteValue(normalizedKey, item, value);

            var spec = ConcreteDesignCodeSchema.TryGetOverwriteSpec(normalizedKey, item);
            var readbacks = new List<ConcreteDesignOverwriteItemInfo>(frameNames.Count);
            foreach (var frameName in frameNames)
            {
                RequireNonEmptyParameter(frameName, nameof(frameNames));
                SetConcreteOverwriteForActiveCode(model, activeCode, frameName, item, value, eItemType.Objects);
                readbacks.Add(ReadConcreteOverwriteItemCore(model, sanitizedCode, normalizedKey, frameName, item));
            }

            return new ConcreteDesignBulkOverwriteResult(
                sanitizedCode,
                item,
                spec?.Key ?? $"item_{item}",
                "frames",
                readbacks.Count,
                WasReset: spec?.ResetValue.HasValue == true && Math.Abs(value - spec.ResetValue.Value) < 1e-12,
                FrameReadbacks: readbacks);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignBulkOverwriteResult> SetConcreteDesignOverwriteByGroupAsync(
        string groupName,
        int item,
        double value,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(groupName, nameof(groupName));
            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            ConcreteDesignCodeSchema.ValidateOverwriteValue(normalizedKey, item, value);

            SetConcreteOverwriteForActiveCode(model, activeCode, groupName, item, value, eItemType.Group);

            var spec = ConcreteDesignCodeSchema.TryGetOverwriteSpec(normalizedKey, item);
            var groupCount = 0;
            int[] objTypes = [];
            string[] objNames = [];
            var assignedFrames = 0;
            if (model.GroupDef.GetAssignments(groupName, ref groupCount, ref objTypes, ref objNames) == 0 && groupCount > 0)
            {
                assignedFrames = objTypes.Take(groupCount).Count(t => t == 2);
            }

            return new ConcreteDesignBulkOverwriteResult(
                sanitizedCode,
                item,
                spec?.Key ?? $"item_{item}",
                "group",
                assignedFrames,
                WasReset: spec?.ResetValue.HasValue == true && Math.Abs(value - spec.ResetValue.Value) < 1e-12);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignOverwriteItemInfo> ResetConcreteDesignOverwriteAsync(
        string frameName,
        int item,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(frameName, nameof(frameName));
            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            var resetValue = ConcreteDesignCodeSchema.RequireOverwriteResetValue(normalizedKey, item);

            SetConcreteOverwriteForActiveCode(model, activeCode, frameName, item, resetValue, eItemType.Objects);
            var readback = ReadConcreteOverwriteItemCore(model, sanitizedCode, normalizedKey, frameName, item);
            if (!readback.ProgramDetermined)
            {
                throw new EtabsMcpException(
                    ErrorCode.ApiCallFailed,
                    $"Reset overwrite item {item} on frame '{frameName}' succeeded, but readback reported ProgramDetermined=false.");
            }

            return readback;
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<ConcreteDesignBulkOverwriteResult> ResetConcreteDesignOverwriteByGroupAsync(
        string groupName,
        int item,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(groupName, nameof(groupName));
            var model = RequireModel();
            var activeCode = string.Empty;
            RequireSuccess("DesignConcrete.GetCode", model.DesignConcrete.GetCode(ref activeCode));
            var sanitizedCode = ModelTextSanitizer.Sanitize(activeCode);
            var normalizedKey = NormalizeConcreteCodeKey(activeCode);
            var resetValue = ConcreteDesignCodeSchema.RequireOverwriteResetValue(normalizedKey, item);

            SetConcreteOverwriteForActiveCode(model, activeCode, groupName, item, resetValue, eItemType.Group);

            var spec = ConcreteDesignCodeSchema.TryGetOverwriteSpec(normalizedKey, item);
            var groupCount = 0;
            int[] objTypes = [];
            string[] objNames = [];
            var assignedFrames = 0;
            if (model.GroupDef.GetAssignments(groupName, ref groupCount, ref objTypes, ref objNames) == 0 && groupCount > 0)
            {
                assignedFrames = objTypes.Take(groupCount).Count(t => t == 2);
            }

            return new ConcreteDesignBulkOverwriteResult(
                sanitizedCode,
                item,
                spec?.Key ?? $"item_{item}",
                "group",
                assignedFrames,
                WasReset: true);
        }, FastCallTimeout, EtabsOperationKind.Mutating, cancellationToken);

    // =========================================================================
    // GAP-11: Detailed Frame Section Inspection
    // =========================================================================

    public Task<IReadOnlyList<DetailedFrameSectionInfo>> ReadDetailedFrameSectionsAsync(
        string? sectionNameFilter = null,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<DetailedFrameSectionInfo>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);

            var count = 0;
            string[] names = [];
            RequireSuccess("PropFrame.GetNameList", model.PropFrame.GetNameList(ref count, ref names, 0));

            var selectedNames = names.Take(count)
                .Where(name => string.IsNullOrWhiteSpace(sectionNameFilter)
                    || string.Equals(name, sectionNameFilter, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var results = new List<DetailedFrameSectionInfo>(selectedNames.Length);
            foreach (var name in selectedNames)
            {
                results.Add(ReadDetailedFrameSectionCore(model, name, length));
            }

            return results;
        }, FastCallTimeout, cancellationToken);

    public Task<DetailedFrameSectionInfo> ReadDetailedFrameSectionAsync(
        string sectionName,
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            RequireNonEmptyParameter(sectionName, nameof(sectionName));
            var model = RequireModel();
            ReadPresentUnits(model, out _, out var length);
            return ReadDetailedFrameSectionCore(model, sectionName, length);
        }, FastCallTimeout, cancellationToken);

    // =========================================================================
    // GAP-21: Shear-Wall & Slab Punching Design Capabilities
    // =========================================================================

    public Task<DesignCapabilityStatusResult> RunShearWallDesignAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateShearWallUnsupportedStatus("DesignShearWall.StartDesign"));

    public Task<IReadOnlyList<ShearWallPierDesignSummary>> ReadShearWallPierSummaryAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ShearWallPierDesignSummary>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            string[] story = [], pierLabel = [], station = [], designType = [], pierSecType = [], edgeBar = [], endBar = [], pierLeg = [], warnMsg = [], errMsg = [];
            double[] barSpacing = [], reinfPercent = [], currPercent = [], dcRatio = [], legX1 = [], legY1 = [], legX2 = [], legY2 = [],
                edgeLeft = [], edgeRight = [], asLeft = [], asRight = [], shearAv = [], stressCompLeft = [], stressCompRight = [],
                stressLimitLeft = [], stressLimitRight = [], cDepthLeft = [], cLimitLeft = [], cDepthRight = [], cLimitRight = [],
                inelasticRotDemand = [], inelasticRotCapacity = [], normCompStress = [], normCompStressLimit = [],
                cDepth = [], bZoneL = [], bZoneR = [], bZoneLength = [];

            var ret = model.DesignShearWall.GetPierSummaryResults(
                ref story, ref pierLabel, ref station, ref designType, ref pierSecType, ref edgeBar, ref endBar,
                ref barSpacing, ref reinfPercent, ref currPercent, ref dcRatio, ref pierLeg,
                ref legX1, ref legY1, ref legX2, ref legY2, ref edgeLeft, ref edgeRight,
                ref asLeft, ref asRight, ref shearAv, ref stressCompLeft, ref stressCompRight,
                ref stressLimitLeft, ref stressLimitRight, ref cDepthLeft, ref cLimitLeft,
                ref cDepthRight, ref cLimitRight, ref inelasticRotDemand, ref inelasticRotCapacity,
                ref normCompStress, ref normCompStressLimit, ref cDepth, ref bZoneL, ref bZoneR,
                ref bZoneLength, ref warnMsg, ref errMsg);

            if (ret != 0 || story is null || story.Length == 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.NoResults,
                    "No shear-wall pier design summary results are available. Run analysis and shear-wall design in ETABS before reading pier summaries.");
            }

            DemandResultRowBudget("DesignShearWall.GetPierSummaryResults", story.Length, maxNativeResultRows);

            return MapShearWallPierSummaryRows(
                force, length, story, pierLabel, station, designType, pierSecType, edgeBar, endBar,
                barSpacing, reinfPercent, currPercent, dcRatio, pierLeg, asLeft, asRight, shearAv,
                stressCompLeft, stressCompRight, stressLimitLeft, stressLimitRight, warnMsg, errMsg);
        }, FastCallTimeout, cancellationToken);

    public Task<IReadOnlyList<ShearWallSpandrelDesignSummary>> ReadShearWallSpandrelSummaryAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync<IReadOnlyList<ShearWallSpandrelDesignSummary>>(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);

            string[] story = [], spandrel = [], station = [], topRebarCombo = [], botRebarCombo = [],
                shearCombo = [], shearDiagCombo = [], warnMsg = [], errMsg = [];
            double[] topRebar = [], topRebarRatio = [], muTop = [], botRebar = [], botRebarRatio = [],
                muBot = [], aVert = [], aHorz = [], vu = [], aDiag = [], vuDiag = [];

            var ret = model.DesignShearWall.GetSpandrelSummaryResults(
                ref story, ref spandrel, ref station, ref topRebar, ref topRebarRatio, ref topRebarCombo,
                ref muTop, ref botRebar, ref botRebarRatio, ref botRebarCombo, ref muBot,
                ref aVert, ref aHorz, ref shearCombo, ref vu, ref aDiag, ref shearDiagCombo,
                ref vuDiag, ref warnMsg, ref errMsg);

            if (ret != 0 || story is null || story.Length == 0)
            {
                throw new EtabsMcpException(
                    ErrorCode.NoResults,
                    "No shear-wall spandrel design summary results are available. Run analysis and shear-wall design in ETABS before reading spandrel summaries.");
            }

            DemandResultRowBudget("DesignShearWall.GetSpandrelSummaryResults", story.Length, maxNativeResultRows);

            return MapShearWallSpandrelSummaryRows(
                force, length, story, spandrel, station, topRebar, topRebarRatio, topRebarCombo,
                muTop, botRebar, botRebarRatio, botRebarCombo, muBot, aVert, aHorz, shearCombo,
                vu, aDiag, shearDiagCombo, vuDiag, warnMsg, errMsg);
        }, FastCallTimeout, cancellationToken);

    public Task RunConcreteSlabDesignAsync(CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            RequireSuccess("DesignConcreteSlab.StartSlabDesign", model.DesignConcreteSlab.StartSlabDesign());
            return true;
        }, AnalysisTimeout, EtabsOperationKind.Mutating, cancellationToken);

    public Task<SlabPunchingShearReport> ReadSlabPunchingShearAsync(
        string groupName = "",
        CancellationToken cancellationToken = default) =>
        queue.InvokeAsync(() =>
        {
            var model = RequireModel();
            ReadPresentUnits(model, out var force, out var length);
            var (ret, fields, recordCount, data) = ReadDisplayTable(model, PunchingShearTableKey, groupName ?? string.Empty);
            if (ret != 0 || recordCount <= 0 || fields is null || fields.Length == 0 || data is null || data.Length == 0)
            {
                return new SlabPunchingShearReport(
                    PunchingShearTableKey,
                    HasResults: false,
                    Results: [],
                    StatusMessage: "No punching shear design results are available. Run analysis and concrete slab design first.");
            }

            DemandResultRowBudget("DatabaseTables.GetTableForDisplayArray(PunchingShear)", recordCount, maxNativeResultRows);
            return ParsePunchingShearTable(fields, recordCount, data, force, length);
        }, FastCallTimeout, cancellationToken);

    // =========================================================================
    // Core COM Read Helpers
    // =========================================================================

    private static ConcreteRebarDesignType ReadSectionRebarTypeCore(cSapModel model, string sectionName)
    {
        var rawType = 0;
        var ret = model.PropFrame.GetTypeRebar(sectionName, ref rawType);
        return ret == 0 ? MapConcreteRebarType(rawType) : ConcreteRebarDesignType.None;
    }

    private static ConcreteBeamRebarReadback ReadConcreteBeamRebarCore(cSapModel model, string sectionName, eLength length)
    {
        var matLong = string.Empty;
        var matConfine = string.Empty;
        double coverTop = 0, coverBot = 0, topLeft = 0, topRight = 0, botLeft = 0, botRight = 0;

        RequireSuccess("PropFrame.GetRebarBeam", model.PropFrame.GetRebarBeam(
            sectionName,
            ref matLong,
            ref matConfine,
            ref coverTop,
            ref coverBot,
            ref topLeft,
            ref topRight,
            ref botLeft,
            ref botRight));

        var verifiedType = ReadSectionRebarTypeCore(model, sectionName);
        return new ConcreteBeamRebarReadback(
            ModelTextSanitizer.PreserveIdentifier(sectionName),
            ModelTextSanitizer.PreserveIdentifier(matLong),
            ModelTextSanitizer.PreserveIdentifier(matConfine),
            CanonicalLength(coverTop, length),
            CanonicalLength(coverBot, length),
            CanonicalArea(topLeft, length),
            CanonicalArea(topRight, length),
            CanonicalArea(botLeft, length),
            CanonicalArea(botRight, length),
            verifiedType);
    }

    private static ConcreteColumnRebarReadback ReadConcreteColumnRebarCore(cSapModel model, string sectionName, eLength length)
    {
        var matLong = string.Empty;
        var matConfine = string.Empty;
        var pattern = 0;
        var confineType = 0;
        var cover = 0d;
        var numCBars = 0;
        var numR3Bars = 0;
        var numR2Bars = 0;
        var rebarSize = string.Empty;
        var tieSize = string.Empty;
        var tieSpacing = 0d;
        var num2DirTieBars = 0;
        var num3DirTieBars = 0;
        var toBeDesigned = false;

        RequireSuccess("PropFrame.GetRebarColumn", model.PropFrame.GetRebarColumn(
            sectionName,
            ref matLong,
            ref matConfine,
            ref pattern,
            ref confineType,
            ref cover,
            ref numCBars,
            ref numR3Bars,
            ref numR2Bars,
            ref rebarSize,
            ref tieSize,
            ref tieSpacing,
            ref num2DirTieBars,
            ref num3DirTieBars,
            ref toBeDesigned));

        var verifiedType = ReadSectionRebarTypeCore(model, sectionName);
        return new ConcreteColumnRebarReadback(
            ModelTextSanitizer.PreserveIdentifier(sectionName),
            ModelTextSanitizer.PreserveIdentifier(matLong),
            ModelTextSanitizer.PreserveIdentifier(matConfine),
            pattern == (int)ColumnRebarPattern.Circular ? ColumnRebarPattern.Circular : ColumnRebarPattern.Rectangular,
            confineType == (int)ColumnConfinementType.Spiral ? ColumnConfinementType.Spiral : ColumnConfinementType.Ties,
            CanonicalLength(cover, length),
            numCBars,
            numR3Bars,
            numR2Bars,
            ModelTextSanitizer.PreserveIdentifier(rebarSize),
            ModelTextSanitizer.PreserveIdentifier(tieSize),
            CanonicalLength(tieSpacing, length),
            num2DirTieBars,
            num3DirTieBars,
            toBeDesigned,
            verifiedType);
    }

    private static FrameDesignClassificationInfo ReadFrameDesignClassificationCore(cSapModel model, string frameName)
    {
        var sectionName = string.Empty;
        var autoSelect = string.Empty;
        RequireSuccess("FrameObj.GetSection", model.FrameObj.GetSection(frameName, ref sectionName, ref autoSelect));

        var orientation = eFrameDesignOrientation.Other;
        RequireSuccess("FrameObj.GetDesignOrientation", model.FrameObj.GetDesignOrientation(frameName, ref orientation));

        var procedureCode = 0;
        RequireSuccess("FrameObj.GetDesignProcedure", model.FrameObj.GetDesignProcedure(frameName, ref procedureCode));

        var sectionRebarType = string.IsNullOrWhiteSpace(sectionName)
            ? ConcreteRebarDesignType.None
            : ReadSectionRebarTypeCore(model, sectionName);

        return new FrameDesignClassificationInfo(
            ModelTextSanitizer.PreserveIdentifier(frameName),
            ModelTextSanitizer.PreserveIdentifier(sectionName),
            orientation.ToString(),
            procedureCode,
            MapFrameDesignProcedureName(procedureCode),
            sectionRebarType);
    }

    private static DetailedFrameSectionInfo ReadDetailedFrameSectionCore(cSapModel model, string sectionName, eLength length)
    {
        var propType = default(eFramePropType);
        RequireSuccess("PropFrame.GetTypeOAPI", model.PropFrame.GetTypeOAPI(sectionName, ref propType));

        var fileName = string.Empty;
        var matProp = string.Empty;
        var notes = string.Empty;
        var guid = string.Empty;
        var color = 0;

        double t3 = 0, t2 = 0;
        double? tf = null, tw = null;
        double area = 0, as2 = 0, as3 = 0, torsion = 0, i22 = 0, i33 = 0;
        double s22 = 0, s33 = 0, z22 = 0, z33 = 0, r22 = 0, r33 = 0;
        var hasSectionProps = false;

        switch (propType)
        {
            case eFramePropType.Rectangular:
                RequireSuccess("PropFrame.GetRectangle", model.PropFrame.GetRectangle(
                    sectionName, ref fileName, ref matProp, ref t3, ref t2, ref color, ref notes, ref guid));
                break;

            case eFramePropType.Circle:
                RequireSuccess("PropFrame.GetCircle", model.PropFrame.GetCircle(
                    sectionName, ref fileName, ref matProp, ref t3, ref color, ref notes, ref guid));
                t2 = t3;
                break;

            case eFramePropType.I:
            {
                double tfVal = 0, twVal = 0, t2b = 0, tfb = 0;
                RequireSuccess("PropFrame.GetISection", model.PropFrame.GetISection(
                    sectionName, ref fileName, ref matProp, ref t3, ref t2, ref tfVal, ref twVal, ref t2b, ref tfb, ref color, ref notes, ref guid));
                tf = tfVal;
                tw = twVal;
                break;
            }

            case eFramePropType.Box:
            case eFramePropType.ConcreteBox:
            case eFramePropType.Cold_Box:
            {
                double tfVal = 0, twVal = 0;
                RequireSuccess("PropFrame.GetTube", model.PropFrame.GetTube(
                    sectionName, ref fileName, ref matProp, ref t3, ref t2, ref tfVal, ref twVal, ref color, ref notes, ref guid));
                tf = tfVal;
                tw = twVal;
                break;
            }

            case eFramePropType.Pipe:
            case eFramePropType.Cold_Pipe:
            {
                double twVal = 0;
                RequireSuccess("PropFrame.GetPipe", model.PropFrame.GetPipe(
                    sectionName, ref fileName, ref matProp, ref t3, ref twVal, ref color, ref notes, ref guid));
                t2 = t3;
                tw = twVal;
                break;
            }

            case eFramePropType.ConcretePipe:
            {
                double twVal = 0;
                RequireSuccess("PropFrame.GetConcretePipe", model.PropFrame.GetConcretePipe(
                    sectionName, ref fileName, ref matProp, ref t3, ref twVal, ref color, ref notes, ref guid));
                t2 = t3;
                tw = twVal;
                break;
            }

            case eFramePropType.General:
                RequireSuccess("PropFrame.GetGeneral", model.PropFrame.GetGeneral(
                    sectionName, ref fileName, ref matProp, ref t3, ref t2,
                    ref area, ref as2, ref as3, ref torsion, ref i22, ref i33,
                    ref s22, ref s33, ref z22, ref z33, ref r22, ref r33,
                    ref color, ref notes, ref guid));
                hasSectionProps = true;
                break;

            default:
                model.PropFrame.GetMaterial(sectionName, ref matProp);
                break;
        }

        if (!hasSectionProps)
        {
            var propsRet = model.PropFrame.GetSectProps(
                sectionName, ref area, ref as2, ref as3, ref torsion, ref i22, ref i33,
                ref s22, ref s33, ref z22, ref z33, ref r22, ref r33);
            if (propsRet != 0)
            {
                area = as2 = as3 = torsion = i22 = i33 = 0;
            }
        }

        double[] rawModifiers = [];
        var modRet = model.PropFrame.GetModifiers(sectionName, ref rawModifiers);
        var modifiers = modRet == 0
            ? ParseFrameModifiers(sectionName, rawModifiers)
            : new FrameSectionStiffnessModifiers(1, 1, 1, 1, 1, 1, 1, 1);

        var rebarType = ReadSectionRebarTypeCore(model, sectionName);
        FrameSectionRebarSummary? rebarSummary = rebarType switch
        {
            ConcreteRebarDesignType.Beam => new FrameSectionRebarSummary(
                rebarType,
                ReadConcreteBeamRebarCore(model, sectionName, length),
                null),
            ConcreteRebarDesignType.Column => new FrameSectionRebarSummary(
                rebarType,
                null,
                ReadConcreteColumnRebarCore(model, sectionName, length)),
            _ => null
        };

        return new DetailedFrameSectionInfo(
            ModelTextSanitizer.PreserveIdentifier(sectionName),
            propType.ToString(),
            ModelTextSanitizer.PreserveIdentifier(matProp),
            CanonicalLength(t3, length),
            CanonicalLength(t2, length),
            tf.HasValue ? CanonicalLength(tf.Value, length) : null,
            tw.HasValue ? CanonicalLength(tw.Value, length) : null,
            CanonicalArea(area, length),
            CanonicalArea(as2, length),
            CanonicalArea(as3, length),
            CanonicalInertia(torsion, length),
            CanonicalInertia(i22, length),
            CanonicalInertia(i33, length),
            rebarType,
            rebarSummary,
            modifiers);
    }

    private static (int ReturnCode, string[] Fields, int NumberRecords, string[] TableData) ReadDisplayTable(
        cSapModel model,
        string tableKey,
        string groupName)
    {
        string[] fieldKeyList = [];
        var tableVersion = 0;
        string[] fieldsKeysIncluded = [];
        var numberRecords = 0;
        string[] tableData = [];

        var ret = model.DatabaseTables.GetTableForDisplayArray(
            tableKey,
            ref fieldKeyList,
            groupName,
            ref tableVersion,
            ref fieldsKeysIncluded,
            ref numberRecords,
            ref tableData);

        return (ret, fieldsKeysIncluded ?? [], numberRecords, tableData ?? []);
    }

    private static ConcreteDesignOverwriteItemInfo ReadConcreteOverwriteItemCore(
        cSapModel model,
        string sanitizedCode,
        string normalizedKey,
        string frameName,
        int item)
    {
        var spec = ConcreteDesignCodeSchema.TryGetOverwriteSpec(normalizedKey, item);
        var key = spec?.Key ?? $"item_{item}";
        var label = spec?.Label ?? $"Overwrite Item {item}";

        if (!TryReadConcreteOverwriteForActiveCode(model, normalizedKey, frameName, item, out var value, out var progDet))
        {
            // QUIRK-02: Uninitialized frame before design/overwrite returns ret=1.
            return new ConcreteDesignOverwriteItemInfo(
                ModelTextSanitizer.PreserveIdentifier(frameName),
                sanitizedCode,
                item,
                key,
                label,
                Source: ConcreteDesignCodeSchema.SourceUninitializedDefault,
                ProgramDetermined: true,
                UserOverwriteValue: null,
                EffectiveValue: null,
                DisplayValue: null,
                Notes: "Frame overwrite record is uninitialized in ETABS (no design run or explicit overwrite assigned yet).");
        }

        var source = progDet
            ? ConcreteDesignCodeSchema.SourceProgramDefault
            : ConcreteDesignCodeSchema.SourceUserOverwrite;

        return new ConcreteDesignOverwriteItemInfo(
            ModelTextSanitizer.PreserveIdentifier(frameName),
            sanitizedCode,
            item,
            key,
            label,
            Source: source,
            ProgramDetermined: progDet,
            UserOverwriteValue: progDet ? null : value,
            EffectiveValue: value,
            DisplayValue: ConcreteDesignCodeSchema.FormatDisplayValue(spec?.EnumLabels, value),
            Notes: spec?.Notes);
    }

    private static bool TryReadConcreteOverwriteForActiveCode(
        cSapModel model,
        string normalizedKey,
        string frameName,
        int item,
        out double value,
        out bool progDet)
    {
        value = 0d;
        progDet = false;
        var ret = normalizedKey switch
        {
            "ACI318_19" => model.DesignConcrete.ACI318_19.GetOverwrite(frameName, item, ref value, ref progDet),
            "ACI318_14" => model.DesignConcrete.ACI318_14.GetOverwrite(frameName, item, ref value, ref progDet),
            "ACI318_08" => model.DesignConcrete.ACI318_08_IBC2009.GetOverwrite(frameName, item, ref value, ref progDet),
            "EUROCODE_2_2004" => model.DesignConcrete.Eurocode_2_2004.GetOverwrite(frameName, item, ref value, ref progDet),
            "AS_3600_2018" => model.DesignConcrete.AS_3600_2018.GetOverwrite(frameName, item, ref value, ref progDet),
            "AS_3600_09" => model.DesignConcrete.AS_3600_09.GetOverwrite(frameName, item, ref value, ref progDet),
            "BS8110_97" => model.DesignConcrete.BS8110_97.GetOverwrite(frameName, item, ref value, ref progDet),
            "IS_456_2000" => model.DesignConcrete.Indian_IS_456_2000.GetOverwrite(frameName, item, ref value, ref progDet),
            "CHINESE_2010" => model.DesignConcrete.Chinese_2010.GetOverwrite(frameName, item, ref value, ref progDet),
            "MEXICAN_RCDF_2017" => model.DesignConcrete.Mexican_RCDF_2017.GetOverwrite(frameName, item, ref value, ref progDet),
            "SP63_13330_2012" => model.DesignConcrete.SP63_13330_2012.GetOverwrite(frameName, item, ref value, ref progDet),
            "TS_500_2000_R2018" => model.DesignConcrete.TS_500_2000_R2018.GetOverwrite(frameName, item, ref value, ref progDet),
            _ => throw new EtabsMcpException(
                ErrorCode.InvalidDesignType,
                $"Active concrete design code '{normalizedKey}' is not mapped to a native ETABS overwrite interface.")
        };

        return ret == 0;
    }

    private static (double Value, bool ProgDet) ReadConcreteOverwriteForActiveCode(
        cSapModel model,
        string activeCode,
        string frameName,
        int item)
    {
        var key = NormalizeConcreteCodeKey(activeCode);
        if (!TryReadConcreteOverwriteForActiveCode(model, key, frameName, item, out var value, out var progDet))
        {
            RequireSuccess($"DesignConcrete.{key}.GetOverwrite", 1);
        }

        return (value, progDet);
    }

    private static void SetConcreteOverwriteForActiveCode(
        cSapModel model,
        string activeCode,
        string name,
        int item,
        double value,
        eItemType itemType = eItemType.Objects)
    {
        var key = NormalizeConcreteCodeKey(activeCode);
        var ret = key switch
        {
            "ACI318_19" => model.DesignConcrete.ACI318_19.SetOverwrite(name, item, value, itemType),
            "ACI318_14" => model.DesignConcrete.ACI318_14.SetOverwrite(name, item, value, itemType),
            "ACI318_08" => model.DesignConcrete.ACI318_08_IBC2009.SetOverwrite(name, item, value, itemType),
            "EUROCODE_2_2004" => model.DesignConcrete.Eurocode_2_2004.SetOverwrite(name, item, value, itemType),
            "AS_3600_2018" => model.DesignConcrete.AS_3600_2018.SetOverwrite(name, item, value, itemType),
            "AS_3600_09" => model.DesignConcrete.AS_3600_09.SetOverwrite(name, item, value, itemType),
            "BS8110_97" => model.DesignConcrete.BS8110_97.SetOverwrite(name, item, value, itemType),
            "IS_456_2000" => model.DesignConcrete.Indian_IS_456_2000.SetOverwrite(name, item, value, itemType),
            "CHINESE_2010" => model.DesignConcrete.Chinese_2010.SetOverwrite(name, item, value, itemType),
            "MEXICAN_RCDF_2017" => model.DesignConcrete.Mexican_RCDF_2017.SetOverwrite(name, item, value, itemType),
            "SP63_13330_2012" => model.DesignConcrete.SP63_13330_2012.SetOverwrite(name, item, value, itemType),
            "TS_500_2000_R2018" => model.DesignConcrete.TS_500_2000_R2018.SetOverwrite(name, item, value, itemType),
            _ => throw new EtabsMcpException(
                ErrorCode.InvalidDesignType,
                $"Active concrete design code '{activeCode}' is not mapped to a native ETABS overwrite interface.")
        };

        RequireSuccess($"DesignConcrete.{key}.SetOverwrite", ret);
    }

    private static bool TryReadConcretePreferenceForActiveCode(
        cSapModel model,
        string normalizedKey,
        int item,
        out double value)
    {
        value = 0d;
        var ret = normalizedKey switch
        {
            "ACI318_19" => model.DesignConcrete.ACI318_19.GetPreference(item, ref value),
            "ACI318_14" => model.DesignConcrete.ACI318_14.GetPreference(item, ref value),
            "ACI318_08" => model.DesignConcrete.ACI318_08_IBC2009.GetPreference(item, ref value),
            "EUROCODE_2_2004" => model.DesignConcrete.Eurocode_2_2004.GetPreference(item, ref value),
            "AS_3600_2018" => model.DesignConcrete.AS_3600_2018.GetPreference(item, ref value),
            "AS_3600_09" => model.DesignConcrete.AS_3600_09.GetPreference(item, ref value),
            "BS8110_97" => model.DesignConcrete.BS8110_97.GetPreference(item, ref value),
            "IS_456_2000" => model.DesignConcrete.Indian_IS_456_2000.GetPreference(item, ref value),
            "CHINESE_2010" => model.DesignConcrete.Chinese_2010.GetPreference(item, ref value),
            "MEXICAN_RCDF_2017" => model.DesignConcrete.Mexican_RCDF_2017.GetPreference(item, ref value),
            "SP63_13330_2012" => model.DesignConcrete.SP63_13330_2012.GetPreference(item, ref value),
            "TS_500_2000_R2018" => model.DesignConcrete.TS_500_2000_R2018.GetPreference(item, ref value),
            _ => throw new EtabsMcpException(
                ErrorCode.InvalidDesignType,
                $"Active concrete design code '{normalizedKey}' is not mapped to a native ETABS preference interface.")
        };

        return ret == 0;
    }

    private static double ReadConcretePreferenceForActiveCode(cSapModel model, string activeCode, int item)
    {
        var key = NormalizeConcreteCodeKey(activeCode);
        if (!TryReadConcretePreferenceForActiveCode(model, key, item, out var value))
        {
            RequireSuccess($"DesignConcrete.{key}.GetPreference", 1);
        }

        return value;
    }

    private static void SetConcretePreferenceForActiveCode(cSapModel model, string activeCode, int item, double value)
    {
        var key = NormalizeConcreteCodeKey(activeCode);
        var ret = key switch
        {
            "ACI318_19" => model.DesignConcrete.ACI318_19.SetPreference(item, value),
            "ACI318_14" => model.DesignConcrete.ACI318_14.SetPreference(item, value),
            "ACI318_08" => model.DesignConcrete.ACI318_08_IBC2009.SetPreference(item, value),
            "EUROCODE_2_2004" => model.DesignConcrete.Eurocode_2_2004.SetPreference(item, value),
            "AS_3600_2018" => model.DesignConcrete.AS_3600_2018.SetPreference(item, value),
            "AS_3600_09" => model.DesignConcrete.AS_3600_09.SetPreference(item, value),
            "BS8110_97" => model.DesignConcrete.BS8110_97.SetPreference(item, value),
            "IS_456_2000" => model.DesignConcrete.Indian_IS_456_2000.SetPreference(item, value),
            "CHINESE_2010" => model.DesignConcrete.Chinese_2010.SetPreference(item, value),
            "MEXICAN_RCDF_2017" => model.DesignConcrete.Mexican_RCDF_2017.SetPreference(item, value),
            "SP63_13330_2012" => model.DesignConcrete.SP63_13330_2012.SetPreference(item, value),
            "TS_500_2000_R2018" => model.DesignConcrete.TS_500_2000_R2018.SetPreference(item, value),
            _ => throw new EtabsMcpException(
                ErrorCode.InvalidDesignType,
                $"Active concrete design code '{activeCode}' is not mapped to a native ETABS preference interface.")
        };

        RequireSuccess($"DesignConcrete.{key}.SetPreference", ret);
    }

    // =========================================================================
    // Testable Internal Static Helpers (Pure, Zero Live COM Required)
    // =========================================================================

    internal static double FromCanonicalArea(double squareMeters, eLength target)
    {
        var oneMeterInTarget = FromCanonicalLength(1.0, target);
        return squareMeters * oneMeterInTarget * oneMeterInTarget;
    }

    internal static CanonicalValue CanonicalInertia(double value, eLength length)
    {
        var oneUnitInMeters = CanonicalLength(1.0, length).Value;
        return new CanonicalValue(value * Math.Pow(oneUnitInMeters, 4), "m4");
    }

    internal static void ValidateBeamRebarDefinition(ConcreteBeamRebarDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireNonEmptyParameter(definition.SectionName, nameof(definition.SectionName));
        RequireNonEmptyParameter(definition.LongitudinalRebarMaterial, nameof(definition.LongitudinalRebarMaterial));
        RequireNonEmptyParameter(definition.ConfinementRebarMaterial, nameof(definition.ConfinementRebarMaterial));

        RequireFiniteNonNegative(definition.CoverTopMeters, nameof(definition.CoverTopMeters));
        RequireFiniteNonNegative(definition.CoverBottomMeters, nameof(definition.CoverBottomMeters));
        RequireFiniteNonNegative(definition.TopLeftAreaSquareMeters, nameof(definition.TopLeftAreaSquareMeters));
        RequireFiniteNonNegative(definition.TopRightAreaSquareMeters, nameof(definition.TopRightAreaSquareMeters));
        RequireFiniteNonNegative(definition.BottomLeftAreaSquareMeters, nameof(definition.BottomLeftAreaSquareMeters));
        RequireFiniteNonNegative(definition.BottomRightAreaSquareMeters, nameof(definition.BottomRightAreaSquareMeters));
    }

    internal static void ValidateColumnRebarDefinition(ConcreteColumnRebarDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        RequireNonEmptyParameter(definition.SectionName, nameof(definition.SectionName));
        RequireNonEmptyParameter(definition.LongitudinalRebarMaterial, nameof(definition.LongitudinalRebarMaterial));
        RequireNonEmptyParameter(definition.ConfinementRebarMaterial, nameof(definition.ConfinementRebarMaterial));

        if (!Enum.IsDefined(definition.Pattern))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Column rebar pattern must be Rectangular (1) or Circular (2); received '{definition.Pattern}'.");
        }

        if (!Enum.IsDefined(definition.ConfinementType))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Column confinement type must be Ties (1) or Spiral (2); received '{definition.ConfinementType}'.");
        }

        RequireFiniteNonNegative(definition.CoverMeters, nameof(definition.CoverMeters));
        if (!double.IsFinite(definition.TieSpacingMeters) || definition.TieSpacingMeters <= 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"TieSpacingMeters must be finite and positive (received {definition.TieSpacingMeters}).");
        }

        if (definition.Pattern == ColumnRebarPattern.Circular && definition.NumberCircularBars < 3)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Circular column rebar requires NumberCircularBars >= 3 (received {definition.NumberCircularBars}).");
        }

        if (definition.Pattern == ColumnRebarPattern.Rectangular
            && (definition.NumberBarsAlong3Axis < 2 || definition.NumberBarsAlong2Axis < 2))
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidFilter,
                $"Rectangular column rebar requires NumberBarsAlong3Axis >= 2 and NumberBarsAlong2Axis >= 2 (received R3={definition.NumberBarsAlong3Axis}, R2={definition.NumberBarsAlong2Axis}).");
        }

        if (definition.Number2DirTieBars < 0 || definition.Number3DirTieBars < 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, "Tie bar leg counts cannot be negative.");
        }
    }

    /// <summary>
    /// Resolves and validates column longitudinal and confinement bar sizes against ETABS
    /// <c>PropRebar.GetNameList()</c>.
    /// Explicit nonexistent bar sizes ALWAYS fail validation; defaults are only selected when
    /// the caller leaves a bar size unspecified (null/whitespace).
    /// </summary>
    internal static (string RebarSize, string TieSize) ResolveColumnRebarSizes(
        string? requestedRebarSize,
        string? requestedTieSize,
        IReadOnlyList<string> availableBarNames)
    {
        if (availableBarNames is null || availableBarNames.Count == 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                "PropRebar.GetNameList() returned no rebar bar definitions. Define rebar sizes in ETABS before calling SetRebarColumn.");
        }

        var normalizedAvailable = availableBarNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedAvailable.Length == 0)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                "PropRebar.GetNameList() returned only blank rebar names.");
        }

        var rebarSize = ResolveSingleBarSize(requestedRebarSize, "RebarSize", normalizedAvailable, PreferredMainRebarSizes);
        var tieSize = ResolveSingleBarSize(requestedTieSize, "TieSize", normalizedAvailable, PreferredTieRebarSizes);
        return (rebarSize, tieSize);
    }

    private static string ResolveSingleBarSize(
        string? requested,
        string parameterName,
        string[] available,
        string[] preferredDefaults)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var trimmed = requested.Trim();
            var match = available.FirstOrDefault(name => string.Equals(name, trimmed, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidIdentifier,
                    $"{parameterName} '{trimmed}' does not exist in PropRebar.GetNameList(). Available rebar sizes: [{string.Join(", ", available)}].");
            }

            return match;
        }

        foreach (var candidate in preferredDefaults)
        {
            var match = available.FirstOrDefault(name => string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return available[0];
    }

    internal static ConcreteRebarDesignType MapConcreteRebarType(int rawType) => rawType switch
    {
        1 => ConcreteRebarDesignType.Column,
        2 => ConcreteRebarDesignType.Beam,
        _ => ConcreteRebarDesignType.None
    };

    internal static string MapFrameDesignProcedureName(int procedureCode) => procedureCode switch
    {
        1 => "SteelFrame",
        2 => "ConcreteFrame",
        3 => "CompositeBeam",
        4 => "SteelJoist",
        7 => "NoDesign",
        13 => "CompositeColumn",
        _ => $"Unknown({procedureCode})"
    };

    internal static string NormalizeConcreteCodeKey(string? codeName)
    {
        if (string.IsNullOrWhiteSpace(codeName))
        {
            return string.Empty;
        }

        var token = codeName.Trim().ToUpperInvariant().Replace("-", " ").Replace("_", " ");
        if (token.Contains("ACI 318 19", StringComparison.Ordinal) || token.Contains("ACI318 19", StringComparison.Ordinal))
        {
            return "ACI318_19";
        }

        if (token.Contains("ACI 318 14", StringComparison.Ordinal) || token.Contains("ACI318 14", StringComparison.Ordinal))
        {
            return "ACI318_14";
        }

        if (token.Contains("ACI 318 08", StringComparison.Ordinal) || token.Contains("IBC2009", StringComparison.Ordinal))
        {
            return "ACI318_08";
        }

        if (token.Contains("EUROCODE 2", StringComparison.Ordinal) || token.Contains("EN 1992", StringComparison.Ordinal))
        {
            return "EUROCODE_2_2004";
        }

        if (token.Contains("AS 3600 2018", StringComparison.Ordinal) || token.Contains("AS3600 2018", StringComparison.Ordinal))
        {
            return "AS_3600_2018";
        }

        if (token.Contains("AS 3600 09", StringComparison.Ordinal) || token.Contains("AS 3600 2009", StringComparison.Ordinal))
        {
            return "AS_3600_09";
        }

        if (token.Contains("BS 8110", StringComparison.Ordinal) || token.Contains("BS8110", StringComparison.Ordinal))
        {
            return "BS8110_97";
        }

        if (token.Contains("IS 456", StringComparison.Ordinal))
        {
            return "IS_456_2000";
        }

        if (token.Contains("CHINESE", StringComparison.Ordinal) || token.Contains("GB 50010", StringComparison.Ordinal))
        {
            return "CHINESE_2010";
        }

        if (token.Contains("MEXICAN", StringComparison.Ordinal) || token.Contains("RCDF", StringComparison.Ordinal))
        {
            return "MEXICAN_RCDF_2017";
        }

        if (token.Contains("SP 63", StringComparison.Ordinal) || token.Contains("SP63", StringComparison.Ordinal))
        {
            return "SP63_13330_2012";
        }

        if (token.Contains("TS 500", StringComparison.Ordinal))
        {
            return "TS_500_2000_R2018";
        }

        return token.Replace(" ", "_");
    }

    internal static FrameSectionStiffnessModifiers ParseFrameModifiers(string sectionName, double[]? rawModifiers)
    {
        if (rawModifiers is null || rawModifiers.Length < 8)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"PropFrame.GetModifiers for '{sectionName}' returned {rawModifiers?.Length ?? 0} values; expected 8.");
        }

        return new FrameSectionStiffnessModifiers(
            rawModifiers[0],
            rawModifiers[1],
            rawModifiers[2],
            rawModifiers[3],
            rawModifiers[4],
            rawModifiers[5],
            rawModifiers[6],
            rawModifiers[7]);
    }

    internal static DesignCapabilityStatusResult CreateShearWallUnsupportedStatus(string capability) =>
        new(
            capability,
            IsSupported: false,
            StatusCode: DesignCapabilityStatus.NativeOapiUnsupported,
            Message: $"ETABSv1.dll 22.7 cDesignShearWall does not expose {capability} (StartDesign, GetCode, SetCode, and GetResultsAvailable do not exist in the native OAPI).",
            SuggestedWorkaround: "Run Shear Wall Design interactively in ETABS UI or open a model with pre-run shear-wall design results, then read pier/spandrel summaries via GetPierSummaryResults / GetSpandrelSummaryResults.");

    internal static IReadOnlyList<ShearWallPierDesignSummary> MapShearWallPierSummaryRows(
        eForce force,
        eLength length,
        string[] story,
        string[] pierLabel,
        string[] station,
        string[] designType,
        string[] pierSecType,
        string[] edgeBar,
        string[] endBar,
        double[] barSpacing,
        double[] reinfPercent,
        double[] currPercent,
        double[] dcRatio,
        string[] pierLeg,
        double[] asLeft,
        double[] asRight,
        double[] shearAv,
        double[] stressCompLeft,
        double[] stressCompRight,
        double[] stressLimitLeft,
        double[] stressLimitRight,
        string[] warnMsg,
        string[] errMsg)
    {
        var count = story.Length;
        RequireAlignedResultArrays(
            "DesignShearWall.GetPierSummaryResults",
            count,
            story, pierLabel, station, designType, pierSecType, edgeBar, endBar,
            barSpacing, reinfPercent, currPercent, dcRatio, pierLeg,
            asLeft, asRight, shearAv, stressCompLeft, stressCompRight,
            stressLimitLeft, stressLimitRight, warnMsg, errMsg);

        return Enumerable.Range(0, count).Select(i => new ShearWallPierDesignSummary(
            ModelTextSanitizer.PreserveIdentifier(story[i]),
            ModelTextSanitizer.PreserveIdentifier(pierLabel[i]),
            ModelTextSanitizer.SanitizeDisplayText(station[i]),
            ModelTextSanitizer.SanitizeDisplayText(designType[i]),
            ModelTextSanitizer.SanitizeDisplayText(pierSecType[i]),
            ModelTextSanitizer.SanitizeDisplayText(edgeBar[i]),
            ModelTextSanitizer.SanitizeDisplayText(endBar[i]),
            CanonicalLength(barSpacing[i], length),
            reinfPercent[i],
            currPercent[i],
            dcRatio[i],
            ModelTextSanitizer.PreserveIdentifier(pierLeg[i]),
            CanonicalArea(asLeft[i], length),
            CanonicalArea(asRight[i], length),
            CanonicalAreaPerLength(shearAv[i], length),
            CanonicalForcePerArea(stressCompLeft[i], force, length),
            CanonicalForcePerArea(stressCompRight[i], force, length),
            CanonicalForcePerArea(stressLimitLeft[i], force, length),
            CanonicalForcePerArea(stressLimitRight[i], force, length),
            Optional(warnMsg[i]),
            Optional(errMsg[i]))).ToArray();
    }

    internal static IReadOnlyList<ShearWallSpandrelDesignSummary> MapShearWallSpandrelSummaryRows(
        eForce force,
        eLength length,
        string[] story,
        string[] spandrel,
        string[] station,
        double[] topRebar,
        double[] topRebarRatio,
        string[] topRebarCombo,
        double[] muTop,
        double[] botRebar,
        double[] botRebarRatio,
        string[] botRebarCombo,
        double[] muBot,
        double[] aVert,
        double[] aHorz,
        string[] shearCombo,
        double[] vu,
        double[] aDiag,
        string[] shearDiagCombo,
        double[] vuDiag,
        string[] warnMsg,
        string[] errMsg)
    {
        var count = story.Length;
        RequireAlignedResultArrays(
            "DesignShearWall.GetSpandrelSummaryResults",
            count,
            story, spandrel, station, topRebar, topRebarRatio, topRebarCombo, muTop,
            botRebar, botRebarRatio, botRebarCombo, muBot, aVert, aHorz, shearCombo,
            vu, aDiag, shearDiagCombo, vuDiag, warnMsg, errMsg);

        return Enumerable.Range(0, count).Select(i => new ShearWallSpandrelDesignSummary(
            ModelTextSanitizer.PreserveIdentifier(story[i]),
            ModelTextSanitizer.PreserveIdentifier(spandrel[i]),
            ModelTextSanitizer.SanitizeDisplayText(station[i]),
            CanonicalArea(topRebar[i], length),
            topRebarRatio[i],
            ModelTextSanitizer.PreserveIdentifier(topRebarCombo[i]),
            CanonicalMoment(muTop[i], force, length),
            CanonicalArea(botRebar[i], length),
            botRebarRatio[i],
            ModelTextSanitizer.PreserveIdentifier(botRebarCombo[i]),
            CanonicalMoment(muBot[i], force, length),
            CanonicalAreaPerLength(aVert[i], length),
            CanonicalAreaPerLength(aHorz[i], length),
            ModelTextSanitizer.PreserveIdentifier(shearCombo[i]),
            CanonicalForce(vu[i], force),
            CanonicalArea(aDiag[i], length),
            ModelTextSanitizer.PreserveIdentifier(shearDiagCombo[i]),
            CanonicalForce(vuDiag[i], force),
            Optional(warnMsg[i]),
            Optional(errMsg[i]))).ToArray();
    }

    internal static SlabPunchingShearReport ParsePunchingShearTable(
        string[]? fieldsKeysIncluded,
        int numberRecords,
        string[]? tableData,
        eForce forceUnit,
        eLength lengthUnit)
    {
        if (fieldsKeysIncluded is null || fieldsKeysIncluded.Length == 0 || numberRecords <= 0 || tableData is null || tableData.Length == 0)
        {
            return new SlabPunchingShearReport(
                PunchingShearTableKey,
                HasResults: false,
                Results: [],
                StatusMessage: "No punching shear design results are available. Run analysis and concrete slab design first.");
        }

        var columnCount = fieldsKeysIncluded.Length;
        if (tableData.Length < numberRecords * columnCount)
        {
            throw new EtabsMcpException(
                ErrorCode.ApiCallFailed,
                $"Table '{PunchingShearTableKey}' returned {tableData.Length} cells for {numberRecords} records x {columnCount} fields.");
        }

        var fieldMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var c = 0; c < columnCount; c++)
        {
            if (!string.IsNullOrWhiteSpace(fieldsKeysIncluded[c]))
            {
                fieldMap[fieldsKeysIncluded[c].Trim()] = c;
            }
        }

        var results = new List<SlabPunchingShearResult>(numberRecords);
        for (var row = 0; row < numberRecords; row++)
        {
            var rowOffset = row * columnCount;
            string? Cell(string key) => fieldMap.TryGetValue(key, out var col) ? tableData[rowOffset + col] : null;

            var story = ModelTextSanitizer.PreserveIdentifier(Cell("Story") ?? string.Empty);
            var point = ModelTextSanitizer.PreserveIdentifier(Cell("Point") ?? string.Empty);
            var globalX = TryParseDouble(Cell("GlobalX")) ?? 0d;
            var globalY = TryParseDouble(Cell("GlobalY")) ?? 0d;
            var status = ModelTextSanitizer.SanitizeDisplayText(Cell("Status") ?? string.Empty);
            var ratio = TryParseDouble(Cell("Ratio"));
            var numRails = TryParseInt(Cell("NumRails"));
            var studPerRail = TryParseInt(Cell("StudPerRail"));
            var shrStrMax = TryParseDouble(Cell("ShrStrMax"));
            var shrStrCap = TryParseDouble(Cell("ShrStrCap"));
            var depth = TryParseDouble(Cell("Depth"));
            var perimeter = TryParseDouble(Cell("Perimeter"));

            results.Add(new SlabPunchingShearResult(
                story,
                point,
                CanonicalLength(globalX, lengthUnit),
                CanonicalLength(globalY, lengthUnit),
                Optional(Cell("ReinfType") ?? string.Empty),
                status,
                ratio,
                numRails,
                studPerRail,
                Optional(Cell("Combo") ?? string.Empty),
                shrStrMax.HasValue ? CanonicalForcePerArea(shrStrMax.Value, forceUnit, lengthUnit) : null,
                shrStrCap.HasValue ? CanonicalForcePerArea(shrStrCap.Value, forceUnit, lengthUnit) : null,
                depth.HasValue ? CanonicalLength(depth.Value, lengthUnit) : null,
                perimeter.HasValue ? CanonicalLength(perimeter.Value, lengthUnit) : null,
                Optional(Cell("Location") ?? string.Empty)));
        }

        return new SlabPunchingShearReport(PunchingShearTableKey, HasResults: results.Count > 0, Results: results);
    }

    internal static IReadOnlyList<string> ParseStrengthCombosFromTable(
        string[]? fieldsKeysIncluded,
        int numberRecords,
        string[]? tableData)
    {
        if (fieldsKeysIncluded is null || fieldsKeysIncluded.Length == 0 || numberRecords <= 0 || tableData is null || tableData.Length == 0)
        {
            return [];
        }

        var columnCount = fieldsKeysIncluded.Length;
        if (tableData.Length < numberRecords * columnCount)
        {
            return [];
        }

        var comboCol = Array.FindIndex(
            fieldsKeysIncluded,
            key => string.Equals(key, "ComboName", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Combo", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Name", StringComparison.OrdinalIgnoreCase));

        if (comboCol < 0)
        {
            return [];
        }

        var typeCol = Array.FindIndex(
            fieldsKeysIncluded,
            key => string.Equals(key, "ComboType", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "DesignType", StringComparison.OrdinalIgnoreCase));

        var combos = new List<string>(numberRecords);
        for (var row = 0; row < numberRecords; row++)
        {
            var rowOffset = row * columnCount;
            if (typeCol >= 0)
            {
                var comboType = tableData[rowOffset + typeCol];
                if (!string.IsNullOrWhiteSpace(comboType)
                    && !comboType.Contains("Strength", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            var name = tableData[rowOffset + comboCol];
            if (!string.IsNullOrWhiteSpace(name))
            {
                combos.Add(ModelTextSanitizer.PreserveIdentifier(name));
            }
        }

        return combos.Distinct(StringComparer.Ordinal).ToArray();
    }

    private static void RequireNonEmptyParameter(string? value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new EtabsMcpException(ErrorCode.InvalidIdentifier, $"Parameter '{paramName}' must not be empty or whitespace.");
        }
    }

    private static void RequireFiniteNonNegative(double value, string paramName)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Parameter '{paramName}' must be finite and non-negative (received {value}).");
        }
    }

    private static double? TryParseDouble(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        if (trimmed is "N/C" or "N/A" or "-" or "--")
        {
            return null;
        }

        return double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed)
            ? parsed
            : null;
    }

    private static int? TryParseInt(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
