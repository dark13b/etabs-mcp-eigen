using System.Reflection;
using EtabsMcp.Domain.Results;
using EtabsMcp.Server.Tools;

namespace EtabsMcp.ContractTests;

public sealed class ResultContractToolRegistrationTests
{
    [Fact]
    public void Result_detail_is_a_bounded_three_value_contract()
    {
        Assert.Equal(["Summary", "Compact", "Full"], Enum.GetNames<ResultDetail>());
    }

    [Fact]
    public void Result_heavy_tools_default_to_summary_and_handle_pages_default_to_compact()
    {
        var analysis = typeof(AnalysisResultTools).GetMethod(nameof(AnalysisResultTools.GetFrameForces))!;
        var design = typeof(DesignResultTools).GetMethod(nameof(DesignResultTools.GetSteelDesignSummary))!;
        var handle = typeof(ResultHandleTools).GetMethod(nameof(ResultHandleTools.GetResultPage))!;

        Assert.Equal(ResultDetail.Summary, analysis.GetParameters().Single(parameter => parameter.Name == "detail").DefaultValue);
        Assert.Equal(ResultDetail.Summary, design.GetParameters().Single(parameter => parameter.Name == "detail").DefaultValue);
        Assert.Equal(ResultDetail.Compact, handle.GetParameters().Single(parameter => parameter.Name == "detail").DefaultValue);
    }
}
