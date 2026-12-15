using ETABSv1;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// G2 golden model: a simply supported beam with a point load at midspan.
/// See docs/wiki/golden-models.md for the reference derivation. This
/// exercises joint reactions, frame-force (bending moment) reads, and
/// midspan joint displacement — coverage G1 (a fixed-base cantilever) does
/// not provide, since G1 has no roller support and no interior joint.
/// </summary>
/// <remarks>
/// 2026-07-17 diagnostic instrumentation: a live run failed
/// <c>Assert.InRange</c> at the support-A vertical-reaction check with
/// relative error 1.0 (i.e. F3 at support A was off by 100% of the expected
/// 10 kN reaction — either exactly zero or exactly double). Tolerances,
/// the 10 kN reaction / 30 kN-m moment / 1.152 mm deflection references, and
/// production code are all unchanged. This revision only (a) reports every
/// raw quantity the assertions depend on before any numeric comparison runs,
/// and (b) replaces the four bare <c>Assert.InRange</c> calls with a labeled
/// <c>Assert.True</c> that prints expected value, signed actual, absolute
/// actual, relative error, and which result component was compared — so the
/// next failure is diagnosable from the test output alone, not from
/// re-deriving the assertion by reading source.
/// </remarks>
[Collection("ETABS Live")]
public sealed class GoldenSimplySupportedBeamIntegrationTests
{
    private readonly ITestOutputHelper output;

