using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using EtabsMcp.Application.Configuration;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Covers audit finding P1-4: MaxNativeResultRows was enforced on only four of the ten native
/// ETABS result readers. The other six validated the native return code and then projected the
/// whole native array straight into managed records, so the only backstop was the serialized-byte
/// limit -- which fires long after both the COM arrays and the managed projection exist.
///
/// The fix routes every reader through EtabsGateway.ProjectResultRows, which applies the budget
/// and only then projects. These tests come in two halves:
///
///   1. Guard behaviour, driven directly with synthetic counts. No large arrays are allocated:
///      the whole point of the guard is that it runs before allocation, so it can be proven with
///      a projector that would throw if it were ever invoked.
///
///   2. Reader wiring, asserted against the gateway source. Testing the helper alone is not
///      enough -- a reader can still forget to call it -- and the readers themselves cannot be
///      driven without a live ETABS COM instance. A source-level assertion is what remains to
///      prove, per reader, that the cap sits between return-code validation and projection.
/// </summary>
public sealed class NativeResultRowCapTests
{
    private const int Cap = 250;

    /// <summary>Reader method name paired with the native ETABS function it reads.</summary>
    public static TheoryData<string, string> Readers() => new()
    {
        { "ReadBaseReactionsAsync", "Results.BaseReact" },
        { "ReadJointDisplacementsAsync", "Results.JointDispl" },
        { "ReadJointReactionsAsync", "Results.JointReact" },
        { "ReadFrameForcesAsync", "Results.FrameForce" },
        { "ReadAreaForcesAsync", "Results.AreaForceShell" },
        { "ReadShellStressesAsync", "Results.AreaStressShell" },
        { "ReadPierForcesAsync", "Results.PierForce" },
        { "ReadSpandrelForcesAsync", "Results.SpandrelForce" },
        { "ReadStoryDriftsAsync", "Results.StoryDrifts" },
        { "ReadModalParticipationAsync", "Results.ModalParticipatingMassRatios" },
    };

    public static TheoryData<string> ResultFunctions()
    {
        var functions = new TheoryData<string>();
        foreach (var row in Readers())
        {
            functions.Add((string)row[1]);
        }

        return functions;
    }

