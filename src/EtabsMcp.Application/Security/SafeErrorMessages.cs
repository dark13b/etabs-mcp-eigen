using System.Text;
using System.Text.RegularExpressions;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.Application.Security;

public static partial class SafeErrorMessages
{
    public const string GenericLocalFailure =
        "The ETABS operation failed due to a local error. Inspect the ETABS window and server logs.";

    public const string CancelledBeforeExecutionMessage =
        "The queued ETABS operation was cancelled before execution.";

    [GeneratedRegex(@"""(?:[A-Za-z]:[/\\]|\\\\)[^""\r\n<>|]+""|'(?:[A-Za-z]:[/\\]|\\\\)[^'\r\n<>|]+'", RegexOptions.Compiled, matchTimeoutMilliseconds: 1000)]
    private static partial Regex QuotedLocalPathRegex();

    [GeneratedRegex(
        @"(?:[A-Za-z]:[/\\]|\\\\)(?:[^\\/\r\n'""<>|?*:,;]+[/\\])*(?:[^\\/\r\n'""<>|?*:,;()\[\]{}]+?\.[A-Za-z0-9_$]{1,12}(?=$|[\s.,;:)\]}'""!?])|[^\s\\/\r\n'""<>|?*:,;()\[\]{}.]+(?:\.[^\s\\/\r\n'""<>|?*:,;()\[\]{}.]+)*(?:[ \t]+(?:(?:and|of|the|for|in|to|at|by|on|or)[ \t]+)?[A-Z0-9][^\s\\/\r\n'""<>|?*:,;()\[\]{}.]*)*)?",
        RegexOptions.Compiled,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex UnquotedLocalPathRegex();

    public static (string WireCode, string SafeMessage) FromException(Exception exception)
    {
        if (exception is EtabsMcpException etabsException)
        {
            return (ToWireCode(etabsException.Code), SanitizeMessage(etabsException.Message));
        }

        if (exception is OperationCanceledException)
        {
            return ("OPERATION_CANCELLED", CancelledBeforeExecutionMessage);
        }

        return ("INTERNAL_ERROR", GenericLocalFailure);
    }

    public static string SanitizeMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return GenericLocalFailure;
        }

        var scrubbed = QuotedLocalPathRegex().Replace(message, static match =>
        {
            var quote = match.Value[0];
            return $"{quote}<redacted-path>{quote}";
        });
        scrubbed = UnquotedLocalPathRegex().Replace(scrubbed, "<redacted-path>");
        return ModelTextSanitizer.SanitizeDisplayText(scrubbed);
    }

    public static string ToWireCode(ErrorCode code)
    {
        var name = code.ToString();
        var result = new StringBuilder(name.Length + 4);
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsUpper(name[index]))
            {
                result.Append('_');
            }

            result.Append(char.ToUpperInvariant(name[index]));
        }

        return result.ToString();
    }
}
