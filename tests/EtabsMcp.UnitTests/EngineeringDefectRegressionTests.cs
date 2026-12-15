using System.Reflection;
using ETABSv1;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Gateway;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Units;

namespace EtabsMcp.UnitTests;

public sealed class EngineeringDefectRegressionTests
{
    // -----------------------------------------------------------------------
    // ENG-02 — Concrete shear (Av/s) and torsion (At/s) reinforcement units
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(eLength.m, 1.0, 1.0)]
    [InlineData(eLength.mm, 0.001, 1e-6)]
    [InlineData(eLength.inch, 0.0254, 0.0254 * 0.0254)]
    [InlineData(eLength.ft, 0.3048, 0.3048 * 0.3048)]
    public void ENG02_Concrete_beam_rebar_converts_longitudinal_as_area_and_shear_torsion_as_area_per_length(
        eLength lengthUnit,
        double expectedLengthFactor,
        double expectedAreaFactor)
    {
        var method = typeof(EtabsGateway).GetMethod("MapConcreteBeamDesignSummaries", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        const double rawLongitudinal = 1200.0;
        const double rawAvOverS = 1.5;
        const double rawAtOverS = 0.75;

        var summaries = (IReadOnlyList<ConcreteBeamDesignSummary>)method!.Invoke(null,
        [
            1, lengthUnit,
            new[] { "B1" }, new[] { 10.0 },
            new[] { "U1" }, new[] { rawLongitudinal }, new[] { rawLongitudinal }, new[] { rawLongitudinal }, new[] { rawLongitudinal },
            new[] { "U1" }, new[] { rawLongitudinal }, new[] { rawLongitudinal }, new[] { rawLongitudinal }, new[] { rawLongitudinal },
            new[] { "U2" }, new[] { rawAvOverS }, new[] { rawAvOverS }, new[] { rawAvOverS }, new[] { rawAvOverS },
            new[] { "U3" }, new[] { rawLongitudinal },
            new[] { "U4" }, new[] { rawAtOverS },
            new[] { "" }, new[] { "" }
        ])!;

        var row = Assert.Single(summaries);

        // Longitudinal reinforcement: L^2 -> m2
        Assert.Equal("m2", row.TopArea.Unit);
        Assert.Equal(rawLongitudinal * expectedAreaFactor, row.TopArea.Value, 12);
        Assert.Equal("m2", row.BottomArea.Unit);
        Assert.Equal(rawLongitudinal * expectedAreaFactor, row.BottomArea.Value, 12);
        Assert.Equal("m2", row.TorsionLongitudinalArea.Unit);
        Assert.Equal(rawLongitudinal * expectedAreaFactor, row.TorsionLongitudinalArea.Value, 12);

        // Transverse shear & torsion reinforcement (Av/s, At/s): L^2/L = L -> m2/m
        Assert.Equal("m2/m", row.MajorShearArea.Unit);
        Assert.Equal(rawAvOverS * expectedLengthFactor, row.MajorShearArea.Value, 12);
        Assert.Equal("m2/m", row.MajorShearAreaRequired.Unit);
        Assert.Equal(rawAvOverS * expectedLengthFactor, row.MajorShearAreaRequired.Value, 12);
        Assert.Equal("m2/m", row.MajorShearAreaMinimum.Unit);
        Assert.Equal(rawAvOverS * expectedLengthFactor, row.MajorShearAreaMinimum.Value, 12);
        Assert.Equal("m2/m", row.MajorShearAreaProvided.Unit);
        Assert.Equal(rawAvOverS * expectedLengthFactor, row.MajorShearAreaProvided.Value, 12);
        Assert.Equal("m2/m", row.TorsionTotalArea.Unit);
        Assert.Equal(rawAtOverS * expectedLengthFactor, row.TorsionTotalArea.Value, 12);
    }

    [Theory]
    [InlineData(eLength.m, 1.0, 1.0)]
    [InlineData(eLength.mm, 0.001, 1e-6)]
    [InlineData(eLength.inch, 0.0254, 0.0254 * 0.0254)]
    [InlineData(eLength.ft, 0.3048, 0.3048 * 0.3048)]
    public void ENG02_Concrete_column_rebar_converts_pmm_as_area_and_shear_as_area_per_length(
        eLength lengthUnit,
        double expectedLengthFactor,
        double expectedAreaFactor)
    {
        var method = typeof(EtabsGateway).GetMethod("MapConcreteColumnDesignSummaries", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        const double rawPmmArea = 2400.0;
        const double rawAvMaj = 1.2;
        const double rawAvMin = 0.8;

        var summaries = (IReadOnlyList<ConcreteColumnDesignSummary>)method!.Invoke(null,
        [
            1, lengthUnit,
            new[] { "C1" }, new[] { 1 }, new[] { 3.0 },
            new[] { "PMM1" }, new[] { rawPmmArea }, new[] { 0.75 },
            new[] { "V2C" }, new[] { rawAvMaj },
            new[] { "V3C" }, new[] { rawAvMin },
            new[] { "" }, new[] { "" }
        ])!;

        var row = Assert.Single(summaries);
        Assert.Equal("m2", row.PmmArea.Unit);
        Assert.Equal(rawPmmArea * expectedAreaFactor, row.PmmArea.Value, 12);
        Assert.Equal("m2/m", row.MajorShearArea.Unit);
        Assert.Equal(rawAvMaj * expectedLengthFactor, row.MajorShearArea.Value, 12);
        Assert.Equal("m2/m", row.MinorShearArea.Unit);
        Assert.Equal(rawAvMin * expectedLengthFactor, row.MinorShearArea.Value, 12);
    }

    // -----------------------------------------------------------------------
    // ENG-03 — Explicit engineering parameters (no silent defaults)
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ENG03_Create_model_batch_rejects_omitted_engineering_defaults_before_any_mutation()
    {
        var session = new SessionStateMachine();
        session.Connect(ConnectionOwnership.StartedByServer);
        var editor = new CountingEditor();
        var service = new ModelEditingService(editor, session, new PathAllowlist([Path.GetTempPath()]));
        await service.CreateModelAsync("kN-m-C");

        var operations = new[]
        {
            // Missing thermalCoefficient (only 2 values instead of 3)
            new BatchModelOperation("add_material", Name: "C30", Type: "Concrete", Values: [30_000_000, 0.2]),
            // Missing shellType on slab and wall sections
            new BatchModelOperation("add_slab_section", Name: "S200", Ref: "C30", Values: [0.2]),
            new BatchModelOperation("add_wall_section", Name: "W250", Ref: "C30", Values: [0.25]),
            // Missing semiRigid flag on diaphragm
            new BatchModelOperation("add_diaphragm", Name: "D1"),
            // Missing selfWeightMultiplier on load pattern
            new BatchModelOperation("add_load_pattern", Name: "DEAD", Type: "Dead"),
            // Missing scaleFactor on load case
            new BatchModelOperation("add_load_case", Name: "DL", Ref: "DEAD"),
            // Missing explicit flags on set_mass_source
            new BatchModelOperation("set_mass_source", Names: ["DEAD"], Values: [1.0])
        };

        var result = await service.ExecuteBatchAsync(operations);

        Assert.Equal(BatchExecutionStatus.FailedBeforeMutation, result.Status);
        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(0, editor.MutationCount);
        Assert.NotNull(result.ValidationErrors);
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_material" && e.Message.Contains("thermalCoefficientPerC", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_slab_section" && e.Message.Contains("shellType", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_wall_section" && e.Message.Contains("shellType", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_diaphragm" && e.Message.Contains("semiRigid", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_load_pattern" && e.Message.Contains("selfWeightMultiplier", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "add_load_case" && e.Message.Contains("scaleFactor", StringComparison.Ordinal));
        Assert.Contains(result.ValidationErrors, e => e.Op == "set_mass_source" && e.Message.Contains("elementMass", StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // ENG-04 — Frame & shell temperature vs temperature gradient units
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData(eTemperature.C, eLength.m, 18.0, 18.0, 18.0)]
    [InlineData(eTemperature.C, eLength.mm, 0.02, 0.02, 20.0)]
    [InlineData(eTemperature.F, eLength.inch, 18.0, 10.0, 10.0 / 0.0254)]
    [InlineData(eTemperature.F, eLength.ft, 18.0, 10.0, 10.0 / 0.3048)]
    public void ENG04_Temperature_and_temperature_gradient_convert_correctly_across_unit_systems(
        eTemperature temperature,
        eLength length,
        double rawValue,
        double expectedUniformC,
        double expectedGradientCPerM)
    {
        var uniformFrame = EtabsGateway.MapTemperatureLoad("frame", "F1", "TEMP", 1, rawValue, temperature, length);
        Assert.Equal("Temperature", uniformFrame.LoadType);
        Assert.Null(uniformFrame.Direction);
        Assert.Equal("C", uniformFrame.Components["value"].Unit);
        Assert.Equal(expectedUniformC, uniformFrame.Components["value"].Value, 10);

        var gradientFrame2 = EtabsGateway.MapTemperatureLoad("frame", "F1", "TEMP", 2, rawValue, temperature, length);
        Assert.Equal("TemperatureGradient", gradientFrame2.LoadType);
        Assert.Equal(2, gradientFrame2.Direction);
        Assert.Equal("C/m", gradientFrame2.Components["value"].Unit);
        Assert.Equal(expectedGradientCPerM, gradientFrame2.Components["value"].Value, 10);

        var gradientArea3 = EtabsGateway.MapTemperatureLoad("area", "A1", "TEMP", 3, rawValue, temperature, length);
        Assert.Equal("TemperatureGradient", gradientArea3.LoadType);
        Assert.Equal(3, gradientArea3.Direction);
        Assert.Equal("C/m", gradientArea3.Components["value"].Unit);
        Assert.Equal(expectedGradientCPerM, gradientArea3.Components["value"].Value, 10);
    }

    // -----------------------------------------------------------------------
    // ENG-05 — Physical numerical read-back tolerance across unit round trips
    // -----------------------------------------------------------------------

    [Fact]
    public async Task ENG05_Readback_accepts_unit_roundtrip_floating_point_noise_on_end_offsets_and_scale_factors()
    {
        using var fixture = new RoundTripFixture();
        // Simulate kip-ft-F and kip-in-F round-trip noise (e.g. 1e-15 m drift)
        fixture.Gateway.EndOffsetNoiseMeters = 1e-15;
        fixture.Gateway.ScaleFactorNoise = 1e-14;
        fixture.Gateway.EndOffsets["F1"] = new(false, 0, 0, 0);
        fixture.Gateway.LoadCases["CASE1"] = new(["Load"], ["DEAD"], [1.0]);
        fixture.Gateway.LoadPatterns.Add("DEAD");
        fixture.Gateway.ResponseCombos["COMBO1"] = new(["LoadCase"], ["CASE1"], [1.0]);

        var ops = new[]
        {
            new ChangeSetOperation("modify_frame_end_offsets", "op1", "F1", AutomaticEndOffsets: false, EndOffsetStartMeters: 0.3, EndOffsetEndMeters: 0.45, RigidZoneFactor: 0.5),
            new ChangeSetOperation("modify_load_case", "op2", "CASE1", LoadTypes: ["Load"], LoadNames: ["DEAD"], LoadScaleFactors: [1.2]),
            new ChangeSetOperation("modify_load_combo", "op3", "COMBO1", CombinationTermTypes: ["LoadCase"], CombinationTermNames: ["CASE1"], CombinationScaleFactors: [1.4])
        };

        var preview = await fixture.Service.PreviewAsync("cs-roundtrip", "r0", ops);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);
        var result = await fixture.Service.ApplyAsync("cs-roundtrip", preview.ConfirmationToken);

        Assert.Equal(["op1", "op2", "op3"], result.AppliedOperationIds);
    }

    [Fact]
    public async Task ENG05_Readback_still_rejects_real_engineering_discrepancies_as_partial_mutation()
    {
        using var fixture = new RoundTripFixture();
        // 0.1 mm discrepancy (1e-4 m) is a real engineering mismatch, well above 1e-9 m tolerance
        fixture.Gateway.EndOffsetNoiseMeters = 1e-4;
        fixture.Gateway.EndOffsets["F1"] = new(false, 0, 0, 0);

        var op = new ChangeSetOperation("modify_frame_end_offsets", "op1", "F1", AutomaticEndOffsets: false, EndOffsetStartMeters: 0.3, EndOffsetEndMeters: 0.45, RigidZoneFactor: 0.5);
        var preview = await fixture.Service.PreviewAsync("cs-mismatch", "r0", [op]);
        fixture.ApprovalGate.Approve(preview.ConfirmationToken);

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => fixture.Service.ApplyAsync("cs-mismatch", preview.ConfirmationToken));
        Assert.Equal(ErrorCode.PartialMutation, error.Code);
    }

    // -----------------------------------------------------------------------
    // ENG-06 — Material thermal expansion coefficient conversion (1/C -> 1/F)
    // -----------------------------------------------------------------------

    [Fact]
    public void ENG06_Thermal_expansion_coefficient_converts_from_per_celsius_to_per_fahrenheit()
    {
        const double steelAlphaPerC = 1.17e-5; // 1/C
        Assert.Equal(steelAlphaPerC, EtabsUnitConverter.FromCanonicalThermalCoefficient(steelAlphaPerC, eTemperature.C), 15);
        Assert.Equal(6.5e-6, EtabsUnitConverter.FromCanonicalThermalCoefficient(steelAlphaPerC, eTemperature.F), 15);
    }

    private sealed class CountingEditor : IEtabsModelEditor
    {
        public int MutationCount { get; private set; }
        public Task CreateModelAsync(string units, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddIsotropicMaterialAsync(string name, string type, double elasticModulus, double poissonRatio, double thermalCoefficient, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddRectangularFrameSectionAsync(string name, string material, double depthMeters, double widthMeters, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddSlabSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddWallSectionAsync(string name, string material, double thicknessMeters, string shellType, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task<string> AddPointAsync(string name, double xMeters, double yMeters, double zMeters, CancellationToken cancellationToken = default) { MutationCount++; return Task.FromResult(name); }
        public Task<string> AddFrameAsync(string name, string startPoint, string endPoint, string section, CancellationToken cancellationToken = default) { MutationCount++; return Task.FromResult(name); }
        public Task<string> AddAreaAsync(string name, IReadOnlyList<string> pointNames, string property, CancellationToken cancellationToken = default) { MutationCount++; return Task.FromResult(name); }
        public Task AddDiaphragmAsync(string name, bool semiRigid, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddPierLabelAsync(string name, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddSpandrelLabelAsync(string name, bool isMultiStory, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignAreaDiaphragmAsync(string areaName, string diaphragmName, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignAreaPierAsync(string areaName, string pierName, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignAreaSpandrelAsync(string areaName, string spandrelName, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddLoadPatternAsync(string name, string type, double selfWeightMultiplier, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddGridSystemAsync(string name, double originXMeters, double originYMeters, double rotationDegrees, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task SetStoriesAsync(IReadOnlyList<string> names, IReadOnlyList<double> heightsMeters, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddStaticLoadCaseAsync(string name, string loadPattern, double scaleFactor, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AddLoadCombinationAsync(string name, int type, IReadOnlyList<string> cases, IReadOnlyList<double> scaleFactors, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task SetMassSourceAsync(bool elementMass, bool additionalMass, bool loadPatterns, IReadOnlyList<string> patterns, IReadOnlyList<double> multipliers, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignPointLoadAsync(string pointName, string pattern, IReadOnlyList<double> forceMomentVector, bool replace, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task AssignAreaUniformLoadAsync(string areaName, string pattern, double valueKnPerM2, bool replace, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
        public Task SaveAsAsync(string path, CancellationToken cancellationToken = default) { MutationCount++; return Task.CompletedTask; }
    }

    private sealed class RoundTripFixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"etabs-eng05-{Guid.NewGuid():N}");
        public NoisyChangeGateway Gateway { get; } = new();
        public SessionStateMachine Session { get; } = new();
        public InMemoryHumanApprovalGate ApprovalGate { get; } = new();
        public ChangeSetService Service { get; }

        public RoundTripFixture()
        {
            Directory.CreateDirectory(root);
            var model = Path.Combine(root, "model.edb");
            File.WriteAllText(model, "fixture");
            Session.Connect(ConnectionOwnership.StartedByServer);
            Session.OpenModel(model);
            Service = new(Gateway, new DummyLifecycle(), Session, new PathAllowlist([root]), new ConfirmationTokenStore(approvalGate: ApprovalGate));
        }

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private sealed class NoisyChangeGateway : IEtabsChangeGateway
    {
        public double EndOffsetNoiseMeters { get; set; }
        public double ScaleFactorNoise { get; set; }
        public Dictionary<string, FrameEndOffsetState> EndOffsets { get; } = [];
        public Dictionary<string, StaticLoadCaseState> LoadCases { get; } = [];
        public HashSet<string> LoadPatterns { get; } = [];
        public Dictionary<string, ResponseComboState> ResponseCombos { get; } = [];

        public Task<bool> IsModelLockedAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<string?> GetFrameSectionAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<bool> FrameSectionExistsAsync(string sectionName, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task SetFrameSectionAsync(string frameName, string sectionName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool[]?> GetPointRestraintAsync(string pointName, CancellationToken cancellationToken = default) => Task.FromResult<bool[]?>(null);
        public Task SetPointRestraintAsync(string pointName, IReadOnlyList<bool> degreesOfFreedom, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<FrameReleaseState?> GetFrameReleasesAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult<FrameReleaseState?>(null);
        public Task SetFrameReleasesAsync(string frameName, IReadOnlyList<bool> start, IReadOnlyList<bool> end, IReadOnlyList<double> partialStart, IReadOnlyList<double> partialEnd, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<FrameEndOffsetState?> GetFrameEndOffsetAsync(string frameName, CancellationToken cancellationToken = default) => Task.FromResult(EndOffsets.TryGetValue(frameName, out var v) ? v : null);
        public Task SetFrameEndOffsetAsync(string frameName, FrameEndOffsetState value, CancellationToken cancellationToken = default)
        {
            EndOffsets[frameName] = new FrameEndOffsetState(
                value.Automatic,
                value.StartMeters + EndOffsetNoiseMeters,
                value.EndMeters - EndOffsetNoiseMeters,
                value.RigidZoneFactor);
            return Task.CompletedTask;
        }
        public Task<StaticLoadCaseState?> GetStaticLoadCaseAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(LoadCases.TryGetValue(caseName, out var v) ? v : null);
        public Task<bool> LoadPatternExistsAsync(string patternName, CancellationToken cancellationToken = default) => Task.FromResult(LoadPatterns.Contains(patternName));
        public Task SetStaticLoadCaseAsync(string caseName, StaticLoadCaseState value, CancellationToken cancellationToken = default)
        {
            LoadCases[caseName] = new StaticLoadCaseState(value.Types, value.Names, value.ScaleFactors.Select(s => s + ScaleFactorNoise).ToArray());
            return Task.CompletedTask;
        }
        public Task<ResponseComboState?> GetResponseComboAsync(string comboName, CancellationToken cancellationToken = default) => Task.FromResult(ResponseCombos.TryGetValue(comboName, out var v) ? v : null);
        public Task<bool> LinearStaticLoadCaseExistsAsync(string caseName, CancellationToken cancellationToken = default) => Task.FromResult(LoadCases.ContainsKey(caseName));
        public Task SetResponseComboAsync(string comboName, ResponseComboState value, CancellationToken cancellationToken = default)
        {
            ResponseCombos[comboName] = new ResponseComboState(value.TermTypes, value.TermNames, value.ScaleFactors.Select(s => s + ScaleFactorNoise).ToArray());
            return Task.CompletedTask;
        }
        public Task DeleteFrameAsync(string frameName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RenameFrameAsync(string frameName, string newName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveCurrentAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsChangeAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class DummyLifecycle : IEtabsGateway
    {
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> StartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<EtabsMcp.Domain.Gateway.EtabsConnectionInfo> AttachAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> HeartbeatAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task OpenModelAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CloseAsync(bool save, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
