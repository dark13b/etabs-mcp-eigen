using System.Runtime.InteropServices;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Etabs.Gateway;
using Xunit.Abstractions;

namespace EtabsMcp.IntegrationTests;

/// <summary>
/// Live ETABS Bulk COM Engineering Parity Integration Harness (S03).
/// Gated behind <c>Category=RequiresEtabs</c> and <c>Environment=SelfHostedEtabs</c>;
/// execute ONLY when the exclusive live ETABS lock is held.
/// Compares Strategy A targeted/baseline reads against bulk/hybrid strategy outputs once
/// S02's mode selector is integrated, verifying exact counts, identities, connectivity,
/// area winding, sections, materials, units, and canonical coordinates across standard
/// and nonstandard unit systems.
/// </summary>
[Collection("ETABS Live")]
public sealed class BulkComLiveParityIntegrationTests(ITestOutputHelper output)
{
    [Theory]
    [Trait("Category", "RequiresEtabs")]
    [Trait("Environment", "SelfHostedEtabs")]
    [InlineData("kN-m-C")]
    [InlineData("kip-ft-F")]
    [InlineData("N-mm-C")]
    public async Task Live_BulkCom_parity_baseline_snapshot_matches_targeted_readers_across_unit_systems(string unitSystem)
    {
        await using var gateway = new EtabsGateway();
        var directory = Path.Combine(Path.GetTempPath(), $"etabs-s03-parity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            await gateway.StartAsync();
            await gateway.CreateModelAsync(unitSystem);
            await gateway.SetStoriesAsync(["Story1", "Story2"], [3.5, 3.5]);
            await gateway.AddIsotropicMaterialAsync("PARITY_CONC", "Concrete", 30_000_000.0, 0.2, 1.0e-5);
            await gateway.AddRectangularFrameSectionAsync("PARITY_COL", "PARITY_CONC", 0.40, 0.40);
            await gateway.AddRectangularFrameSectionAsync("PARITY_BM", "PARITY_CONC", 0.50, 0.30);
            await gateway.AddWallSectionAsync("PARITY_WALL", "PARITY_CONC", 0.20, "ShellThin");
            await gateway.AddPierLabelAsync("PARITY_P1");

            var p1 = await gateway.AddPointAsync("P1", 0, 0, 0);
            var p2 = await gateway.AddPointAsync("P2", 6, 0, 0);
            var p3 = await gateway.AddPointAsync("P3", 0, 0, 3.5);
            var p4 = await gateway.AddPointAsync("P4", 6, 0, 3.5);

            await gateway.AssignRestraintAsync(p1, [true, true, true, true, true, true]);
            await gateway.AssignRestraintAsync(p2, [true, true, true, true, true, true]);

            var c1 = await gateway.AddFrameAsync("C1", p1, p3, "PARITY_COL");
            var c2 = await gateway.AddFrameAsync("C2", p2, p4, "PARITY_COL");
            var b1 = await gateway.AddFrameAsync("B1", p3, p4, "PARITY_BM");
            // Strict CCW winding in XZ plane -> local axis 3 = +Y
            var w1 = await gateway.AddAreaAsync("W1", [p1, p3, p4, p2], "PARITY_WALL");
            await gateway.AssignAreaPierAsync(w1, "PARITY_P1");

            await gateway.AddLoadPatternAsync("PARITY_DEAD", "Dead", 1.0);
            await gateway.AssignPointLoadAsync(p3, "PARITY_DEAD", [0, 0, -25.0, 0, 0, 0], true);

            await gateway.SaveAsAsync(Path.Combine(directory, $"S03-parity-{unitSystem}.edb"));

            // Strategy A baseline (full snapshot) vs targeted/bulk readers
            // Once S02's BulkComStrategy mode selector is integrated, iterate Strategy B/C/D here.
            var snapshot = await gateway.ReadSnapshotAsync();
            var (points, restraints) = await gateway.ReadPointsAndRestraintsAsync();
            var frames = await gateway.ReadFramesAsync();
            var areas = await gateway.ReadAreasAsync();
            var loads = await gateway.ReadLoadAssignmentsAsync();

            Assert.Equal(snapshot.Points!.Count, points.Count);
            Assert.Equal(snapshot.Restraints!.Count, restraints.Count);
            Assert.Equal(snapshot.Frames!.Count, frames.Count);
            Assert.Equal(snapshot.Areas!.Count, areas.Count);
            Assert.Equal(snapshot.LoadAssignments!.Count, loads.Count);

            var baselinePoints = snapshot.Points.ToDictionary(p => p.Name, StringComparer.Ordinal);
            foreach (var pt in points)
            {
                Assert.True(baselinePoints.TryGetValue(pt.Name, out var bPt), $"Unexpected point '{pt.Name}'");
                Assert.Equal(bPt!.X.Unit, pt.X.Unit);
                Assert.Equal(bPt.Y.Unit, pt.Y.Unit);
                Assert.Equal(bPt.Z.Unit, pt.Z.Unit);
                Assert.True(Math.Abs(pt.X.Value - bPt.X.Value) <= 1e-8, $"X drift on {pt.Name}");
                Assert.True(Math.Abs(pt.Y.Value - bPt.Y.Value) <= 1e-8, $"Y drift on {pt.Name}");
                Assert.True(Math.Abs(pt.Z.Value - bPt.Z.Value) <= 1e-8, $"Z drift on {pt.Name}");
            }

            var baselineFrames = snapshot.Frames.ToDictionary(f => f.Name, StringComparer.Ordinal);
            foreach (var fr in frames)
            {
                Assert.True(baselineFrames.TryGetValue(fr.Name, out var bFr), $"Unexpected frame '{fr.Name}'");
                Assert.Equal(bFr!.StartPoint, fr.StartPoint);
                Assert.Equal(bFr.EndPoint, fr.EndPoint);
                Assert.Equal(bFr.Section, fr.Section);
                Assert.Equal(bFr.AutoSelectSection, fr.AutoSelectSection);
            }

            var baselineRestraints = snapshot.Restraints.ToDictionary(r => r.PointName, StringComparer.Ordinal);
            foreach (var r in restraints)
            {
                Assert.True(baselineRestraints.TryGetValue(r.PointName, out var bR), $"Unexpected restraint '{r.PointName}'");
                Assert.Equal(bR, r);
            }

            var baselineAreas = snapshot.Areas.ToDictionary(a => a.Name, StringComparer.Ordinal);
            foreach (var ar in areas)
            {
                Assert.True(baselineAreas.TryGetValue(ar.Name, out var bAr), $"Unexpected area '{ar.Name}'");
                Assert.Equal(bAr!.PointNames, ar.PointNames);
                Assert.Equal(bAr.Property, ar.Property);
                Assert.Equal(bAr.Label, ar.Label);
                Assert.Equal(bAr.Story, ar.Story);
            }

            foreach (var bLoad in snapshot.LoadAssignments)
            {
                var cLoad = Assert.Single(loads, l =>
                    string.Equals(l.ObjectType, bLoad.ObjectType, StringComparison.Ordinal) &&
                    string.Equals(l.ObjectName, bLoad.ObjectName, StringComparison.Ordinal) &&
                    string.Equals(l.Pattern, bLoad.Pattern, StringComparison.Ordinal) &&
                    string.Equals(l.LoadType, bLoad.LoadType, StringComparison.Ordinal));
                Assert.Equal(bLoad.CoordinateSystem, cLoad.CoordinateSystem);
                Assert.Equal(bLoad.Direction, cLoad.Direction);
                Assert.Equal(bLoad.Components.Count, cLoad.Components.Count);
                foreach (var (comp, bVal) in bLoad.Components)
                {
                    Assert.True(cLoad.Components.TryGetValue(comp, out var cVal), $"Missing load component '{comp}'");
                    Assert.Equal(bVal.Unit, cVal.Unit);
                    Assert.True(Math.Abs(cVal.Value - bVal.Value) <= 1e-8, $"Load component '{comp}' drift");
                }
            }

            output.WriteLine($"Live parity baseline verified for {unitSystem}: points={points.Count}, frames={frames.Count}, areas={areas.Count}, loads={loads.Count}");
        }
        finally
        {
            try { await gateway.CloseAsync(save: false); }
            catch (COMException exception) when ((uint)exception.HResult == 0x800706BE) { }
            catch { }

            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
