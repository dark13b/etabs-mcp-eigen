using ETABSv1;
using EtabsMcp.Etabs.Units;

namespace EtabsMcp.UnitTests;

public sealed class EtabsUnitConverterTests
{
    [Fact]
    public void Imperial_force_moment_and_distributed_loads_convert_to_canonical_units()
    {
        Assert.Equal(4.4482216152605, EtabsUnitConverter.CanonicalForce(1, eForce.kip).Value, 12);
        Assert.Equal(1.3558179483314, EtabsUnitConverter.CanonicalMoment(1, eForce.kip, eLength.ft).Value, 12);
        Assert.Equal(14.593902937206, EtabsUnitConverter.CanonicalForcePerLength(1, eForce.kip, eLength.ft).Value, 12);
        Assert.Equal(47.880258980335, EtabsUnitConverter.CanonicalForcePerArea(1, eForce.kip, eLength.ft).Value, 10);
    }

    [Fact]
    public void Metric_gravitational_units_convert_to_kilonewtons()
    {
        Assert.Equal(9.80665, EtabsUnitConverter.CanonicalForce(1, eForce.tonf).Value, 10);
        Assert.Equal(0.00980665, EtabsUnitConverter.CanonicalForce(1, eForce.kgf).Value, 10);
    }

    [Fact]
    public void Fahrenheit_temperature_differences_convert_to_celsius_differences()
    {
        var converted = EtabsUnitConverter.CanonicalTemperatureChange(18, eTemperature.F);

        Assert.Equal(10, converted.Value, 12);
        Assert.Equal("C", converted.Unit);
    }
}
