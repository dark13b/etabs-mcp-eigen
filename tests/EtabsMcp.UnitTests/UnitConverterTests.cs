using EtabsMcp.Application.Units;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.UnitTests;

public sealed class UnitConverterTests
{
    [Theory]
    [InlineData(400, EngineeringUnit.Millimeter, 0.4, EngineeringUnit.Meter)]
    [InlineData(12500, EngineeringUnit.Newton, 12.5, EngineeringUnit.Kilonewton)]
    [InlineData(30, EngineeringUnit.Megapascal, 30000, EngineeringUnit.KilonewtonPerSquareMeter)]
    public void Supported_conversions_round_trip_without_changing_the_physical_value(
        double sourceValue,
        EngineeringUnit sourceUnit,
        double expectedValue,
        EngineeringUnit targetUnit)
    {
        var converted = UnitConverter.Convert(new Quantity(sourceValue, sourceUnit), targetUnit);
        var roundTrip = UnitConverter.Convert(converted, sourceUnit);

        Assert.Equal(expectedValue, converted.Value, 10);
        Assert.Equal(sourceValue, roundTrip.Value, 10);
    }

    [Fact]
    public void Canonicalize_uses_kilonewtons_meters_and_kilonewtons_per_square_meter()
    {
        Assert.Equal(new Quantity(2.5, EngineeringUnit.Meter),
            UnitConverter.ToCanonical(new Quantity(2500, EngineeringUnit.Millimeter)));
        Assert.Equal(new Quantity(8, EngineeringUnit.Kilonewton),
            UnitConverter.ToCanonical(new Quantity(8000, EngineeringUnit.Newton)));
        Assert.Equal(new Quantity(25000, EngineeringUnit.KilonewtonPerSquareMeter),
            UnitConverter.ToCanonical(new Quantity(25, EngineeringUnit.Megapascal)));
    }

    [Fact]
    public void Incompatible_dimensions_are_rejected_as_invalid_units()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            UnitConverter.Convert(new Quantity(1, EngineeringUnit.Meter), EngineeringUnit.Kilonewton));

        Assert.Equal(ErrorCode.InvalidUnits, error.Code);
    }
}