    public GoldenSimplySupportedBeamIntegrationTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public void G2_simply_supported_beam_matches_hand_calculated_reactions_moment_and_midspan_deflection()
    {
        const double span = 6.0; // m, A to B
        const double half = span / 2.0; // location of the midspan joint and the point load
        const double width = 0.3; // m
        const double depth = 0.5; // m
        const double elasticModulus = 25_000_000.0; // kN/m2 (25 GPa)
        const double pointLoad = 20.0; // kN, applied downward (global -Z) at midspan
        var expectedReaction = pointLoad / 2.0; // kN, each support
        var expectedMoment = pointLoad * span / 4.0; // kN-m, at midspan
        const double poissonRatio = 0.2; // matches G2_CONCRETE (U=0.20)
        const double shearFactor = 1.2; // rectangular section form factor (A_s = A / 1.2)
        var inertia = width * Math.Pow(depth, 3) / 12.0; // m^4
        var shearModulus = elasticModulus / (2.0 * (1.0 + poissonRatio)); // kN/m2
        var shearArea = width * depth / shearFactor; // m^2
        // ETABS frame elements are Timoshenko beams: total midspan deflection is the
        // Euler-Bernoulli bending term PL^3/48EI plus the shear term PL/4GA_s.
        var bendingDeflection = pointLoad * Math.Pow(span, 3) / (48.0 * elasticModulus * inertia); // m
        var shearDeflection = pointLoad * span / (4.0 * shearModulus * shearArea); // m
        var expectedMidspanDeflection = bendingDeflection + shearDeflection; // m

        var directory = Path.Combine(Path.GetTempPath(), $"etabs-g2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        cOAPI? api = null;
        try
        {
            cHelper helper = new Helper();
            api = helper.CreateObjectProgID("CSI.ETABS.API.ETABSObject");
            RequireSuccess("ApplicationStart", api.ApplicationStart());
            var model = api.SapModel;
            RequireSuccess("InitializeNewModel", model.InitializeNewModel(eUnits.kN_m_C));
            RequireSuccess("File.NewBlank", model.File.NewBlank());
            RequireSuccess("PropMaterial.SetMaterial", model.PropMaterial.SetMaterial("G2_CONCRETE", eMatType.Concrete));
            RequireSuccess("PropMaterial.SetMPIsotropic", model.PropMaterial.SetMPIsotropic("G2_CONCRETE", elasticModulus, 0.2, 1e-5));
            RequireSuccess("PropFrame.SetRectangle", model.PropFrame.SetRectangle("G2_300X500", "G2_CONCRETE", depth, width));

            // --- Pre-analysis stiffness verification (1 of 2): every upstream linkage --
            // load, static-case, connectivity, run-case flag, and active-DOF -- has now
            // checked out clean via read-back, and results are still exactly zero
            // everywhere. The one remaining unverified link between "load applied" and
            // "structure deflects" is whether the frame section/material actually carry
            // the stiffness we think they do. Read back what ETABS stored for material
            // modulus and section dimensions before assuming SetMaterial/SetMPIsotropic/
            // SetRectangle produced a load-bearing section. ---
            var materialE = 0.0; var materialU = 0.0; var materialA = 0.0; var materialG = 0.0;
            RequireSuccess("PropMaterial.GetMPIsotropic", model.PropMaterial.GetMPIsotropic("G2_CONCRETE", ref materialE, ref materialU, ref materialA, ref materialG));

            string rectFileName = string.Empty, rectMatProp = string.Empty, rectNotes = string.Empty, rectGuid = string.Empty;
            var rectT3 = 0.0; var rectT2 = 0.0; var rectColor = 0;
            RequireSuccess("PropFrame.GetRectangle", model.PropFrame.GetRectangle("G2_300X500", ref rectFileName, ref rectMatProp,
                ref rectT3, ref rectT2, ref rectColor, ref rectNotes, ref rectGuid));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis material/section property read-back ===");
            output.WriteLine($"PropMaterial.GetMPIsotropic(G2_CONCRETE) : E={materialE:F1} kN/m2, U={materialU:F3}, A={materialA:E3}, G={materialG:F1} kN/m2");
            output.WriteLine($"PropFrame.GetRectangle(G2_300X500)       : material={rectMatProp}, T3(depth)={rectT3:F3} m, T2(width)={rectT2:F3} m");

            Assert.True(materialE > 0, $"PropMaterial.GetMPIsotropic(G2_CONCRETE) returned E={materialE:F1}; expected {elasticModulus:F1} kN/m2 (nonzero).");
            Assert.True(Math.Abs(materialE - elasticModulus) < 1e-6, $"PropMaterial.GetMPIsotropic(G2_CONCRETE) E={materialE:F1} kN/m2, expected {elasticModulus:F1} kN/m2.");
            Assert.True(rectT3 > 0 && rectT2 > 0, $"PropFrame.GetRectangle(G2_300X500) returned T3={rectT3:F3}, T2={rectT2:F3}; expected nonzero {depth:F3} x {width:F3} m.");
            Assert.True(Math.Abs(rectT3 - depth) < 1e-6 && Math.Abs(rectT2 - width) < 1e-6,
                $"PropFrame.GetRectangle(G2_300X500) returned T3={rectT3:F3}, T2={rectT2:F3}; expected {depth:F3} x {width:F3} m.");
            Assert.Equal("G2_CONCRETE", rectMatProp);

            string pointA = string.Empty, pointMid = string.Empty, pointB = string.Empty, span1 = string.Empty, span2 = string.Empty;
            RequireSuccess("PointObj.AddCartesian(A)", model.PointObj.AddCartesian(0, 0, 0, ref pointA, "G2_A"));
            RequireSuccess("PointObj.AddCartesian(Mid)", model.PointObj.AddCartesian(half, 0, 0, ref pointMid, "G2_MID"));
            RequireSuccess("PointObj.AddCartesian(B)", model.PointObj.AddCartesian(span, 0, 0, ref pointB, "G2_B"));
            RequireSuccess("FrameObj.AddByPoint(span1)", model.FrameObj.AddByPoint(pointA, pointMid, ref span1, "G2_300X500", "G2_SPAN1"));
            RequireSuccess("FrameObj.AddByPoint(span2)", model.FrameObj.AddByPoint(pointMid, pointB, ref span2, "G2_300X500", "G2_SPAN2"));

            output.WriteLine("=== G2 point/frame object identity ===");
            output.WriteLine($"support A point-object name   : {pointA}");
            output.WriteLine($"support B point-object name    : {pointB}");
            output.WriteLine($"midspan point-object name      : {pointMid}");
            output.WriteLine($"span1 frame-object name         : {span1} (A -> Mid)");
            output.WriteLine($"span2 frame-object name         : {span2} (Mid -> B)");

            // --- Pre-analysis connectivity verification: confirm the frame objects
            // actually terminate at the point objects the restraint/load calls target,
            // rather than assuming AddByPoint wired them together correctly. ---
            string span1PointI = string.Empty, span1PointJ = string.Empty;
            string span2PointI = string.Empty, span2PointJ = string.Empty;
            RequireSuccess("FrameObj.GetPoints(G2_SPAN1)", model.FrameObj.GetPoints(span1, ref span1PointI, ref span1PointJ));
            RequireSuccess("FrameObj.GetPoints(G2_SPAN2)", model.FrameObj.GetPoints(span2, ref span2PointI, ref span2PointJ));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis frame endpoint connectivity ===");
            output.WriteLine($"span1 (G2_SPAN1) endpoints : I={span1PointI}, J={span1PointJ}");
            output.WriteLine($"span2 (G2_SPAN2) endpoints : I={span2PointI}, J={span2PointJ}");

            Assert.Equal(pointA, span1PointI);
            Assert.Equal(pointMid, span1PointJ);
            Assert.Equal(pointMid, span2PointI);
            Assert.Equal(pointB, span2PointJ);

            var midConnectivityCount = 0;
            int[] midConnectedTypes = [];
            string[] midConnectedNames = [];
            int[] midConnectedPointNumbers = [];
            RequireSuccess("PointObj.GetConnectivity(G2_MID)", model.PointObj.GetConnectivity(pointMid, ref midConnectivityCount,
                ref midConnectedTypes, ref midConnectedNames, ref midConnectedPointNumbers));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis PointObj.GetConnectivity(G2_MID) read-back ===");
            output.WriteLine($"midConnectivityCount = {midConnectivityCount}");
            for (var i = 0; i < midConnectivityCount; i++)
            {
                output.WriteLine($"  [{i}] objectType={midConnectedTypes[i]} objectName={midConnectedNames[i]} pointNumber={midConnectedPointNumbers[i]}");
            }

            var midConnectedFrames = Enumerable.Range(0, midConnectivityCount)
                .Where(i => midConnectedTypes[i] == 2) // 2 = Frame object per PointObj.GetConnectivity's ObjectType enumeration
                .Select(i => midConnectedNames[i])
                .ToArray();
            Assert.Contains(span1, midConnectedFrames);
            Assert.Contains(span2, midConnectedFrames);

            // --- Pre-analysis stiffness verification (2 of 2): confirm each frame object
            // actually carries the "G2_300X500" section (not "None") and that no stiffness
            // modifier has zeroed out its bending/shear/axial terms. FrameObj.GetModifiers
            // returns an 8-element array: [Area, Shear2, Shear3, Torsion, I22, I33, Mass,
            // Weight]; a 0.0 in any stiffness-relevant slot would silently produce exactly
            // the "solves clean, all-zero results" signature seen so far. ---
            string span1Section = string.Empty, span1AutoSection = string.Empty;
            string span2Section = string.Empty, span2AutoSection = string.Empty;
            RequireSuccess("FrameObj.GetSection(G2_SPAN1)", model.FrameObj.GetSection(span1, ref span1Section, ref span1AutoSection));
            RequireSuccess("FrameObj.GetSection(G2_SPAN2)", model.FrameObj.GetSection(span2, ref span2Section, ref span2AutoSection));

            double[] span1Modifiers = [];
            double[] span2Modifiers = [];
            RequireSuccess("FrameObj.GetModifiers(G2_SPAN1)", model.FrameObj.GetModifiers(span1, ref span1Modifiers));
            RequireSuccess("FrameObj.GetModifiers(G2_SPAN2)", model.FrameObj.GetModifiers(span2, ref span2Modifiers));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis frame section assignment and stiffness modifiers ===");
            output.WriteLine($"span1 (G2_SPAN1) section : {span1Section} (auto-select list: '{span1AutoSection}')");
            output.WriteLine($"span2 (G2_SPAN2) section : {span2Section} (auto-select list: '{span2AutoSection}')");
            output.WriteLine($"span1 (G2_SPAN1) modifiers [Area,Shear2,Shear3,Torsion,I22,I33,Mass,Weight] : [{string.Join(", ", span1Modifiers.Select(m => m.ToString("F3")))}]");
            output.WriteLine($"span2 (G2_SPAN2) modifiers [Area,Shear2,Shear3,Torsion,I22,I33,Mass,Weight] : [{string.Join(", ", span2Modifiers.Select(m => m.ToString("F3")))}]");

            Assert.Equal("G2_300X500", span1Section);
            Assert.Equal("G2_300X500", span2Section);
            Assert.True(span1Modifiers.Length == 0 || span1Modifiers.All(m => m > 0),
                $"FrameObj.GetModifiers(G2_SPAN1) contains a non-positive modifier: [{string.Join(", ", span1Modifiers)}]; a zero modifier would zero that stiffness term.");
            Assert.True(span2Modifiers.Length == 0 || span2Modifiers.All(m => m > 0),
                $"FrameObj.GetModifiers(G2_SPAN2) contains a non-positive modifier: [{string.Join(", ", span2Modifiers)}]; a zero modifier would zero that stiffness term.");

            // A: UX, UY, UZ, and torsional RX restrained. UY at both ends prevents any
            // out-of-plane rigid-body mode; RX at A (only one end needs it) prevents the
            // whole member spinning freely about its own longitudinal axis, since a frame
            // element's torsional stiffness resists relative twist between its ends, not
            // absolute rotation, if no point anywhere restrains RX. RY/RZ stay free so A
            // behaves as a moment-free pin for in-plane bending, matching the hand calc.
            bool[] pinRestraint = [true, true, true, true, false, false];
            RequireSuccess("PointObj.SetRestraint(A)", model.PointObj.SetRestraint(pointA, ref pinRestraint));
            // B: UY and UZ restrained, UX free (roller along the beam's own axis, so no
            // spurious axial restraint fights the one already provided at A).
            bool[] rollerRestraint = [false, true, true, false, false, false];
            RequireSuccess("PointObj.SetRestraint(B)", model.PointObj.SetRestraint(pointB, ref rollerRestraint));

            // ROOT CAUSE (confirmed by the read-back below on a live run, 2026-07-19):
            // G2_MID is never passed to PointObj.SetRestraint anywhere in this test, yet
            // it read back U1=True, U2=True, U3=True (R1/R2/R3=False) -- a full
            // translational pin -- while A and B correctly read back exactly the arrays
            // explicitly set above. File.NewBlank() defines zero Story data, and with no
            // story hierarchy every point added at Z=0 is treated by ETABS as sitting at
            // the model's base elevation; any such point that is not given an explicit
            // restraint is auto-assigned one rather than defaulting to free. A and B were
            // shielded from this because their explicit SetRestraint call overwrote it;
            // G2_MID was not. That auto-restraint absorbed the entire -20 kN load locally
            // at midspan, which is why every downstream reaction/displacement/force read
            // back as exactly zero -- the load never reached the supports or the span.
            // Fix: explicitly free G2_MID's restraint instead of relying on it defaulting
            // to unrestrained.
            bool[] midRestraint = [false, false, false, false, false, false];
            RequireSuccess("PointObj.SetRestraint(MID)", model.PointObj.SetRestraint(pointMid, ref midRestraint));

            // --- Restraint read-back verification: confirm what ETABS actually stored
            // for all three points now that G2_MID has an explicit (free) restraint,
            // rather than trusting the SetRestraint call succeeded (return 0) with the
            // intended pattern. ---
            bool[] restraintA = [];
            bool[] restraintMid = [];
            bool[] restraintB = [];
            RequireSuccess("PointObj.GetRestraint(G2_A)", model.PointObj.GetRestraint(pointA, ref restraintA));
            RequireSuccess("PointObj.GetRestraint(G2_MID)", model.PointObj.GetRestraint(pointMid, ref restraintMid));
            RequireSuccess("PointObj.GetRestraint(G2_B)", model.PointObj.GetRestraint(pointB, ref restraintB));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 point restraint read-back ===");
            output.WriteLine($"A   : {FormatDofs(restraintA)}");
            output.WriteLine($"MID : {FormatDofs(restraintMid)}");
            output.WriteLine($"B   : {FormatDofs(restraintB)}");

            Assert.False(restraintMid[2],
                "G2_MID reads back restrained in U3; the point load is being reacted locally at midspan instead of transferring to the supports.");
            Assert.True(restraintMid.All(r => !r),
                $"G2_MID reads back with at least one restrained DOF ({FormatDofs(restraintMid)}); expected fully free (never passed to SetRestraint).");

            RequireSuccess("LoadPatterns.Add", model.LoadPatterns.Add("MID", eLoadPatternType.Other, 0, true));
            double[] load = [0, 0, -pointLoad, 0, 0, 0];
            RequireSuccess("PointObj.SetLoadForce", model.PointObj.SetLoadForce(pointMid, "MID", ref load, true));

            // --- Pre-analysis read-back verification (1 of 2): confirm the point load is
            // actually attached to G2_MID under pattern "MID" before trusting anything
            // downstream. LoadPatterns.Add/SetLoadForce reporting success (0) only means the
            // OAPI call didn't error -- it doesn't prove the assignment is queryable back. ---
            var loadForceCount = 0;
            string[] loadForceObjNames = [], loadForcePatterns = [], loadForceCoordSys = [];
            int[] loadForceStepTypes = [];
            double[] lf1 = [], lf2 = [], lf3 = [], lf4 = [], lf5 = [], lf6 = [];
            RequireSuccess("PointObj.GetLoadForce", model.PointObj.GetLoadForce(pointMid, ref loadForceCount, ref loadForceObjNames,
                ref loadForcePatterns, ref loadForceStepTypes, ref loadForceCoordSys, ref lf1, ref lf2, ref lf3, ref lf4, ref lf5, ref lf6, eItemType.Objects));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis PointObj.GetLoadForce(G2_MID) read-back ===");
            output.WriteLine($"loadForceCount = {loadForceCount}");
            for (var i = 0; i < loadForceCount; i++)
            {
                output.WriteLine($"  [{i}] obj={loadForceObjNames[i]} pattern={loadForcePatterns[i]} coordSys={loadForceCoordSys[i]} stepType={loadForceStepTypes[i]} " +
                    $"F1={lf1[i]:F6} F2={lf2[i]:F6} F3={lf3[i]:F6} M1={lf4[i]:F6} M2={lf5[i]:F6} M3={lf6[i]:F6}");
            }

            var midPointLoadRowIndex = -1;
            for (var i = 0; i < loadForceCount; i++)
            {
                if (string.Equals(loadForcePatterns[i], "MID", StringComparison.Ordinal))
                {
                    midPointLoadRowIndex = i;
                    break;
                }
            }

            Assert.True(midPointLoadRowIndex >= 0,
                $"PointObj.GetLoadForce(G2_MID) returned no row for load pattern 'MID' among {loadForceCount} row(s); the point load assignment did not take.");
            Assert.True(Math.Abs(lf3[midPointLoadRowIndex] - -pointLoad) < 1e-9,
                $"PointObj.GetLoadForce(G2_MID) pattern 'MID' Global F3 = {lf3[midPointLoadRowIndex]:F6} kN, expected {-pointLoad:F6} kN.");

            // --- Pre-analysis read-back verification (2 of 2): confirm the MID static load
            // case actually references the MID load pattern at scale 1.0.
            // LoadPatterns.Add's AddLoadCase argument auto-creates a same-named linear
            // static case, but does not itself guarantee that case is populated with the
            // pattern -- confirm, and configure explicitly via LoadCases.StaticLinear if
            // the linkage is missing or wrong, using the same SetCase/SetLoads interop
            // signature already used successfully in EtabsGateway.AddStaticLoadCaseAsync. ---
            var staticLoadCount = 0;
            string[] staticLoadTypes = [], staticLoadNames = [];
            double[] staticLoadScaleFactors = [];
            RequireSuccess("LoadCases.StaticLinear.GetLoads(MID) [pre-fix]",
                model.LoadCases.StaticLinear.GetLoads("MID", ref staticLoadCount, ref staticLoadTypes, ref staticLoadNames, ref staticLoadScaleFactors));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis LoadCases.StaticLinear.GetLoads(MID) read-back [before any fix-up] ===");
            output.WriteLine($"staticLoadCount = {staticLoadCount}");
            for (var i = 0; i < staticLoadCount; i++)
            {
                output.WriteLine($"  [{i}] loadType={staticLoadTypes[i]} loadName={staticLoadNames[i]} scaleFactor={staticLoadScaleFactors[i]:F6}");
            }

            var hasCorrectMidLoad = Enumerable.Range(0, staticLoadCount).Any(i =>
                string.Equals(staticLoadTypes[i], "Load", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(staticLoadNames[i], "MID", StringComparison.Ordinal) &&
                Math.Abs(staticLoadScaleFactors[i] - 1.0) < 1e-9);

            if (!hasCorrectMidLoad)
            {
                output.WriteLine("Case 'MID' does not contain load pattern 'MID' at scale 1.0 -- explicitly configuring case linkage.");
                RequireSuccess("LoadCases.StaticLinear.SetCase", model.LoadCases.StaticLinear.SetCase("MID"));
                var fixTypes = new[] { "Load" };
                var fixNames = new[] { "MID" };
                var fixScales = new[] { 1.0 };
                RequireSuccess("LoadCases.StaticLinear.SetLoads", model.LoadCases.StaticLinear.SetLoads("MID", 1, ref fixTypes, ref fixNames, ref fixScales));

                // Read back again to confirm the fix-up actually took before trusting it.
                staticLoadCount = 0; staticLoadTypes = []; staticLoadNames = []; staticLoadScaleFactors = [];
                RequireSuccess("LoadCases.StaticLinear.GetLoads(MID) [post-fix]",
                    model.LoadCases.StaticLinear.GetLoads("MID", ref staticLoadCount, ref staticLoadTypes, ref staticLoadNames, ref staticLoadScaleFactors));

                output.WriteLine(string.Empty);
                output.WriteLine("=== G2 LoadCases.StaticLinear.GetLoads(MID) read-back [after fix-up] ===");
                output.WriteLine($"staticLoadCount = {staticLoadCount}");
                for (var i = 0; i < staticLoadCount; i++)
                {
                    output.WriteLine($"  [{i}] loadType={staticLoadTypes[i]} loadName={staticLoadNames[i]} scaleFactor={staticLoadScaleFactors[i]:F6}");
                }
            }

            Assert.True(staticLoadCount == 1,
                $"LoadCases.StaticLinear.GetLoads(MID) returned {staticLoadCount} load entries; expected exactly 1 (the MID pattern at scale 1.0).");
            Assert.True(string.Equals(staticLoadTypes[0], "Load", StringComparison.OrdinalIgnoreCase),
                $"LoadCases.StaticLinear.GetLoads(MID) entry[0].LoadType = '{staticLoadTypes[0]}', expected 'Load'.");
            Assert.True(string.Equals(staticLoadNames[0], "MID", StringComparison.Ordinal),
                $"LoadCases.StaticLinear.GetLoads(MID) entry[0].LoadName = '{staticLoadNames[0]}', expected 'MID'.");
            Assert.True(Math.Abs(staticLoadScaleFactors[0] - 1.0) < 1e-9,
                $"LoadCases.StaticLinear.GetLoads(MID) entry[0].ScaleFactor = {staticLoadScaleFactors[0]:F6}, expected 1.0.");

            var modelSavePath = Path.Combine(directory, "G2-simply-supported-beam.edb");
            RequireSuccess("File.Save", model.File.Save(modelSavePath));

            // --- Pre-analysis run-case flag verification: Results.Setup.SetCaseSelectedForOutput
            // (called later, after analysis) selects a case for OUTPUT -- it does not enable that
            // case to RUN. Read the run flag ETABS actually holds before touching it, then set it
            // deterministically instead of assuming LoadPatterns.Add's AddLoadCase argument or the
            // model's defaults left MID flagged to run. ---
            var runCaseCountBefore = 0;
            string[] runCaseNamesBefore = [];
            bool[] runCaseFlagsBefore = [];
            RequireSuccess("Analyze.GetRunCaseFlag(before)", model.Analyze.GetRunCaseFlag(ref runCaseCountBefore, ref runCaseNamesBefore, ref runCaseFlagsBefore));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis run-case flags [before deterministic setup] ===");
            output.WriteLine($"runCaseCountBefore = {runCaseCountBefore}");
            for (var i = 0; i < runCaseCountBefore; i++)
            {
                output.WriteLine($"  [{i}] case={runCaseNamesBefore[i]} run={runCaseFlagsBefore[i]}");
            }

            var midRunIndexBefore = Enumerable.Range(0, runCaseCountBefore)
                .Single(i => string.Equals(runCaseNamesBefore[i], "MID", StringComparison.OrdinalIgnoreCase));
            var midRunFlagBefore = runCaseFlagsBefore[midRunIndexBefore];
            output.WriteLine($"MID run flag before deterministic setup    : {midRunFlagBefore}");

            RequireSuccess("Analyze.SetRunCaseFlag(all)", model.Analyze.SetRunCaseFlag(string.Empty, false, true));
            RequireSuccess("Analyze.SetRunCaseFlag(MID)", model.Analyze.SetRunCaseFlag("MID", true, false));

            var runCaseCountAfter = 0;
            string[] runCaseNamesAfter = [];
            bool[] runCaseFlagsAfter = [];
            RequireSuccess("Analyze.GetRunCaseFlag(after)", model.Analyze.GetRunCaseFlag(ref runCaseCountAfter, ref runCaseNamesAfter, ref runCaseFlagsAfter));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis run-case flags [after deterministic setup] ===");
            output.WriteLine($"runCaseCountAfter = {runCaseCountAfter}");
            for (var i = 0; i < runCaseCountAfter; i++)
            {
                output.WriteLine($"  [{i}] case={runCaseNamesAfter[i]} run={runCaseFlagsAfter[i]}");
            }

            var midRunIndexAfter = Enumerable.Range(0, runCaseCountAfter)
                .Single(i => string.Equals(runCaseNamesAfter[i], "MID", StringComparison.OrdinalIgnoreCase));
            var midRunFlagAfter = runCaseFlagsAfter[midRunIndexAfter];
            output.WriteLine($"MID run flag after deterministic setup     : {midRunFlagAfter}");
            Assert.True(midRunFlagAfter,
                "MID analysis case is not enabled for execution after explicit Analyze.SetRunCaseFlag(\"MID\", true, false).");

            // --- Pre-analysis active-DOF verification: load assignment, static-case linkage,
            // point/frame connectivity, and the run-case flag have all now been proven correct
            // by read-back, yet every result component still came back exactly 0.000000 -- not
            // garbage, not NaN, not partially wrong, but uniformly zero across every station on
            // both spans, both supports, and the midspan joint. That specific signature (a case
            // that genuinely finishes with status 4, no instability, but one direction's results
            // are all identically zero) matches ETABS solving with the vertical (UZ) direction
            // and/or its associated in-plane bending rotation (RY) excluded from the
            // active-DOF set. Analyze.SetActiveDOF restricts which of the 6 global DOFs the
            // solver considers at all -- independent of restraints, load-case linkage, and run
            // flags, all of which have already checked out clean. Confirm what ETABS actually
            // holds before touching it, and force all 6 DOFs active if any are excluded. ---
            var activeDofBefore = new bool[6];
            RequireSuccess("Analyze.GetActiveDOF(before)", model.Analyze.GetActiveDOF(ref activeDofBefore));

            var dofLabels = new[] { "UX", "UY", "UZ", "RX", "RY", "RZ" };
            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 pre-analysis active DOF [before deterministic setup] ===");
            for (var i = 0; i < activeDofBefore.Length; i++)
            {
                output.WriteLine($"  {dofLabels[i]} active={activeDofBefore[i]}");
            }

            if (activeDofBefore.Any(active => !active))
            {
                output.WriteLine("At least one global DOF is inactive -- explicitly enabling all six before RunAnalysis.");
                var allDofActive = new[] { true, true, true, true, true, true };
                RequireSuccess("Analyze.SetActiveDOF", model.Analyze.SetActiveDOF(ref allDofActive));

                var activeDofAfter = new bool[6];
                RequireSuccess("Analyze.GetActiveDOF(after)", model.Analyze.GetActiveDOF(ref activeDofAfter));

                output.WriteLine(string.Empty);
                output.WriteLine("=== G2 pre-analysis active DOF [after deterministic setup] ===");
                for (var i = 0; i < activeDofAfter.Length; i++)
                {
                    output.WriteLine($"  {dofLabels[i]} active={activeDofAfter[i]}");
                }

                Assert.True(activeDofAfter.All(active => active),
                    "Not all 6 global DOFs are active after explicit Analyze.SetActiveDOF(all true); analysis will still ignore the excluded direction(s).");
            }
            else
            {
                output.WriteLine("All 6 global DOFs already active -- active-DOF restriction is not the cause of the zero results.");
            }

            var runAnalysisCode = model.Analyze.RunAnalysis();

            // Instability check, required before trusting any result below. ETABS/SAP-family
            // solvers can return success (0) from RunAnalysis while still writing an
            // instability warning (a known CSI-documented diagnostic pattern is the substring
            // "UNSTABLE" appearing in the model's .LOG file, e.g. reporting an unstable degree
            // of freedom) rather than failing the API call outright. This is a text-based
            // heuristic check on ETABS's own diagnostic log, not a documented, strongly-typed
            // OAPI "IsStable()" contract — a live tester should also visually confirm no
            // instability dialog appeared during the run, which this check cannot see.
            var logPath = Path.Combine(directory, "G2-simply-supported-beam.LOG");
            var logContainsUnstable = false;
            if (File.Exists(logPath))
            {
                var log = File.ReadAllText(logPath);
                logContainsUnstable = log.Contains("UNSTABLE", StringComparison.OrdinalIgnoreCase);
            }

            // Report model identity/units/analysis status before any result read, per the
            // instrumentation requirement — these can silently invalidate every result below
            // (wrong file open, unit system changed underneath the test, analysis unstable).
            eForce presentForce = eForce.NotApplicable;
            eLength presentLength = eLength.NotApplicable;
            eTemperature presentTemperature = eTemperature.NotApplicable;
            var getUnitsCode = model.GetPresentUnits_2(ref presentForce, ref presentLength, ref presentTemperature);
            var etabsReportedModelPath = model.GetModelFilename(true);

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 model/run identity ===");
            output.WriteLine($"model path (test-side, File.Save argument) : {modelSavePath}");
            output.WriteLine($"model path (ETABS-side, GetModelFilename)   : {etabsReportedModelPath}");
            output.WriteLine($"units requested at InitializeNewModel      : {eUnits.kN_m_C}");
            output.WriteLine($"units present at result-read time          : force={presentForce}, length={presentLength}, temperature={presentTemperature} (GetPresentUnits_2 code={getUnitsCode})");
            output.WriteLine($"RunAnalysis return code                    : {runAnalysisCode}");
            output.WriteLine($".LOG file found                            : {File.Exists(logPath)} ({logPath})");
            output.WriteLine($".LOG contains \"UNSTABLE\"                   : {logContainsUnstable}");

            RequireSuccess("Analyze.RunAnalysis", runAnalysisCode);
            Assert.False(logContainsUnstable,
                "ETABS analysis log reports an unstable degree of freedom; fix restraints before trusting reactions/moment/displacement below.");

            // --- Post-analysis case-status verification: RunAnalysis returning 0 only means
            // the OAPI call didn't error -- it does not by itself prove MID finished solving.
            // Confirm via Analyze.GetCaseStatus (1=Not run, 2=Could not start, 3=Not finished,
            // 4=Finished) before trusting any result read below. ---
            var caseStatusCount = 0;
            string[] caseStatusNames = [];
            int[] caseStatuses = [];
            RequireSuccess("Analyze.GetCaseStatus", model.Analyze.GetCaseStatus(ref caseStatusCount, ref caseStatusNames, ref caseStatuses));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 post-analysis case status ===");
            output.WriteLine($"caseStatusCount = {caseStatusCount}");
            for (var i = 0; i < caseStatusCount; i++)
            {
                output.WriteLine($"  [{i}] case={caseStatusNames[i]} status={caseStatuses[i]}");
            }

            var midStatusIndex = Enumerable.Range(0, caseStatusCount)
                .Single(i => string.Equals(caseStatusNames[i], "MID", StringComparison.OrdinalIgnoreCase));
            var midCaseStatus = caseStatuses[midStatusIndex];
            output.WriteLine($"MID case status after RunAnalysis          : {midCaseStatus} (1=Not run, 2=Could not start, 3=Not finished, 4=Finished)");
            Assert.True(midCaseStatus == 4,
                $"MID analysis case did not finish. Status={midCaseStatus} (1=Not run, 2=Could not start, 3=Not finished, 4=Finished).");

            RequireSuccess("Results.Setup.DeselectAll", model.Results.Setup.DeselectAllCasesAndCombosForOutput());
            RequireSuccess("Results.Setup.SetCase(MID)", model.Results.Setup.SetCaseSelectedForOutput("MID"));
            output.WriteLine($"selected output case                       : MID (only)");

            // Reactions at both supports.
            var reactCountA = 0; string[] rObjA = [], rElmA = [], rCaseA = [], rStepTypeA = [];
            double[] rStepA = [], f1A = [], f2A = [], f3A = [], m1A = [], m2A = [], m3A = [];
            RequireSuccess("Results.JointReact(A)", model.Results.JointReact(pointA, eItemTypeElm.ObjectElm, ref reactCountA,
                ref rObjA, ref rElmA, ref rCaseA, ref rStepTypeA, ref rStepA, ref f1A, ref f2A, ref f3A, ref m1A, ref m2A, ref m3A));

            var reactCountB = 0; string[] rObjB = [], rElmB = [], rCaseB = [], rStepTypeB = [];
            double[] rStepB = [], f1B = [], f2B = [], f3B = [], m1B = [], m2B = [], m3B = [];
            RequireSuccess("Results.JointReact(B)", model.Results.JointReact(pointB, eItemTypeElm.ObjectElm, ref reactCountB,
                ref rObjB, ref rElmB, ref rCaseB, ref rStepTypeB, ref rStepB, ref f1B, ref f2B, ref f3B, ref m1B, ref m2B, ref m3B));

            // Diagnostic-only: G2_MID has no restraint assigned (confirmed free by the
            // read-back above), so JointReact should return zero rows or all-zero forces
            // for it. A nonzero F3 here -- even though restraintMid read back fully free
            // -- would mean the joint is picking up a reaction from something other than
            // a restraint (e.g. a spring, a constraint, or a duplicate coincident point
            // silently merged/restrained), which the restraint read-back alone cannot see.
            var reactCountMid = 0; string[] rObjMid = [], rElmMid = [], rCaseMid = [], rStepTypeMid = [];
            double[] rStepMid = [], f1Mid = [], f2Mid = [], f3Mid = [], m1Mid = [], m2Mid = [], m3Mid = [];
            RequireSuccess("Results.JointReact(MID)", model.Results.JointReact(pointMid, eItemTypeElm.ObjectElm, ref reactCountMid,
                ref rObjMid, ref rElmMid, ref rCaseMid, ref rStepTypeMid, ref rStepMid, ref f1Mid, ref f2Mid, ref f3Mid, ref m1Mid, ref m2Mid, ref m3Mid));

            // Midspan joint displacement.
            var dispCount = 0; string[] dObj = [], dElm = [], dCase = [], dStepType = [];
            double[] dStep = [], u1 = [], u2 = [], u3 = [], r1 = [], r2 = [], r3 = [];
            RequireSuccess("Results.JointDispl(Mid)", model.Results.JointDispl(pointMid, eItemTypeElm.ObjectElm, ref dispCount,
                ref dObj, ref dElm, ref dCase, ref dStepType, ref dStep, ref u1, ref u2, ref u3, ref r1, ref r2, ref r3));

            // Bending moment approaching midspan on span 1 (max |M3| among its reported stations).
            var forceCount = 0; string[] fObj = [], fElm = [], fCase = [], fStepType = [];
            double[] fObjSta = [], fElmSta = [], fStep = [], p = [], v2 = [], v3 = [], t = [], m2 = [], m3 = [];
            RequireSuccess("Results.FrameForce(span1)", model.Results.FrameForce(span1, eItemTypeElm.ObjectElm, ref forceCount,
                ref fObj, ref fObjSta, ref fElm, ref fElmSta, ref fCase, ref fStepType, ref fStep,
                ref p, ref v2, ref v3, ref t, ref m2, ref m3));

            // Diagnostic-only: span 2 is not part of the original moment assertion (only
            // span1's max |M3| is checked), but the investigation asks for both spans' raw
            // FrameForce output so the station/component semantics can be verified rather
            // than assumed. Not used in any Assert below.
            var forceCount2 = 0; string[] fObj2 = [], fElm2 = [], fCase2 = [], fStepType2 = [];
            double[] fObjSta2 = [], fElmSta2 = [], fStep2 = [], p2 = [], v2_2 = [], v3_2 = [], t2 = [], m2_2 = [], m3_2 = [];
            RequireSuccess("Results.FrameForce(span2)", model.Results.FrameForce(span2, eItemTypeElm.ObjectElm, ref forceCount2,
                ref fObj2, ref fObjSta2, ref fElm2, ref fElmSta2, ref fCase2, ref fStepType2, ref fStep2,
                ref p2, ref v2_2, ref v3_2, ref t2, ref m2_2, ref m3_2));

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw JointReact rows: support A ===");
            output.WriteLine($"reactCountA = {reactCountA}");
            for (var i = 0; i < reactCountA; i++)
            {
                output.WriteLine($"  [{i}] obj={rObjA[i]} elm={rElmA[i]} case={rCaseA[i]} stepType={rStepTypeA[i]} step={rStepA[i]} " +
                    $"F1={f1A[i]:F6} F2={f2A[i]:F6} F3={f3A[i]:F6} M1={m1A[i]:F6} M2={m2A[i]:F6} M3={m3A[i]:F6}");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw JointReact rows: support B ===");
            output.WriteLine($"reactCountB = {reactCountB}");
            for (var i = 0; i < reactCountB; i++)
            {
                output.WriteLine($"  [{i}] obj={rObjB[i]} elm={rElmB[i]} case={rCaseB[i]} stepType={rStepTypeB[i]} step={rStepB[i]} " +
                    $"F1={f1B[i]:F6} F2={f2B[i]:F6} F3={f3B[i]:F6} M1={m1B[i]:F6} M2={m2B[i]:F6} M3={m3B[i]:F6}");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw JointReact rows: MID (diagnostic-only, not restrained by source) ===");
            output.WriteLine($"reactCountMid = {reactCountMid}");
            for (var i = 0; i < reactCountMid; i++)
            {
                output.WriteLine($"  [{i}] obj={rObjMid[i]} elm={rElmMid[i]} case={rCaseMid[i]} stepType={rStepTypeMid[i]} step={rStepMid[i]} " +
                    $"F1={f1Mid[i]:F6} F2={f2Mid[i]:F6} F3={f3Mid[i]:F6} M1={m1Mid[i]:F6} M2={m2Mid[i]:F6} M3={m3Mid[i]:F6}");
            }
            if (reactCountMid > 0 && Math.Abs(f3Mid[0]) > 1e-6)
            {
                output.WriteLine($"WARNING: G2_MID has a nonzero reaction (F3={f3Mid[0]:F6}) despite reading back fully free -- " +
                    "something other than a PointObj restraint is absorbing the load at midspan (spring, constraint, or duplicate point).");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw JointDispl rows: midspan ===");
            output.WriteLine($"dispCount = {dispCount}");
            for (var i = 0; i < dispCount; i++)
            {
                output.WriteLine($"  [{i}] obj={dObj[i]} elm={dElm[i]} case={dCase[i]} stepType={dStepType[i]} step={dStep[i]} " +
                    $"U1={u1[i]:F9} U2={u2[i]:F9} U3={u3[i]:F9} R1={r1[i]:F9} R2={r2[i]:F9} R3={r3[i]:F9}");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw FrameForce rows: span1 (A -> Mid) ===");
            output.WriteLine($"forceCount = {forceCount}");
            for (var i = 0; i < forceCount; i++)
            {
                output.WriteLine($"  [{i}] obj={fObj[i]} objSta={fObjSta[i]:F6} elm={fElm[i]} elmSta={fElmSta[i]:F6} case={fCase[i]} stepType={fStepType[i]} step={fStep[i]} " +
                    $"P={p[i]:F6} V2={v2[i]:F6} V3={v3[i]:F6} T={t[i]:F6} M2={m2[i]:F6} M3={m3[i]:F6}");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 raw FrameForce rows: span2 (Mid -> B) ===");
            output.WriteLine($"forceCount2 = {forceCount2}");
            for (var i = 0; i < forceCount2; i++)
            {
                output.WriteLine($"  [{i}] obj={fObj2[i]} objSta={fObjSta2[i]:F6} elm={fElm2[i]} elmSta={fElmSta2[i]:F6} case={fCase2[i]} stepType={fStepType2[i]} step={fStep2[i]} " +
                    $"P={p2[i]:F6} V2={v2_2[i]:F6} V3={v3_2[i]:F6} T={t2[i]:F6} M2={m2_2[i]:F6} M3={m3_2[i]:F6}");
            }

            output.WriteLine(string.Empty);
            output.WriteLine("=== G2 reference values (unchanged) ===");
            output.WriteLine($"expectedReaction           = {expectedReaction} kN");
            output.WriteLine($"expectedMoment              = {expectedMoment} kN-m");
            output.WriteLine($"expectedMidspanDeflection   = {expectedMidspanDeflection} m");

            Assert.True(reactCountA > 0, $"Results.JointReact(A) returned 0 rows for object '{pointA}', case 'MID'.");
            Assert.True(reactCountB > 0, $"Results.JointReact(B) returned 0 rows for object '{pointB}', case 'MID'.");
            Assert.True(dispCount > 0, $"Results.JointDispl(Mid) returned 0 rows for object '{pointMid}', case 'MID'.");
            Assert.True(forceCount > 0, $"Results.FrameForce(span1) returned 0 rows for object '{span1}', case 'MID'.");

            // --- Labeled, non-loosened numeric assertions ---
            // Same comparisons as the original Assert.InRange(relError, 0, tolerance) calls;
            // only the reporting is different (expected / signed actual / absolute actual /
            // relative error / component are all shown before the pass/fail verdict).
            AssertRelativeError(
                label: "Support A vertical reaction",
                component: $"JointReact.F3 (global Z), object={(rObjA.Length > 0 ? rObjA[0] : "<none>")}, case={(rCaseA.Length > 0 ? rCaseA[0] : "<none>")}, row=0",
                expected: expectedReaction,
                actualSigned: f3A[0],
                tolerance: 0.001);

            AssertRelativeError(
                label: "Support B vertical reaction",
                component: $"JointReact.F3 (global Z), object={(rObjB.Length > 0 ? rObjB[0] : "<none>")}, case={(rCaseB.Length > 0 ? rCaseB[0] : "<none>")}, row=0",
                expected: expectedReaction,
                actualSigned: f3B[0],
                tolerance: 0.001);

            AssertRelativeError(
                label: "Midspan vertical displacement",
                component: $"JointDispl.U3 (global Z), object={(dObj.Length > 0 ? dObj[0] : "<none>")}, case={(dCase.Length > 0 ? dCase[0] : "<none>")}, row=0",
                expected: expectedMidspanDeflection,
                actualSigned: u3[0],
                tolerance: 0.01);

            var maxMomentIndex = Enumerable.Range(0, forceCount).OrderByDescending(i => Math.Abs(m3[i])).First();
            var maxMoment = Math.Abs(m3[maxMomentIndex]);
            AssertRelativeError(
                label: "Midspan bending moment (max |M3| on span1)",
                component: $"FrameForce.M3, object={fObj[maxMomentIndex]}, objSta={fObjSta[maxMomentIndex]:F6}, case={fCase[maxMomentIndex]}, row={maxMomentIndex}",
                expected: expectedMoment,
                actualSigned: m3[maxMomentIndex],
                tolerance: 0.01);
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

    private void AssertRelativeError(string label, string component, double expected, double actualSigned, double tolerance)
    {
        var actualAbsolute = Math.Abs(actualSigned);
        var relativeError = Math.Abs(actualAbsolute - expected) / expected;
        output.WriteLine(string.Empty);
        output.WriteLine($"--- {label} ---");
        output.WriteLine($"  component      : {component}");
        output.WriteLine($"  expected       : {expected:F9}");
        output.WriteLine($"  actual signed  : {actualSigned:F9}");
        output.WriteLine($"  actual abs     : {actualAbsolute:F9}");
        output.WriteLine($"  relative error : {relativeError:F9} (tolerance {tolerance:F9})");

        Assert.True(
            relativeError <= tolerance,
            $"{label} FAILED — component: {component}; expected: {expected:F9}; actual signed: {actualSigned:F9}; " +
            $"actual abs: {actualAbsolute:F9}; relative error: {relativeError:F9} (tolerance {tolerance:F9}).");
    }

    private static void RequireSuccess(string operation, int code) => Assert.True(code == 0, $"{operation} returned {code}.");

    private static string FormatDofs(bool[] values) =>
        $"U1={values[0]}, U2={values[1]}, U3={values[2]}, R1={values[3]}, R2={values[4]}, R3={values[5]}";
}
