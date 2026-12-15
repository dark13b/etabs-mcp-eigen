using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Units;

namespace EtabsMcp.Application.Units;

public static class UnitConverter
{
    public static Quantity Convert(Quantity source, EngineeringUnit targetUnit)
    {
        var sourceDefinition = GetDefinition(source.Unit);
        var targetDefinition = GetDefinition(targetUnit);
        if (sourceDefinition.Dimension != targetDefinition.Dimension)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidUnits,
                $"Cannot convert {source.Unit.ToSymbol()} to {targetUnit.ToSymbol()} because their dimensions differ.");
        }

        var canonicalValue = source.Value * sourceDefinition.ToCanonicalFactor;
        return new(canonicalValue / targetDefinition.ToCanonicalFactor, targetUnit);
    }

    public static Quantity ToCanonical(Quantity source)
    {
        var target = GetDefinition(source.Unit).Dimension switch
        {
            UnitDimension.Force => EngineeringUnit.Kilonewton,
            UnitDimension.Length => EngineeringUnit.Meter,
            UnitDimension.Stress => EngineeringUnit.KilonewtonPerSquareMeter,
            UnitDimension.Moment => EngineeringUnit.KilonewtonMeter,
            UnitDimension.Time => EngineeringUnit.Second,
            UnitDimension.Temperature => EngineeringUnit.Celsius,
            UnitDimension.Dimensionless => source.Unit,
            _ => throw new ArgumentOutOfRangeException()
        };
        return Convert(source, target);
    }

    private static UnitDefinition GetDefinition(EngineeringUnit unit) => unit switch
    {
        EngineeringUnit.Newton => new(UnitDimension.Force, 0.001),
        EngineeringUnit.Kilonewton => new(UnitDimension.Force, 1),
        EngineeringUnit.Meter => new(UnitDimension.Length, 1),
        EngineeringUnit.Millimeter => new(UnitDimension.Length, 0.001),
        EngineeringUnit.Centimeter => new(UnitDimension.Length, 0.01),
        EngineeringUnit.Micron => new(UnitDimension.Length, 0.000001),
        EngineeringUnit.Inch => new(UnitDimension.Length, 0.0254),
        EngineeringUnit.Foot => new(UnitDimension.Length, 0.3048),
        EngineeringUnit.Pascal => new(UnitDimension.Stress, 0.001),
        EngineeringUnit.Megapascal => new(UnitDimension.Stress, 1000),
        EngineeringUnit.KilonewtonPerSquareMeter => new(UnitDimension.Stress, 1),
        EngineeringUnit.NewtonMillimeter => new(UnitDimension.Moment, 0.000001),
        EngineeringUnit.KilonewtonMeter => new(UnitDimension.Moment, 1),
        EngineeringUnit.Ratio => new(UnitDimension.Dimensionless, 1),
        EngineeringUnit.Percent => new(UnitDimension.Dimensionless, 0.01),
        EngineeringUnit.Second => new(UnitDimension.Time, 1),
        EngineeringUnit.Celsius => new(UnitDimension.Temperature, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, null)
    };

    private readonly record struct UnitDefinition(UnitDimension Dimension, double ToCanonicalFactor);

    private enum UnitDimension
    {
        Force,
        Length,
        Stress,
        Moment,
        Dimensionless,
        Time,
        Temperature
    }
}
