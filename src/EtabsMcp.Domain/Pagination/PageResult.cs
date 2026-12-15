namespace EtabsMcp.Domain.Pagination;

public sealed record PageResult<T>(IReadOnlyList<T> Items, string? NextCursor, int Total);
