using System.Globalization;
using System.Text;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Pagination;
using EtabsMcp.Domain.Results;

namespace EtabsMcp.Application.Pagination;

public static class CursorPaginator
{
    public const int MaximumLimit = 200;

    public static PageResult<T> Page<T>(
        IReadOnlyList<T> source,
        string? cursor,
        int limit,
        string modelRevision,
        string queryKey = "",
        long analysisGeneration = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (limit is < 1 or > MaximumLimit)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidPagination,
                $"Pagination limit must be between 1 and {MaximumLimit}.");
        }

        var offset = cursor is null ? 0 : DecodeCursor(cursor, modelRevision, queryKey, analysisGeneration);
        if (offset > source.Count)
        {
            throw new EtabsMcpException(ErrorCode.InvalidCursor, "Cursor offset exceeds the result set.");
        }

        var items = source.Skip(offset).Take(limit).ToArray();
        var nextOffset = offset + items.Length;
        var nextCursor = nextOffset < source.Count ? EncodeCursor(modelRevision, queryKey, nextOffset, analysisGeneration) : null;
        return new(items, nextCursor, source.Count);
    }

    public static PageResult<T> Page<T>(
        IReadOnlyList<T> source,
        string? cursor,
        int limit,
        string resultId,
        ResultDetail detail,
        string queryFingerprint = "")
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(resultId);
        if (detail == ResultDetail.Summary)
        {
            throw new EtabsMcpException(ErrorCode.InvalidPagination, "Summary results do not use row pagination.");
        }

        var maximum = detail == ResultDetail.Compact ? 100 : MaximumLimit;
        if (limit < 1 || limit > maximum)
        {
            throw new EtabsMcpException(
                ErrorCode.InvalidPagination,
                $"{detail} result pagination limit must be between 1 and {maximum}.");
        }

        var offset = cursor is null ? 0 : DecodeHandleCursor(cursor, resultId, detail, queryFingerprint);
        if (offset > source.Count)
        {
            throw new EtabsMcpException(ErrorCode.InvalidCursor, "Cursor offset exceeds the result set.");
        }

        var items = source.Skip(offset).Take(limit).ToArray();
        var nextOffset = offset + items.Length;
        var nextCursor = nextOffset < source.Count ? EncodeHandleCursor(resultId, detail, queryFingerprint, nextOffset) : null;
        return new(items, nextCursor, source.Count);
    }

    private static string EncodeCursor(string revision, string queryKey, int offset, long analysisGeneration)
    {
        var bytes = Encoding.UTF8.GetBytes($"{revision}\n{analysisGeneration.ToString(CultureInfo.InvariantCulture)}\n{queryKey}\n{offset.ToString(CultureInfo.InvariantCulture)}");
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static int DecodeCursor(string cursor, string expectedRevision, string expectedQueryKey, long expectedAnalysisGeneration)
    {
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            var payload = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            var parts = payload.Split('\n');
            if (parts.Length != 4
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var analysisGeneration)
                || !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                || analysisGeneration < 0
                || offset < 0)
            {
                throw InvalidCursor();
            }

            if (!string.Equals(parts[0], expectedRevision, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(
                    ErrorCode.RevisionMismatch,
                    $"Cursor belongs to model revision {parts[0]}, not {expectedRevision}.");
            }

            if (analysisGeneration != expectedAnalysisGeneration)
            {
                throw new EtabsMcpException(ErrorCode.InvalidCursor, "Cursor belongs to a different analysis generation.");
            }

            if (!string.Equals(parts[2], expectedQueryKey, StringComparison.Ordinal))
            {
                throw new EtabsMcpException(ErrorCode.InvalidCursor, "Cursor belongs to different filter criteria.");
            }

            return offset;
        }
        catch (EtabsMcpException)
        {
            throw;
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            throw InvalidCursor();
        }
    }

    private static string EncodeHandleCursor(string resultId, ResultDetail detail, string queryFingerprint, int offset)
    {
        var payload = string.IsNullOrEmpty(queryFingerprint)
            ? $"{resultId}\n{detail}\n{offset.ToString(CultureInfo.InvariantCulture)}"
            : $"{resultId}\n{detail}\n{queryFingerprint}\n{offset.ToString(CultureInfo.InvariantCulture)}";
        var bytes = Encoding.UTF8.GetBytes(payload);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static int DecodeHandleCursor(string cursor, string expectedResultId, ResultDetail expectedDetail, string expectedQueryFingerprint)
    {
        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 += new string('=', (4 - base64.Length % 4) % 4);
            var payload = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            var parts = payload.Split('\n');
            var fingerprintPresent = !string.IsNullOrEmpty(expectedQueryFingerprint);
            var offsetPart = fingerprintPresent ? 3 : 2;
            var cursorFingerprint = fingerprintPresent && parts.Length == 4 ? parts[2] : "";
            if ((fingerprintPresent ? parts.Length != 4 : parts.Length != 3)
                || !int.TryParse(parts[offsetPart], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                || offset < 0
                || !string.Equals(parts[0], expectedResultId, StringComparison.Ordinal)
                || !Enum.TryParse<ResultDetail>(parts[1], ignoreCase: false, out var detail)
                || detail != expectedDetail
                || !string.Equals(cursorFingerprint, expectedQueryFingerprint, StringComparison.Ordinal))
            {
                throw InvalidCursor();
            }

            return offset;
        }
        catch (EtabsMcpException)
        {
            throw;
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            throw InvalidCursor();
        }
    }

    private static EtabsMcpException InvalidCursor() =>
        new(ErrorCode.InvalidCursor, "Pagination cursor is malformed.");
}
