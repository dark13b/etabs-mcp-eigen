using System.Reflection;
using ETABSv1;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class ConcreteBeamDesignSummaryAdapterTests
{
    [Fact]
    public void Concrete_beam_adapter_maps_etabs_field_order_and_canonical_units()
    {
        var method = typeof(EtabsGateway).GetMethod("MapConcreteBeamDesignSummaries", BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(method);
        var summaries = (IReadOnlyList<ConcreteBeamDesignSummary>)method!.Invoke(null,
        [
            1, eLength.inch,
            new[] { "B1" }, new[] { 120d }, new[] { "TOP" }, new[] { 1d }, new[] { 2d }, new[] { 3d }, new[] { 4d },
            new[] { "BOTTOM" }, new[] { 5d }, new[] { 6d }, new[] { 7d }, new[] { 8d },
            new[] { "VMAJOR" }, new[] { 9d }, new[] { 10d }, new[] { 11d }, new[] { 12d },
            new[] { "TL" }, new[] { 13d }, new[] { "TT" }, new[] { 14d }, new[] { "ETABS error" }, new[] { "ETABS warning" }
        ])!;

        var summary = Assert.Single(summaries);
        var inchInMetres = 0.0254;
        var squareInchInSquareMetres = inchInMetres * inchInMetres;
        Assert.Equal("B1", summary.FrameName);
        Assert.Equal(3.048, summary.Location.Value, 12);
        Assert.Equal("m", summary.Location.Unit);
        Assert.Equal("TOP", summary.TopCombo);
        Assert.Equal(1 * squareInchInSquareMetres, summary.TopArea.Value, 12);
        Assert.Equal("m2", summary.TopArea.Unit);
        Assert.Equal(2 * squareInchInSquareMetres, summary.TopAreaRequired.Value, 12);
        Assert.Equal(3 * squareInchInSquareMetres, summary.TopAreaMinimum.Value, 12);
        Assert.Equal(4 * squareInchInSquareMetres, summary.TopAreaProvided.Value, 12);
        Assert.Equal("BOTTOM", summary.BottomCombo);
        Assert.Equal(5 * squareInchInSquareMetres, summary.BottomArea.Value, 12);
        Assert.Equal("m2", summary.BottomArea.Unit);
        Assert.Equal(6 * squareInchInSquareMetres, summary.BottomAreaRequired.Value, 12);
        Assert.Equal(7 * squareInchInSquareMetres, summary.BottomAreaMinimum.Value, 12);
        Assert.Equal(8 * squareInchInSquareMetres, summary.BottomAreaProvided.Value, 12);
        Assert.Equal("VMAJOR", summary.MajorShearCombo);
        Assert.Equal(9 * inchInMetres, summary.MajorShearArea.Value, 12);
        Assert.Equal("m2/m", summary.MajorShearArea.Unit);
        Assert.Equal(10 * inchInMetres, summary.MajorShearAreaRequired.Value, 12);
        Assert.Equal("m2/m", summary.MajorShearAreaRequired.Unit);
        Assert.Equal(11 * inchInMetres, summary.MajorShearAreaMinimum.Value, 12);
        Assert.Equal("m2/m", summary.MajorShearAreaMinimum.Unit);
        Assert.Equal(12 * inchInMetres, summary.MajorShearAreaProvided.Value, 12);
        Assert.Equal("m2/m", summary.MajorShearAreaProvided.Unit);
        Assert.Equal("TL", summary.TorsionLongitudinalCombo);
        Assert.Equal(13 * squareInchInSquareMetres, summary.TorsionLongitudinalArea.Value, 12);
        Assert.Equal("m2", summary.TorsionLongitudinalArea.Unit);
        Assert.Equal("TT", summary.TorsionTotalCombo);
        Assert.Equal(14 * inchInMetres, summary.TorsionTotalArea.Value, 12);
        Assert.Equal("m2/m", summary.TorsionTotalArea.Unit);
        Assert.Equal("ETABS error", summary.ErrorSummary);
        Assert.Equal("ETABS warning", summary.WarningSummary);
        Assert.True(summary.RequiresEngineerReview);
    }
}
