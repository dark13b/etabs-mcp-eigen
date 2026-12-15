using System.Reflection;
using ETABSv1;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

public sealed class ConcreteColumnDesignSummaryAdapterTests
{
    [Fact]
    public void Concrete_column_adapter_maps_etabs_field_order_and_canonical_units()
    {
        var method = typeof(EtabsGateway).GetMethod("MapConcreteColumnDesignSummaries", BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(method);
        var summaries = (IReadOnlyList<ConcreteColumnDesignSummary>)method!.Invoke(null,
        [
            1, eLength.inch,
            new[] { "C1" }, new[] { 7 }, new[] { 120d }, new[] { "PMM" }, new[] { 1d }, new[] { 0.82d },
            new[] { "VMAJOR" }, new[] { 2d }, new[] { "VMINOR" }, new[] { 3d }, new[] { "ETABS error" }, new[] { "ETABS warning" }
        ])!;

        var summary = Assert.Single(summaries);
        var inchInMetres = 0.0254;
        var squareInchInSquareMetres = inchInMetres * inchInMetres;
        Assert.Equal("C1", summary.FrameName);
        Assert.Equal(7, summary.DesignOption);
        Assert.Equal(3.048, summary.Location.Value, 12);
        Assert.Equal("m", summary.Location.Unit);
        Assert.Equal("PMM", summary.GoverningPmmCombo);
        Assert.Equal(1 * squareInchInSquareMetres, summary.PmmArea.Value, 12);
        Assert.Equal("m2", summary.PmmArea.Unit);
        Assert.Equal(0.82, summary.PmmRatio.Value, 12);
        Assert.Equal("ratio", summary.PmmRatio.Unit);
        Assert.Equal("VMAJOR", summary.GoverningMajorShearCombo);
        Assert.Equal(2 * inchInMetres, summary.MajorShearArea.Value, 12);
        Assert.Equal("m2/m", summary.MajorShearArea.Unit);
        Assert.Equal("VMINOR", summary.GoverningMinorShearCombo);
        Assert.Equal(3 * inchInMetres, summary.MinorShearArea.Value, 12);
        Assert.Equal("m2/m", summary.MinorShearArea.Unit);
        Assert.Equal("ETABS error", summary.ErrorSummary);
        Assert.Equal("ETABS warning", summary.WarningSummary);
        Assert.True(summary.RequiresEngineerReview);
    }
}
