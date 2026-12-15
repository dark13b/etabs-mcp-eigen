using EtabsMcp.Application.Inspection;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.UnitTests;

public sealed class ModelNameFilterTests
{
    [Fact]
    public void Glob_filter_supports_case_insensitive_star_and_question_mark()
    {
        var source = new[] { "Column-01", "column-02", "Beam-01" };

        var filtered = ModelNameFilter.Apply(source, " COLUMN-0? ", value => value);

        Assert.Equal(["Column-01", "column-02"], filtered);
    }

    [Fact]
    public void Oversized_or_control_bearing_pattern_is_rejected()
    {
        var oversized = Assert.Throws<EtabsMcpException>(() =>
            ModelNameFilter.Apply(Array.Empty<string>(), new string('x', 129), value => value));
        var control = Assert.Throws<EtabsMcpException>(() =>
            ModelNameFilter.Apply(Array.Empty<string>(), "A\n*", value => value));

        Assert.Equal(ErrorCode.InvalidFilter, oversized.Code);
        Assert.Equal(ErrorCode.InvalidFilter, control.Code);
    }
}
