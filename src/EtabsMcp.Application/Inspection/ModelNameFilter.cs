using System.Text.RegularExpressions;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Inspection;

public static class ModelNameFilter
{
    public const int MaximumPatternLength = 128;

    public static IReadOnlyList<T> Apply<T>(IReadOnlyList<T> source, string? pattern, Func<T, string> nameSelector)
    {
        var normalized = Normalize(pattern);
        if (normalized.Length == 0)
        {
            return source;
        }

        var expression = "^" + Regex.Escape(normalized).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        var matcher = new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        return source.Where(item => matcher.IsMatch(nameSelector(item))).ToArray();
    }

    public static string Normalize(string? pattern)
    {
        var normalized = pattern?.Trim() ?? string.Empty;
        if (normalized.Length > MaximumPatternLength || normalized.Any(char.IsControl))
        {
            throw new EtabsMcpException(ErrorCode.InvalidFilter, $"Name pattern must contain at most {MaximumPatternLength} non-control characters.");
        }

        return normalized.ToUpperInvariant();
    }
}
