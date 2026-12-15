using ETABSv1;
using System.Runtime.InteropServices;

namespace EtabsMcp.IntegrationTests;

[Collection("ETABS Live")]
public sealed class GoldenCantileverIntegrationTests
{
    [Fact]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    public void G1_cantilever_matches_hand_calculated_reaction_moment_and_tip_displacement()
    {
        const double length = 3.0;
        const double side = 0.2;
        const double elasticModulus = 30_000_000.0; // kN/m2
        const double tipLoad = 10.0; // kN
        var expectedMoment = tipLoad * length;
        var inertia = Math.Pow(side, 4) / 12.0;
        var expectedDisplacement = tipLoad * Math.Pow(length, 3) / (3 * elasticModulus * inertia);
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-g1-{Guid.NewGuid():N}");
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
            RequireSuccess("PropMaterial.SetMaterial", model.PropMaterial.SetMaterial("G1_CONCRETE", eMatType.Concrete));
            RequireSuccess("PropMaterial.SetMPIsotropic", model.PropMaterial.SetMPIsotropic("G1_CONCRETE", elasticModulus, 0.2, 1e-5));
            RequireSuccess("PropFrame.SetRectangle", model.PropFrame.SetRectangle("G1_200X200", "G1_CONCRETE", side, side));

            string basePoint = string.Empty, tipPoint = string.Empty, frame = string.Empty;
            RequireSuccess("PointObj.AddCartesian(base)", model.PointObj.AddCartesian(0, 0, 0, ref basePoint, "G1_BASE"));
            RequireSuccess("PointObj.AddCartesian(tip)", model.PointObj.AddCartesian(0, 0, length, ref tipPoint, "G1_TIP"));
            RequireSuccess("FrameObj.AddByPoint", model.FrameObj.AddByPoint(basePoint, tipPoint, ref frame, "G1_200X200", "G1_COLUMN"));
            bool[] restraint = [true, true, true, true, true, true];
            RequireSuccess("PointObj.SetRestraint", model.PointObj.SetRestraint(basePoint, ref restraint));
            RequireSuccess("LoadPatterns.Add", model.LoadPatterns.Add("TIP", eLoadPatternType.Other, 0, true));
            double[] load = [tipLoad, 0, 0, 0, 0, 0];
            RequireSuccess("PointObj.SetLoadForce", model.PointObj.SetLoadForce(tipPoint, "TIP", ref load, true));
            RequireSuccess("File.Save", model.File.Save(Path.Combine(directory, "G1-cantilever.edb")));
            RequireSuccess("Analyze.SetRunCaseFlag(all)", model.Analyze.SetRunCaseFlag(string.Empty, false, true));
            RequireSuccess("Analyze.SetRunCaseFlag(TIP)", model.Analyze.SetRunCaseFlag("TIP", true));
            RequireSuccess("Analyze.RunAnalysis", model.Analyze.RunAnalysis());
            RequireSuccess("Results.Setup.DeselectAll", model.Results.Setup.DeselectAllCasesAndCombosForOutput());
            RequireSuccess("Results.Setup.SetCase(TIP)", model.Results.Setup.SetCaseSelectedForOutput("TIP"));

            var baseCount = 0; string[] baseCases = [], baseSteps = []; double[] baseStepNums = [], fx = [], fy = [], fz = [], mx = [], my = [], mz = [];
            double gx = 0, gy = 0, gz = 0;
            RequireSuccess("Results.BaseReact", model.Results.BaseReact(ref baseCount, ref baseCases, ref baseSteps, ref baseStepNums,
                ref fx, ref fy, ref fz, ref mx, ref my, ref mz, ref gx, ref gy, ref gz));

            var jointCount = 0; string[] objects = [], elements = [], jointCases = [], jointSteps = [];
            double[] jointStepNums = [], u1 = [], u2 = [], u3 = [], r1 = [], r2 = [], r3 = [];
            RequireSuccess("Results.JointDispl", model.Results.JointDispl(tipPoint, eItemTypeElm.ObjectElm, ref jointCount,
                ref objects, ref elements, ref jointCases, ref jointSteps, ref jointStepNums, ref u1, ref u2, ref u3, ref r1, ref r2, ref r3));

            Assert.True(baseCount > 0);
            Assert.True(jointCount > 0);
            Assert.InRange(Math.Abs(Math.Abs(fx[0]) - tipLoad) / tipLoad, 0, 0.001);
            Assert.InRange(Math.Abs(Math.Abs(my[0]) - expectedMoment) / expectedMoment, 0, 0.001);
            Assert.InRange(Math.Abs(Math.Abs(u1[0]) - expectedDisplacement) / expectedDisplacement, 0, 0.01);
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

    private static void RequireSuccess(string operation, int code) => Assert.True(code == 0, $"{operation} returned {code}.");
}
