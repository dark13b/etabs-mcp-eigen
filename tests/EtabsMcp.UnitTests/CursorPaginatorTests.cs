using EtabsMcp.Application.Pagination;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.UnitTests;

public sealed class CursorPaginatorTests
{
    [Fact]
    public void Cursor_advances_through_stable_revision_without_duplicates()
    {
        var source = new[] { "A", "B", "C", "D", "E" };

        var first = CursorPaginator.Page(source, null, 2, "r4");
        var second = CursorPaginator.Page(source, first.NextCursor, 2, "r4");
        var third = CursorPaginator.Page(source, second.NextCursor, 2, "r4");

        Assert.Equal(["A", "B"], first.Items);
        Assert.Equal(["C", "D"], second.Items);
        Assert.Equal(["E"], third.Items);
        Assert.Null(third.NextCursor);
        Assert.Equal(5, first.Total);
    }

    [Fact]
    public void Malformed_cursor_is_rejected()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            CursorPaginator.Page(new[] { 1, 2 }, "not-base64", 1, "r0"));

        Assert.Equal(ErrorCode.InvalidCursor, error.Code);
    }

    [Fact]
    public void Cursor_from_an_older_model_revision_is_rejected()
    {
        var first = CursorPaginator.Page(new[] { 1, 2, 3 }, null, 1, "r0");

        var error = Assert.Throws<EtabsMcpException>(() =>
            CursorPaginator.Page(new[] { 1, 2, 3 }, first.NextCursor, 1, "r1"));

        Assert.Equal(ErrorCode.RevisionMismatch, error.Code);
    }

    [Fact]
    public void Cursor_cannot_be_reused_with_different_filter_criteria()
    {
        var first = CursorPaginator.Page(new[] { 1, 2, 3 }, null, 1, "r0", "name:A*");

        var error = Assert.Throws<EtabsMcpException>(() =>
            CursorPaginator.Page(new[] { 1, 2, 3 }, first.NextCursor, 1, "r0", "name:B*"));

        Assert.Equal(ErrorCode.InvalidCursor, error.Code);
    }

    [Fact]
    public void Cursor_from_an_older_analysis_generation_is_rejected()
    {
        var first = CursorPaginator.Page(new[] { 1, 2, 3 }, null, 1, "r0", "analysis", 1);

        var error = Assert.Throws<EtabsMcpException>(() =>
            CursorPaginator.Page(new[] { 1, 2, 3 }, first.NextCursor, 1, "r0", "analysis", 2));

        Assert.Equal(ErrorCode.InvalidCursor, error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(201)]
    public void Limit_outside_one_to_two_hundred_is_rejected(int limit)
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            CursorPaginator.Page(new[] { 1 }, null, limit, "r0"));

        Assert.Equal(ErrorCode.InvalidPagination, error.Code);
    }
}
