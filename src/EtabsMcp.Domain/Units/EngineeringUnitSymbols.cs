namespace EtabsMcp.Domain.Units;

public static class EngineeringUnitSymbols
{
    private static readonly IReadOnlyDictionary<EngineeringUnit, string> Symbols =
        new Dictionary<EngineeringUnit, string>
        {
            [EngineeringUnit.Newton] = "N",
            [EngineeringUnit.Kilonewton] = "kN",
            [EngineeringUnit.Meter] = "m",
            [EngineeringUnit.Millimeter] = "mm",
            [EngineeringUnit.Centimeter] = "cm",
            [EngineeringUnit.Micron] = "micron",
            [EngineeringUnit.Inch] = "in",
            [EngineeringUnit.Foot] = "ft",
            [EngineeringUnit.Pascal] = "Pa",
            [EngineeringUnit.Megapascal] = "MPa",
            [EngineeringUnit.KilonewtonPerSquareMeter] = "kN/m2",
            [EngineeringUnit.NewtonMillimeter] = "N-mm",
            [EngineeringUnit.KilonewtonMeter] = "kN-m",
            [EngineeringUnit.Ratio] = "ratio",
            [EngineeringUnit.Second] = "sec",
            [EngineeringUnit.Percent] = "%",
            [EngineeringUnit.Celsius] = "C"
        };

    public static string ToSymbol(this EngineeringUnit unit) =>
        Symbols.TryGetValue(unit, out var symbol)
            ? symbol
            : throw new ArgumentOutOfRangeException(nameof(unit), unit, null);

    public static bool TryParse(string symbol, out EngineeringUnit unit)
    {
        foreach (var pair in Symbols)
        {
            if (string.Equals(pair.Value, symbol, StringComparison.Ordinal))
            {
                unit = pair.Key;
                return true;
            }
        }

        unit = default;
        return false;
    }
}
