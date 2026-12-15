using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Security;

public static class ModelTextSanitizer
{
    public const int MaximumLength = 256;
    public const int MaximumDisplayLength = MaximumLength;
    public const int MaximumIdentifierLength = 512;

    public static string Sanitize(string? value) => SanitizeDisplayText(value);

    public static string SanitizeDisplayText(string? value)
    {
        var clean = new string((value ?? string.Empty).Where(character => !char.IsControl(character)).ToArray());
        return clean.Length <= MaximumDisplayLength ? clean : clean[..MaximumDisplayLength];
    }

    public static string PreserveIdentifier(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > MaximumIdentifierLength)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidIdentifier,
                $"Model identifier length ({text.Length}) exceeds the maximum supported length of {MaximumIdentifierLength} characters.");
        }

        foreach (var character in text)
        {
            if (char.IsControl(character))
            {
                throw new EtabsMcpException(
                    ErrorCode.InvalidIdentifier,
                    "Model identifier contains unsupported control characters and cannot be safely addressed.");
            }
        }

        return text;
    }
}
