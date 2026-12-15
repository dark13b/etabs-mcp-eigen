using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Gateway;

namespace EtabsMcp.UnitTests;

/// <summary>
/// Covers EtabsGateway.EnsureSingleRunningInstance -- the guard that
/// AttachAsync runs before calling cHelper.GetObject.
///
/// Regression this locks down: cHelper.GetObject has no process- or
/// model-scoped overload (see docs/wiki/etabs-v22-function-inventory.md), so
/// it binds to whichever running-object-table entry ETABS itself currently
/// considers active. With more than one ETABS.exe running, that pick is not
/// under this server's control and does not change across disconnect/
/// reconnect -- attach_to_etabs kept returning a different user's model
/// (SampleModelB) instead of the intended one (SampleModelA) regardless of how
/// many times disconnect/attach were retried. The fix refuses deterministically
/// instead of guessing; these tests drive the real guard with synthetic
/// process lists, so they need no running ETABS instance.
/// </summary>
public sealed class AttachInstanceSelectionTests
{
    [Fact]
    public void No_running_instances_does_not_throw()
    {
        EtabsGateway.EnsureSingleRunningInstance([]);
    }

    [Fact]
    public void Exactly_one_running_instance_does_not_throw()
    {
        EtabsGateway.EnsureSingleRunningInstance(
            [new EtabsGateway.RunningEtabsProcess(1234, "ETABS Ultimate 22.7.0 - SampleModelA")]);
    }

    [Fact]
    public void Two_running_instances_are_refused_with_multiple_etabs_instances()
    {
        var processes = new[]
        {
            new EtabsGateway.RunningEtabsProcess(1234, "ETABS Ultimate 22.7.0 - SampleModelA"),
            new EtabsGateway.RunningEtabsProcess(5678, "ETABS Ultimate 22.7.0 - SampleModelB"),
        };

        var thrown = Assert.Throws<EtabsMcpException>(() => EtabsGateway.EnsureSingleRunningInstance(processes));

        Assert.Equal(ErrorCode.MultipleEtabsInstances, thrown.Code);
        Assert.Contains("PID 1234", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("SampleModelA", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("PID 5678", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("SampleModelB", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Instances_with_no_window_title_are_still_reported()
    {
        var processes = new[]
        {
            new EtabsGateway.RunningEtabsProcess(1, null),
            new EtabsGateway.RunningEtabsProcess(2, ""),
        };

        var thrown = Assert.Throws<EtabsMcpException>(() => EtabsGateway.EnsureSingleRunningInstance(processes));

        Assert.Equal(ErrorCode.MultipleEtabsInstances, thrown.Code);
        Assert.Contains("PID 1", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("PID 2", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("no window title", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Three_or_more_running_instances_are_all_listed()
    {
        var processes = new[]
        {
            new EtabsGateway.RunningEtabsProcess(1, "A"),
            new EtabsGateway.RunningEtabsProcess(2, "B"),
            new EtabsGateway.RunningEtabsProcess(3, "C"),
        };

        var thrown = Assert.Throws<EtabsMcpException>(() => EtabsGateway.EnsureSingleRunningInstance(processes));

        Assert.Contains("3 ETABS instances are running", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("PID 1", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("PID 2", thrown.Message, StringComparison.Ordinal);
        Assert.Contains("PID 3", thrown.Message, StringComparison.Ordinal);
    }
}