    // ---------------------------------------------------------------------
    // 1. Guard behaviour
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(Cap - 1)]
    [InlineData(Cap)]
    public void Counts_up_to_and_including_the_cap_are_projected(int count)
    {
        var rows = EtabsGateway.ProjectResultRows("Results.BaseReact", count, Cap, index => index * 2);

        Assert.Equal(count, rows.Length);
        Assert.Equal(Enumerable.Range(0, count).Select(index => index * 2), rows);
    }

    [Fact]
    public void A_count_exactly_equal_to_the_cap_succeeds()
    {
        var rows = EtabsGateway.ProjectResultRows("Results.FrameForce", Cap, Cap, index => index);

        Assert.Equal(Cap, rows.Length);
        Assert.Equal(Cap - 1, rows[^1]);
    }

    [Theory]
    [InlineData(Cap + 1)]
    [InlineData(Cap + 2)]
    [InlineData(int.MaxValue)]
    public void A_count_above_the_cap_is_rejected_with_the_controlled_error(int count)
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ProjectResultRows<int>("Results.FrameForce", count, Cap, _ =>
                throw new InvalidOperationException("Projection must not run once the cap has failed.")));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
    }

    [Theory]
    [MemberData(nameof(ResultFunctions))]
    public void The_over_limit_error_names_the_function_and_reports_both_counts(string function)
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ProjectResultRows<int>(function, Cap + 1, Cap, index => index));

        Assert.Equal(ErrorCode.ResponseTooLarge, error.Code);
        Assert.Contains(function, error.Message, StringComparison.Ordinal);
        Assert.Contains((Cap + 1).ToString(), error.Message, StringComparison.Ordinal);
        Assert.Contains(Cap.ToString(), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_over_limit_error_suggests_narrowing_the_request()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ProjectResultRows<int>("Results.AreaStressShell", Cap + 1, Cap, index => index));

        Assert.Contains("Narrow the request", error.Message, StringComparison.Ordinal);
        Assert.Contains("load cases", error.Message, StringComparison.Ordinal);
        Assert.Contains("combinations", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_over_limit_error_does_not_leak_native_arrays_or_stack_detail()
    {
        var error = Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ProjectResultRows<int>("Results.JointDispl", Cap + 1, Cap, index => index));

        Assert.DoesNotContain("System.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("[]", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Projection_does_not_run_when_the_cap_fails()
    {
        var projected = 0;

        Assert.Throws<EtabsMcpException>(() =>
            EtabsGateway.ProjectResultRows("Results.AreaForceShell", Cap + 1, Cap, index =>
            {
                projected++;
                return index;
            }));

        Assert.Equal(0, projected);
    }

    [Fact]
    public void Zero_results_return_an_empty_projection_without_invoking_the_projector()
    {
        var projected = 0;

        var rows = EtabsGateway.ProjectResultRows("Results.StoryDrifts", 0, Cap, index =>
        {
            projected++;
            return index;
        });

        Assert.Empty(rows);
        Assert.Equal(0, projected);
    }

    [Fact]
    public void Small_result_sets_preserve_their_mapping_and_row_order()
    {
        string[] stories = ["STORY3", "STORY2", "STORY1"];
        double[] drifts = [0.001, 0.002, 0.003];

        var rows = EtabsGateway.ProjectResultRows(
            "Results.StoryDrifts", stories.Length, Cap, index => (stories[index], drifts[index]));

        Assert.Equal(3, rows.Length);
        Assert.Equal(("STORY3", 0.001), rows[0]);
        Assert.Equal(("STORY2", 0.002), rows[1]);
        Assert.Equal(("STORY1", 0.003), rows[2]);
    }

    [Fact]
    public void The_guard_is_driven_by_the_supplied_maximum_not_a_hard_coded_one()
    {
        Assert.Null(Record.Exception(() => EtabsGateway.DemandResultRowBudget("Results.PierForce", 5, 5)));
        Assert.Throws<EtabsMcpException>(() => EtabsGateway.DemandResultRowBudget("Results.PierForce", 6, 5));
    }

    [Fact]
    public void The_configured_default_row_limit_is_unchanged()
    {
        Assert.Equal(10_000, EtabsMcpConfiguration.DefaultMaxNativeResultRows);
    }

    // ---------------------------------------------------------------------
    // 2. Reader wiring
    // ---------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Readers))]
    public void Every_reader_caps_after_return_code_validation_and_before_projection(string reader, string function)
    {
        var body = ExtractReaderBody(ReadGatewaySource(), reader);

        var validationIndex = body.IndexOf($"RequireResultSuccess(\"{function}\"", StringComparison.Ordinal);
        var capIndex = body.IndexOf($"ProjectResultRows(\"{function}\"", StringComparison.Ordinal);

        Assert.True(validationIndex >= 0, $"{reader} does not validate the native return code for {function}.");
        Assert.True(capIndex >= 0, $"{reader} does not project {function} through the row-capped ProjectResultRows helper.");
        Assert.True(
            capIndex > validationIndex,
            $"{reader} must apply the native row cap after validating the {function} return code, so that ETABS' own no-records signal still surfaces as NO_RESULTS.");
    }

    [Theory]
    [MemberData(nameof(Readers))]
    public void No_reader_projects_native_rows_outside_the_capped_helper(string reader, string function)
    {
        var body = ExtractReaderBody(ReadGatewaySource(), reader);

        Assert.DoesNotContain("Enumerable.Range(", body, StringComparison.Ordinal);
        Assert.Contains($"ProjectResultRows(\"{function}\"", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// Future-proofing: any newly added Results.* reader must route through the capped helper too.
    /// Restricted to the Results.* namespace because DesignSteel.*/DesignConcrete.* summary reads
    /// are single-frame and are bounded by RequireAlignedResultArrays instead.
    /// </summary>
    [Fact]
    public void Every_native_results_call_in_the_gateway_is_row_capped()
    {
        var source = ReadGatewaySource();

        var validated = Regex.Matches(source, @"RequireResultSuccess\(""(Results\.[A-Za-z0-9_]+)""")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        var capped = Regex.Matches(source, @"ProjectResultRows\(""(Results\.[A-Za-z0-9_]+)""")
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(validated);
        Assert.Equal(validated, capped);
    }

    [Fact]
    public void The_instance_helper_applies_the_configured_row_limit()
    {
        Assert.Contains(
            "ProjectResultRows(function, count, maxNativeResultRows, projectRow)",
            ReadGatewaySource(),
            StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------------
    // Source access
    // ---------------------------------------------------------------------

    private static string ReadGatewaySource([CallerFilePath] string testFilePath = "")
    {
        // tests/EtabsMcp.UnitTests/<this file> -> src/EtabsMcp.Etabs/Gateway/EtabsGateway.cs
        var gatewayPath = Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(testFilePath)!, "..", "..", "src", "EtabsMcp.Etabs", "Gateway", "EtabsGateway.cs"));

        Assert.True(
            File.Exists(gatewayPath),
            $"Expected the gateway source at '{gatewayPath}'. These structural tests read the source tree the assembly was compiled from.");

        return File.ReadAllText(gatewayPath);
    }

    private static string ExtractReaderBody(string source, string reader)
    {
        var start = source.IndexOf($" {reader}(", StringComparison.Ordinal);
        Assert.True(start >= 0, $"Reader {reader} was not found in EtabsGateway.cs.");

        var end = source.IndexOf("\n    public ", start, StringComparison.Ordinal);
        return end < 0 ? source[start..] : source[start..end];
    }
}
