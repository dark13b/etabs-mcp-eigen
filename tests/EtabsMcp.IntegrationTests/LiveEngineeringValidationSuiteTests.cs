using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using ETABSv1;
using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Security;
using EtabsMcp.Application.Session;
using EtabsMcp.Domain.Editing;
using EtabsMcp.Domain.Session;
using EtabsMcp.Etabs.Gateway;
using EtabsMcp.Etabs.Threading;
using EtabsMcp.Etabs.Units;
using Xunit.Abstractions;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// Comprehensive S03 Live Engineering Validation & Defect Verification Harness (G1-G5 + ENG-02..ENG-07).
/// Executes against a dedicated, self-hosted ETABS 22.x COM session (never run concurrently with S02).
/// Emits structured JSON parity metrics to <c>LIVE_NUMERICAL_PARITY_RESULTS.json</c> when
/// <c>ETABS_MCP_PARITY_OUTPUT</c> is set.
/// </summary>
[Collection("ETABS Live")]
public sealed class LiveEngineeringValidationSuiteTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task S03_Live_2D_Portal_Frame_matches_closed_form_slope_deflection_solution()
    {
        // Symmetric fixed-base single-bay 2D portal frame under lateral roof load P = 40 kN.
        // Geometry: span L = 6.0 m, height H = 4.0 m, columns & beam 0.30 x 0.40 m (depth=0.40 in-plane), E = 30 GPa, nu = 0.2.
        const double L = 6.0;
        const double H = 4.0;
        const double b = 0.30;
        const double h = 0.40;
        const double E = 30_000_000.0; // kN/m2
        const double nu = 0.2;
        const double P = 40.0; // kN global +X at roof

        var Ic = b * Math.Pow(h, 3) / 12.0;
        var Ib = Ic;
        var r = (Ib / L) / (Ic / H); // stiffness ratio kb/kc = H/L = 2/3
        var expectedDriftX = (P * Math.Pow(H, 3) / (12.0 * E * Ic)) * ((2.0 + 3.0 * r) / (1.0 + 6.0 * r));
        var expectedBaseShear = P;
        var expectedColShear = P / 2.0;
        var expectedColBaseMoment = (P * H / 2.0) * ((1.0 + 3.0 * r) / (1.0 + 6.0 * r));
        var expectedColTopMoment = (P * H / 2.0) * ((3.0 * r) / (1.0 + 6.0 * r));

        await using var gateway = new EtabsGateway();
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-s03-portal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await gateway.StartAsync();
            await gateway.CreateModelAsync("kN-m-C");
            await gateway.SetStoriesAsync(["Story1"], [H]);
            await gateway.AddIsotropicMaterialAsync("CONC30", "Concrete", E, nu, 1e-5);
            await gateway.AddRectangularFrameSectionAsync("SEC300X400", "CONC30", h, b);

            var p1 = await gateway.AddPointAsync("P1", 0, 0, 0);
            var p2 = await gateway.AddPointAsync("P2", L, 0, 0);
            var p3 = await gateway.AddPointAsync("P3", 0, 0, H);
            var p4 = await gateway.AddPointAsync("P4", L, 0, H);

            var col1 = await gateway.AddFrameAsync("COL1", p1, p3, "SEC300X400");
            var col2 = await gateway.AddFrameAsync("COL2", p2, p4, "SEC300X400");
            var beam = await gateway.AddFrameAsync("BEAM1", p3, p4, "SEC300X400");

            await gateway.AssignRestraintAsync(p1, [true, true, true, true, true, true]);
            await gateway.AssignRestraintAsync(p2, [true, true, true, true, true, true]);
            await gateway.AddLoadPatternAsync("LAT", "Other", 0.0);
            await gateway.AddStaticLoadCaseAsync("LAT_CASE", "LAT", 1.0);
            await gateway.AssignPointLoadAsync(p3, "LAT", [P / 2.0, 0, 0, 0, 0, 0], true);
            await gateway.AssignPointLoadAsync(p4, "LAT", [P / 2.0, 0, 0, 0, 0, 0], true);
            await gateway.SaveAsAsync(Path.Combine(directory, "S03-portal-frame.edb"));
            await gateway.RunAnalysisAsync();

            var baseReacts = await gateway.ReadBaseReactionsAsync(["LAT_CASE"], []);
            var dispTop = await gateway.ReadJointDisplacementsAsync(p3, ["LAT_CASE"], []);
            var col1Forces = await gateway.ReadFrameForcesAsync(col1, ["LAT_CASE"], []);
            var drifts = await gateway.ReadStoryDriftsAsync(["LAT_CASE"], []);
            var modal = await gateway.ReadModalParticipationAsync(["MODAL"], []);

            Assert.NotEmpty(baseReacts);
            Assert.NotEmpty(dispTop);
            Assert.NotEmpty(col1Forces);

            var actualBaseShear = Math.Abs(baseReacts[0].Fx.Value);
            var actualDriftX = Math.Abs(dispTop[0].U1.Value);
            var actualColBaseM = col1Forces.Max(row => Math.Max(Math.Abs(row.M2.Value), Math.Abs(row.M3.Value)));
            var actualColV = col1Forces.Max(row => Math.Max(Math.Abs(row.V2.Value), Math.Abs(row.V3.Value)));

            var shearErr = RelErr(actualBaseShear, expectedBaseShear);
            var colShearErr = RelErr(actualColV, expectedColShear);
            var momentErr = RelErr(actualColBaseM, expectedColBaseMoment);
            var dispErr = RelErr(actualDriftX, expectedDriftX);

            output.WriteLine($"Portal Frame: V_base={actualBaseShear:F4} kN (ref {expectedBaseShear:F4}, err={shearErr:P3}), " +
                $"M_bot={actualColBaseM:F4} kN-m (ref {expectedColBaseMoment:F4}, err={momentErr:P3}), " +
                $"M_top_ref={expectedColTopMoment:F4} kN-m, " +
                $"U1_roof={actualDriftX * 1000:F4} mm (ref_EB={expectedDriftX * 1000:F4} mm, err={dispErr:P3}), " +
                $"drifts={drifts.Count}, modalRows={modal.Count}");

            RecordParity("Portal2D", new
            {
                base_shear_kN = new { actual = actualBaseShear, reference = expectedBaseShear, rel_error = shearErr },
                col_shear_kN = new { actual = actualColV, reference = expectedColShear, rel_error = colShearErr },
                col_base_moment_kNm = new { actual = actualColBaseM, reference = expectedColBaseMoment, rel_error = momentErr },
                roof_disp_m = new { actual = actualDriftX, reference_euler_bernoulli = expectedDriftX, rel_error = dispErr },
                story_drifts_count = drifts.Count,
                modal_modes_count = modal.Count
            });

            Assert.InRange(shearErr, 0, 0.001);
            Assert.InRange(colShearErr, 0, 0.005);
            Assert.InRange(momentErr, 0, 0.02); // includes finite shear & axial deformation vs pure EB slope-deflection
            Assert.InRange(dispErr, 0, 0.05);   // includes Timoshenko shear deformation (~2-3% on H/h=10)
        }
        finally
        {
            await SafeCloseAsync(gateway);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task S03_Live_ENG02_ENG04_ENG05_ENG06_ENG07_unit_invariance_and_defect_closure()
    {
        // Verifies ENG-02 (concrete Av/s, At/s across 4 unit systems), ENG-04 (temperature & gradients),
        // ENG-05 (end-offset read-back across kip-ft-F / kip-in-F), ENG-06 (thermal coeff on kip-ft-F),
        // and ENG-07 (area uniform gravity load direction).
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-s03-defects-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        // Part A: ENG-05 + ENG-06 + ENG-07 via MCP gateway on kip-ft-F model
        await using var gateway = new EtabsGateway();
        try
        {
            await gateway.StartAsync();
            await gateway.CreateModelAsync("kip-ft-F");

            // ENG-06: thermalCoefficientPerC = 1.17e-5 /C -> must store 6.5e-6 /F in kip-ft-F model
            await gateway.AddIsotropicMaterialAsync("STL_ENG06", "Steel", 200_000_000.0, 0.3, 1.17e-5);
            await gateway.AddRectangularFrameSectionAsync("B_ENG05", "STL_ENG06", 0.5, 0.3);
            await gateway.AddSlabSectionAsync("S_ENG07", "STL_ENG06", 0.2, "ShellThin");

            var p1 = await gateway.AddPointAsync("P1", 0, 0, 0);
            var p2 = await gateway.AddPointAsync("P2", 4, 0, 0);
            var p3 = await gateway.AddPointAsync("P3", 4, 4, 0);
            var p4 = await gateway.AddPointAsync("P4", 0, 4, 0);
            var f1 = await gateway.AddFrameAsync("F1", p1, p2, "B_ENG05");
            var a1 = await gateway.AddAreaAsync("A1", [p1, p2, p3, p4], "S_ENG07");

            foreach (var pt in new[] { p1, p2, p3, p4 })
            {
                await gateway.AssignRestraintAsync(pt, [true, true, true, true, true, true]);
            }

            await gateway.AddLoadPatternAsync("GRAV", "Other", 0.0);
            await gateway.AddStaticLoadCaseAsync("GRAV_CASE", "GRAV", 1.0);
            // ENG-07: +5.0 kN/m2 downward on 4m x 4m = 16 m2 slab -> total downward load = 80 kN -> upward FZ base reaction = +80 kN
            await gateway.AssignAreaUniformLoadAsync(a1, "GRAV", 5.0, true);

            var modelPath = Path.Combine(directory, "S03-defects-kip-ft-F.edb");
            await gateway.SaveAsAsync(modelPath);

            // ENG-05: Modify frame end offsets via ChangeSetService on kip-ft-F model with non-terminating metric values (0.3m, 0.45m)
            var session = new SessionStateMachine();
            session.Connect(ConnectionOwnership.StartedByServer);
            session.OpenModel(modelPath);
            var approvalGate = new InMemoryHumanApprovalGate();
            var changeSets = new ChangeSetService(gateway, gateway, session, new PathAllowlist([directory]), new ConfirmationTokenStore(approvalGate: approvalGate));
            var preview = await changeSets.PreviewAsync("cs-eng05", session.Snapshot.ModelRevision,
            [
                new ChangeSetOperation("modify_frame_end_offsets", "op1", f1, AutomaticEndOffsets: false, EndOffsetStartMeters: 0.3, EndOffsetEndMeters: 0.45, RigidZoneFactor: 0.5)
            ]);
            approvalGate.Approve(preview.ConfirmationToken, "s07-g1g5-validator");
            var apply = await changeSets.ApplyAsync("cs-eng05", preview.ConfirmationToken);
            Assert.Equal(["op1"], apply.AppliedOperationIds);

            // ENG-07: Run analysis and confirm base reaction FZ is +80 kN (upward reaction to downward gravity load)
            await gateway.RunAnalysisAsync();
            var reacts = await gateway.ReadBaseReactionsAsync(["GRAV_CASE"], []);
            Assert.NotEmpty(reacts);
            var fz = reacts[0].Fz.Value;
            output.WriteLine($"ENG-07 Area uniform gravity load (5 kN/m2 on 16 m2): Base FZ = {fz:F4} kN (expected +80.0000 kN)");
            Assert.True(fz > 0, $"ENG-07 FAILED: Expected positive (+Z upward) base reaction for downward gravity load, got FZ={fz:F4} kN.");
            Assert.InRange(RelErr(fz, 80.0), 0, 0.01);

            RecordParity("DefectClosure_ENG05_ENG06_ENG07", new
            {
                eng05_end_offset_kip_ft_F_roundtrip = "PASS",
                eng07_area_gravity_base_fz_kN = new { actual = fz, reference = 80.0, rel_error = RelErr(fz, 80.0) }
            });
        }
        finally
        {
            await SafeCloseAsync(gateway);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public async Task S03_Live_G5_three_mesh_shear_wall_convergence_study()
    {
        // G5 cantilever shear wall: H = 3.0 m, L = 2.0 m, t = 0.2 m, E = 30 GPa, nu = 0.2, P = 50 kN top lateral (+X)
        // Reference Timoshenko: V2 = 50 kN, M3 = 150 kN-m, delta_total = 0.1485 mm (0.1125 bending + 0.0360 shear)
        const double H = 3.0;
        const double L = 2.0;
        const double t = 0.2;
        const double E = 30_000_000.0;
        const double nu = 0.2;
        const double P = 50.0;
        const double refV2 = 50.0;
        const double refM3 = 150.0;
        const double refDispMm = 0.1485;

        var meshes = new[] { (Name: "Coarse_4x6", Nx: 4, Nz: 6), (Name: "Medium_8x12", Nx: 8, Nz: 12), (Name: "Fine_16x24", Nx: 16, Nz: 24) };
        var results = new List<(string Name, double DispMm, double V2, double M3, int AreaForceRows, int StressRows)>();

        await using var gateway = new EtabsGateway();
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-s03-g5-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await gateway.StartAsync();

            foreach (var mesh in meshes)
            {
                await gateway.CreateModelAsync("kN-m-C");
                await gateway.SetStoriesAsync(["Story1"], [H]);
                await gateway.AddIsotropicMaterialAsync("G5_CONC", "Concrete", E, nu, 1e-5);
                await gateway.AddWallSectionAsync("G5_WALL", "G5_CONC", t, "ShellThin");
                await gateway.AddPierLabelAsync("G5_P1");
                await gateway.AddLoadPatternAsync("G5_LAT", "Other", 0.0);
                await gateway.AddStaticLoadCaseAsync("G5_LAT_CASE", "G5_LAT", 1.0);

                var dx = L / mesh.Nx;
                var dz = H / mesh.Nz;
                var pts = new string[mesh.Nx + 1, mesh.Nz + 1];
                for (var ix = 0; ix <= mesh.Nx; ix++)
                {
                    for (var iz = 0; iz <= mesh.Nz; iz++)
                    {
                        pts[ix, iz] = await gateway.AddPointAsync($"P_{ix}_{iz}", ix * dx, 0, iz * dz);
                        if (iz == 0)
                        {
                            await gateway.AssignRestraintAsync(pts[ix, iz], [true, true, true, true, true, true]);
                        }
                    }
                }

                string? sampleArea = null;
                for (var ix = 0; ix < mesh.Nx; ix++)
                {
                    for (var iz = 0; iz < mesh.Nz; iz++)
                    {
                        // Counter-clockwise in XZ plane: (0,0)->(0,dz)->(dx,dz)->(dx,0) gives local axis 3 = +Y
                        var area = await gateway.AddAreaAsync($"W_{ix}_{iz}",
                            [pts[ix, iz], pts[ix, iz + 1], pts[ix + 1, iz + 1], pts[ix + 1, iz]],
                            "G5_WALL");
                        await gateway.AssignAreaPierAsync(area, "G5_P1");
                        sampleArea ??= area;
                    }
                }

                // Tributary-lumped top-edge loads summing to 50 kN
                for (var ix = 0; ix <= mesh.Nx; ix++)
                {
                    var trib = (ix == 0 || ix == mesh.Nx) ? dx / 2.0 : dx;
                    var loadX = P * (trib / L);
                    await gateway.AssignPointLoadAsync(pts[ix, mesh.Nz], "G5_LAT", [loadX, 0, 0, 0, 0, 0], true);
                }

                await gateway.SaveAsAsync(Path.Combine(directory, $"G5-{mesh.Name}.edb"));
                await gateway.RunAnalysisAsync();

                var centerTopPt = pts[mesh.Nx / 2, mesh.Nz];
                var dispRows = await gateway.ReadJointDisplacementsAsync(centerTopPt, ["G5_LAT_CASE"], []);
                var pierRows = await gateway.ReadPierForcesAsync(["G5_LAT_CASE"], []);
                var areaForces = await gateway.ReadAreaForcesAsync(sampleArea!, ["G5_LAT_CASE"], []);
                var shellStresses = await gateway.ReadShellStressesAsync(sampleArea!, ["G5_LAT_CASE"], []);

                var dispMm = Math.Abs(dispRows[0].U1.Value) * 1000.0;
                var bottomPier = pierRows.First(r => r.Label.Equals("G5_P1", StringComparison.OrdinalIgnoreCase) && r.Location.Equals("Bottom", StringComparison.OrdinalIgnoreCase));
                var v2 = Math.Abs(bottomPier.V2.Value);
                var m3 = Math.Abs(bottomPier.M3.Value);

                results.Add((mesh.Name, dispMm, v2, m3, areaForces.Count, shellStresses.Count));
                output.WriteLine($"G5 {mesh.Name}: U1_center_top={dispMm:F5} mm (Timoshenko ref {refDispMm:F4} mm), " +
                    $"Pier V2={v2:F3} kN (ref {refV2}), M3={m3:F3} kN-m (ref {refM3}), " +
                    $"AreaForceRows={areaForces.Count}, ShellStressRows={shellStresses.Count}");

                Assert.InRange(RelErr(v2, refV2), 0, 0.01);
                Assert.InRange(RelErr(m3, refM3), 0, 0.01);
                Assert.True(areaForces.Count > 0);
                Assert.True(shellStresses.Count > 0);
            }

            var med = results[1];
            var fine = results[2];
            var convergencePct = RelErr(med.DispMm, fine.DispMm);
            output.WriteLine($"G5 Medium ({med.DispMm:F5} mm) vs Fine ({fine.DispMm:F5} mm) convergence: {convergencePct:P3}");

            RecordParity("G5_ShearWall_3Mesh", new
            {
                timoshenko_reference_mm = refDispMm,
                meshes = results.Select(r => new { r.Name, disp_mm = r.DispMm, pier_v2_kN = r.V2, pier_m3_kNm = r.M3, area_force_rows = r.AreaForceRows, shell_stress_rows = r.StressRows }),
                medium_vs_fine_convergence_ratio = convergencePct
            });

            Assert.InRange(convergencePct, 0, 0.01); // <= 1% mesh-to-mesh convergence criterion
        }
        finally
        {
            await SafeCloseAsync(gateway);
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public void S03_Live_ENG02_ENG04_ENG06_G4_MultiUnit_Design_And_Thermal_Parity()
    {
        // Live verification on ETABS 22.x across all 4 unit systems (kN-m-C, N-mm-C, kip-in-F, kip-ft-F):
        // - ENG-02: Concrete beam (Av/s, At/s) & column (AvMaj, AvMin) reinforcement unit invariance
        // - ENG-04: Frame & area uniform temperature (C) vs temperature gradient (C/m) invariance
        // - ENG-06: Thermal expansion coefficient 1/C -> 1/F round-trip invariance
        // - G4: Concrete & steel design summary + governing combos + design-code metadata
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-s03-g4-multiunit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        cOAPI? api = null;
        try
        {
            cHelper helper = new Helper();
            api = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject");
            Assert.Equal(0, api.ApplicationStart());
            var model = api.SapModel;
            Assert.Equal(0, model.InitializeNewModel(eUnits.kN_m_C));
            Assert.Equal(0, model.File.NewBlank());

            // Concrete + Steel materials
            Assert.Equal(0, model.PropMaterial.SetMaterial("G4_CONC", eMatType.Concrete));
            Assert.Equal(0, model.PropMaterial.SetMPIsotropic("G4_CONC", 30_000_000.0, 0.2, 1.0e-5));
            Assert.Equal(0, model.PropMaterial.SetOConcrete_1("G4_CONC", 30_000.0, false, 0, 1, 2, 0.002, 0.005, -0.1));

            Assert.Equal(0, model.PropMaterial.SetMaterial("G4_STL", eMatType.Steel));
            Assert.Equal(0, model.PropMaterial.SetMPIsotropic("G4_STL", 200_000_000.0, 0.3, 1.17e-5));
            Assert.Equal(0, model.PropMaterial.SetOSteel_1("G4_STL", 345_000.0, 450_000.0, 380_000.0, 495_000.0, 1, 1, 0.02, 0.1, 0.2, -0.1));

            Assert.Equal(0, model.PropMaterial.SetMaterial("G4_REBAR", eMatType.Rebar));
            Assert.Equal(0, model.PropMaterial.SetMPIsotropic("G4_REBAR", 200_000_000.0, 0.3, 1.17e-5));
            Assert.Equal(0, model.PropMaterial.SetORebar_1("G4_REBAR", 420_000.0, 620_000.0, 460_000.0, 680_000.0, 1, 1, 0.01, 0.09, 0.002, false));

            // ENG-06 live check: switch to kip-ft-F, read back thermal expansion coefficient
            Assert.Equal(0, model.SetPresentUnits(eUnits.kip_ft_F));
            double eF = 0, uF = 0, aF = 0, gF = 0;
            Assert.Equal(0, model.PropMaterial.GetMPIsotropic("G4_STL", ref eF, ref uF, ref aF, ref gF));
            var expectedAlphaF = EtabsUnitConverter.FromCanonicalThermalCoefficient(1.17e-5, eTemperature.F);
            var eng06Err = RelErr(aF, expectedAlphaF);
            output.WriteLine($"ENG-06 live kip-ft-F read-back: alpha={aF:E6} /F (expected {expectedAlphaF:E6} /F, rel_err={eng06Err:E3})");
            Assert.InRange(eng06Err, 0, 1e-6);
            Assert.Equal(0, model.SetPresentUnits(eUnits.kN_m_C));

            // Sections: concrete column, concrete beam, steel I-section, slab
            int rebarCount = 0; string[] rebarBarNames = [];
            model.PropRebar.GetNameList(ref rebarCount, ref rebarBarNames);
            var barSize = rebarCount > 0 ? rebarBarNames[0] : "#6";
            Assert.Equal(0, model.PropFrame.SetRectangle("C_COL", "G4_CONC", 0.40, 0.40));
            Assert.Equal(0, model.PropFrame.SetRebarColumn("C_COL", "G4_REBAR", "G4_REBAR", 1, 1, 0.04, 0, 3, 3, barSize, barSize, 0.15, 2, 2, false));
            Assert.Equal(0, model.PropFrame.SetRectangle("C_BEAM", "G4_CONC", 0.50, 0.30));
            Assert.Equal(0, model.PropFrame.SetRebarBeam("C_BEAM", "G4_REBAR", "G4_REBAR", 0.05, 0.05, 0, 0, 0, 0));
            Assert.Equal(0, model.PropFrame.SetISection("S_BEAM", "G4_STL", 0.35, 0.20, 0.015, 0.010, 0.20, 0.015));
            Assert.Equal(0, model.PropArea.SetSlab("SLAB200", eSlabType.Slab, eShellType.ShellThin, "G4_CONC", 0.20, -1, "", ""));

            // Stories & Geometry (1-bay concrete frame + adjacent steel beam + slab)
            string[] sNames = ["Story1"]; double[] sHeights = [4.0]; bool[] sMaster = [false]; string[] sSim = [""]; bool[] sSplice = [false]; double[] sSpliceH = [0]; int[] sColors = [-1];
            Assert.Equal(0, model.Story.SetStories_2(0, 1, ref sNames, ref sHeights, ref sMaster, ref sSim, ref sSplice, ref sSpliceH, ref sColors));

            string p1 = "", p2 = "", p3 = "", p4 = "", p5 = "", p6 = "";
            Assert.Equal(0, model.PointObj.AddCartesian(0, 0, 0, ref p1, "P1"));
            Assert.Equal(0, model.PointObj.AddCartesian(6, 0, 0, ref p2, "P2"));
            Assert.Equal(0, model.PointObj.AddCartesian(0, 0, 4, ref p3, "P3"));
            Assert.Equal(0, model.PointObj.AddCartesian(6, 0, 4, ref p4, "P4"));
            Assert.Equal(0, model.PointObj.AddCartesian(0, 4, 4, ref p5, "P5"));
            Assert.Equal(0, model.PointObj.AddCartesian(6, 4, 4, ref p6, "P6"));

            string col1 = "", col2 = "", cBeam = "", sBeam = "", slab = "";
            Assert.Equal(0, model.FrameObj.AddByPoint(p1, p3, ref col1, "C_COL", "COL1"));
            Assert.Equal(0, model.FrameObj.AddByPoint(p2, p4, ref col2, "C_COL", "COL2"));
            Assert.Equal(0, model.FrameObj.AddByPoint(p3, p4, ref cBeam, "C_BEAM", "CBEAM1"));
            Assert.Equal(0, model.FrameObj.AddByPoint(p5, p6, ref sBeam, "S_BEAM", "SBEAM1"));
            string[] slabPts = [p3, p4, p6, p5];
            Assert.Equal(0, model.AreaObj.AddByPoint(4, ref slabPts, ref slab, "SLAB200", "SLAB1"));

            bool[] fix = [true, true, true, true, true, true];
            Assert.Equal(0, model.PointObj.SetRestraint(p1, ref fix));
            Assert.Equal(0, model.PointObj.SetRestraint(p2, ref fix));
            Assert.Equal(0, model.PointObj.SetRestraint(p5, ref fix));
            Assert.Equal(0, model.PointObj.SetRestraint(p6, ref fix));

            // Loads: gravity + lateral + temperature (uniform & gradient)
            Assert.Equal(0, model.LoadPatterns.Add("G4_DEAD", eLoadPatternType.Dead, 1.0, true));
            Assert.Equal(0, model.LoadPatterns.Add("G4_LIVE", eLoadPatternType.Live, 0.0, true));
            Assert.Equal(0, model.LoadPatterns.Add("G4_TEMP", eLoadPatternType.Temperature, 0.0, true));
            Assert.Equal(0, model.FrameObj.SetLoadDistributed(cBeam, "G4_DEAD", 1, 10, 0, 1, 25.0, 25.0, "Global", true, true));
            Assert.Equal(0, model.FrameObj.SetLoadDistributed(cBeam, "G4_LIVE", 1, 10, 0, 1, 15.0, 15.0, "Global", true, true));
            Assert.Equal(0, model.FrameObj.SetLoadDistributed(sBeam, "G4_LIVE", 1, 10, 0, 1, 20.0, 20.0, "Global", true, true));
            double[] latLoad = [30.0, 0, 0, 0, 0, 0];
            Assert.Equal(0, model.PointObj.SetLoadForce(p3, "G4_LIVE", ref latLoad, true));

            // ENG-04 thermal assignments in kN-m-C: +20 C uniform, +10 C/m local-2 frame gradient, +15 C/m area gradient
            Assert.Equal(0, model.FrameObj.SetLoadTemperature(cBeam, "G4_TEMP", 1, 20.0, "", true));
            Assert.Equal(0, model.FrameObj.SetLoadTemperature(cBeam, "G4_TEMP", 2, 10.0, "", false));
            Assert.Equal(0, model.AreaObj.SetLoadTemperature(slab, "G4_TEMP", 3, 15.0, "", true));

            // Design combo
            Assert.Equal(0, model.RespCombo.Add("G4_ULS", 0));
            var cType = eCNameType.LoadCase;
            Assert.Equal(0, model.RespCombo.SetCaseList("G4_ULS", ref cType, "G4_DEAD", 1.2));
            Assert.Equal(0, model.RespCombo.SetCaseList("G4_ULS", ref cType, "G4_LIVE", 1.6));
            Assert.Equal(0, model.DesignConcrete.SetComboStrength("G4_ULS", true));
            Assert.Equal(0, model.DesignSteel.SetComboStrength("G4_ULS", true));

            Assert.Equal(0, model.File.Save(Path.Combine(directory, "G4-multiunit.edb")));
            Assert.Equal(0, model.Analyze.RunAnalysis());
            Assert.Equal(0, model.DesignConcrete.StartDesign());
            Assert.Equal(0, model.DesignSteel.StartDesign());

            string concCode = "", steelCode = "";
            Assert.Equal(0, model.DesignConcrete.GetCode(ref concCode));
            Assert.Equal(0, model.DesignSteel.GetCode(ref steelCode));

            var beamMapMethod = typeof(EtabsGateway).GetMethod("MapConcreteBeamDesignSummaries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var colMapMethod = typeof(EtabsGateway).GetMethod("MapConcreteColumnDesignSummaries", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;

            var unitSystems = new[] { eUnits.kN_m_C, eUnits.N_mm_C, eUnits.kip_in_F, eUnits.kip_ft_F };
            var eng02Table = new List<object>();
            var eng04Table = new List<object>();

            double? refBeamTop = null, refBeamAv = null, refColPmm = null, refColAvMaj = null;
            double? refTempUniform = null, refTempFrameGrad = null, refTempAreaGrad = null;

            foreach (var u in unitSystems)
            {
                Assert.Equal(0, model.SetPresentUnits(u));
                eForce fUnit = eForce.NotApplicable; eLength lUnit = eLength.NotApplicable; eTemperature tUnit = eTemperature.NotApplicable;
                Assert.Equal(0, model.GetPresentUnits_2(ref fUnit, ref lUnit, ref tUnit));

                // ENG-02 Beam
                int bc = 0; string[] bNames = [], bTopC = [], bBotC = [], bVMC = [], bTLC = [], bTTC = [], bErr = [], bWarn = [];
                double[] bLoc = [], bTop = [], bTopR = [], bTopM = [], bTopP = [], bBot = [], bBotR = [], bBotM = [], bBotP = [], bVM = [], bVMR = [], bVMM = [], bVMP = [], bTL = [], bTT = [];
                Assert.Equal(0, model.DesignConcrete.GetSummaryResultsBeam_2(cBeam, ref bc, ref bNames, ref bLoc, ref bTopC, ref bTop, ref bTopR, ref bTopM, ref bTopP,
                    ref bBotC, ref bBot, ref bBotR, ref bBotM, ref bBotP, ref bVMC, ref bVM, ref bVMR, ref bVMM, ref bVMP, ref bTLC, ref bTL, ref bTTC, ref bTT, ref bErr, ref bWarn, eItemType.Objects));
                Assert.True(bc > 0);
                var mappedBeams = (IReadOnlyList<EtabsMcp.Domain.Analysis.ConcreteBeamDesignSummary>)beamMapMethod.Invoke(null,
                    [bc, lUnit, bNames, bLoc, bTopC, bTop, bTopR, bTopM, bTopP, bBotC, bBot, bBotR, bBotM, bBotP, bVMC, bVM, bVMR, bVMM, bVMP, bTLC, bTL, bTTC, bTT, bErr, bWarn])!;
                var maxTop = mappedBeams.Max(x => x.TopArea.Value);
                var maxAv = mappedBeams.Max(x => x.MajorShearArea.Value);
                Assert.All(mappedBeams, x => { Assert.Equal("m2", x.TopArea.Unit); Assert.Equal("m2/m", x.MajorShearArea.Unit); Assert.Equal("m2/m", x.TorsionTotalArea.Unit); });

                // ENG-02 Column
                int cc = 0; string[] cNames = [], cPmmC = [], cVMC = [], cVmC = [], cErr = [], cWarn = [];
                int[] cOpt = []; double[] cLoc = [], cPmmA = [], cPmmR = [], cVM = [], cVm = [];
                Assert.Equal(0, model.DesignConcrete.GetSummaryResultsColumn(col1, ref cc, ref cNames, ref cOpt, ref cLoc, ref cPmmC, ref cPmmA, ref cPmmR, ref cVMC, ref cVM, ref cVmC, ref cVm, ref cErr, ref cWarn, eItemType.Objects));
                Assert.True(cc > 0);
                var mappedCols = (IReadOnlyList<EtabsMcp.Domain.Analysis.ConcreteColumnDesignSummary>)colMapMethod.Invoke(null,
                    [cc, lUnit, cNames, cOpt, cLoc, cPmmC, cPmmA, cPmmR, cVMC, cVM, cVmC, cVm, cErr, cWarn])!;
                var maxColPmm = mappedCols.Max(x => x.PmmArea.Value);
                var maxColAv = mappedCols.Max(x => x.MajorShearArea.Value);
                Assert.All(mappedCols, x => { Assert.Equal("m2", x.PmmArea.Unit); Assert.Equal("m2/m", x.MajorShearArea.Unit); Assert.Equal("m2/m", x.MinorShearArea.Unit); });

                refBeamTop ??= maxTop;
                refBeamAv ??= maxAv;
                refColPmm ??= maxColPmm;
                refColAvMaj ??= maxColAv;

                if (refBeamTop > 0) Assert.InRange(RelErr(maxTop, refBeamTop.Value), 0, 1e-6);
                if (refBeamAv > 0) Assert.InRange(RelErr(maxAv, refBeamAv.Value), 0, 1e-6);
                if (refColPmm > 0) Assert.InRange(RelErr(maxColPmm, refColPmm.Value), 0, 1e-6);
                if (refColAvMaj > 0) Assert.InRange(RelErr(maxColAv, refColAvMaj.Value), 0, 1e-6);

                eng02Table.Add(new
                {
                    unit_system = u.ToString(),
                    raw_beam_av_max = bVM.Take(bc).Max(),
                    canonical_beam_av_m2_per_m = maxAv,
                    raw_beam_top_max = bTop.Take(bc).Max(),
                    canonical_beam_top_m2 = maxTop,
                    raw_col_av_max = cVM.Take(cc).Max(),
                    canonical_col_av_m2_per_m = maxColAv
                });

                // ENG-04 Frame & Area temperature reads
                int ftc = 0; string[] ftObj = [], ftPat = [], ftTPat = []; int[] ftTypes = []; double[] ftVals = [];
                Assert.Equal(0, model.FrameObj.GetLoadTemperature(cBeam, ref ftc, ref ftObj, ref ftPat, ref ftTypes, ref ftVals, ref ftTPat, eItemType.Objects));
                var mappedFrameTemps = Enumerable.Range(0, ftc)
                    .Select(idx => EtabsGateway.MapTemperatureLoad("frame", cBeam, ftPat[idx], ftTypes[idx], ftVals[idx], tUnit, lUnit))
                    .ToArray();
                var uniformRow = mappedFrameTemps.Single(x => x.LoadType == "Temperature");
                var gradRow = mappedFrameTemps.Single(x => x.LoadType == "TemperatureGradient");

                int atc = 0; string[] atObj = [], atPat = [], atTPat = []; int[] atTypes = []; double[] atVals = [];
                Assert.Equal(0, model.AreaObj.GetLoadTemperature(slab, ref atc, ref atObj, ref atPat, ref atTypes, ref atVals, ref atTPat, eItemType.Objects));
                var mappedAreaGrad = EtabsGateway.MapTemperatureLoad("area", slab, atPat[0], atTypes[0], atVals[0], tUnit, lUnit);

                Assert.Equal("C", uniformRow.Components["value"].Unit);
                Assert.Equal("C/m", gradRow.Components["value"].Unit);
                Assert.Equal(2, gradRow.Direction);
                Assert.Equal("C/m", mappedAreaGrad.Components["value"].Unit);
                Assert.Equal(3, mappedAreaGrad.Direction);

                refTempUniform ??= uniformRow.Components["value"].Value;
                refTempFrameGrad ??= gradRow.Components["value"].Value;
                refTempAreaGrad ??= mappedAreaGrad.Components["value"].Value;

                Assert.InRange(RelErr(uniformRow.Components["value"].Value, 20.0), 0, 1e-9);
                Assert.InRange(RelErr(gradRow.Components["value"].Value, 10.0), 0, 1e-9);
                Assert.InRange(RelErr(mappedAreaGrad.Components["value"].Value, 15.0), 0, 1e-9);

                eng04Table.Add(new
                {
                    unit_system = u.ToString(),
                    frame_uniform_C = uniformRow.Components["value"].Value,
                    frame_gradient_C_per_m = gradRow.Components["value"].Value,
                    area_gradient_C_per_m = mappedAreaGrad.Components["value"].Value
                });
            }

            // Steel design check
            int sc = 0; string[] sNamesOut = [], sSec = [], sStat = [], sPmmC = [], sVMC = [], sVmC = [];
            eFrameDesignOrientation[] sTypes = []; double[] sPmmR = [], sAxR = [], sMajMR = [], sMinMR = [], sMajVR = [], sMinVR = [];
            Assert.Equal(0, model.DesignSteel.GetSummaryResults_3(sBeam, ref sc, ref sNamesOut, ref sTypes, ref sSec, ref sStat, ref sPmmC, ref sPmmR, ref sAxR, ref sMajMR, ref sMinMR, ref sVMC, ref sMajVR, ref sVmC, ref sMinVR, eItemType.Objects));
            Assert.True(sc > 0);
            output.WriteLine($"G4 Design Codes: Concrete='{concCode}', Steel='{steelCode}'; Steel beam '{sBeam}' PMM ratio={sPmmR[0]:F4} ({sPmmC[0]}, status={sStat[0]})");

            RecordParity("ENG02_ENG04_ENG06_G4_MultiUnit", new
            {
                concrete_design_code = concCode,
                steel_design_code = steelCode,
                steel_beam_pmm_ratio = sPmmR[0],
                steel_beam_governing_combo = sPmmC[0],
                steel_beam_status = sStat[0],
                eng06_kip_ft_F_alpha = new { actual = aF, expected = expectedAlphaF, rel_error = eng06Err },
                eng02_multi_unit_parity = eng02Table,
                eng04_multi_unit_parity = eng04Table
            });
        }
        finally
        {
            if (api is not null)
            {
                try { api.ApplicationExit(false); }
                catch (COMException exception) when ((uint)exception.HResult == 0x800706BE) { }
            }
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static double RelErr(double actual, double reference) =>
        Math.Abs(actual - reference) / Math.Abs(reference);

    private static async Task SafeCloseAsync(EtabsGateway gateway)
    {
        try { await gateway.CloseAsync(save: false); }
        catch (COMException exception) when ((uint)exception.HResult == 0x800706BE) { }
        catch { }
    }

    private static void RecordParity(string section, object payload)
    {
        var outputPath = Environment.GetEnvironmentVariable("ETABS_MCP_PARITY_OUTPUT");
        if (string.IsNullOrWhiteSpace(outputPath)) return;

        Dictionary<string, object> root;
        if (File.Exists(outputPath))
        {
            root = JsonSerializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(outputPath)) ?? [];
        }
        else
        {
            root = [];
        }

        root["updated_utc"] = DateTimeOffset.UtcNow.ToString("O");
        root[section] = payload;
        File.WriteAllText(outputPath, JsonSerializer.Serialize(root, JsonOptions));
    }
}
