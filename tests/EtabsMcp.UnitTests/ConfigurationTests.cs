using EtabsMcp.Application.Configuration;
using EtabsMcp.Domain.Security;

namespace EtabsMcp.UnitTests;

public sealed class ConfigurationTests
{
    [Fact]
    public void Valid_configuration_canonicalizes_roots_and_preserves_explicit_mode()
    {
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.InspectOnly,
            [@"C:\Models\."],
            @"C:\EtabsMcpData\audit.jsonl");

        Assert.Equal(OperatingMode.InspectOnly, configuration.Mode);
        Assert.Equal(Path.GetFullPath(@"C:\Models"), configuration.AllowlistedRoots.Single());
        Assert.Equal(Path.GetFullPath(@"C:\EtabsMcpData\audit.jsonl"), configuration.AuditLogPath);
        Assert.Equal(1_000_000, configuration.MaxStructuredResponseBytes);
        Assert.Equal(10_000, configuration.MaxNativeResultRows);
        Assert.Equal(TimeSpan.FromMinutes(15), configuration.ResultStoreTtl);
        Assert.Equal(64, configuration.MaxResultStoreEntries);
        Assert.Equal(64L * 1024 * 1024, configuration.MaxResultStoreSerializedBytes);
        Assert.Equal(16L * 1024 * 1024, configuration.MaxSingleStoredResultSerializedBytes);
    }

    [Fact]
    public void Configuration_without_allowlisted_roots_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [],
            @"C:\EtabsMcpData\audit.jsonl"));
    }

    [Fact]
    public void Relative_audit_path_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"logs\audit.jsonl"));
    }

    [Fact]
    public void Configuration_below_the_minimum_structured_response_limit_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            1_023));
    }

    [Fact]
    public void Configuration_preserves_the_native_result_row_limit_and_rejects_zero()
    {
        var configuration = EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            1_024,
            250);

        Assert.Equal(250, configuration.MaxNativeResultRows);
        Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            1_024,
            0));
    }

    [Fact]
    public void Configuration_rejects_invalid_result_store_budgets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            resultStoreTtl: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => EtabsMcpConfiguration.Create(
            OperatingMode.EditWithConfirmation,
            [@"C:\Models"],
            @"C:\EtabsMcpData\audit.jsonl",
            maxResultStoreSerializedBytes: 100,
            maxSingleStoredResultSerializedBytes: 101));
    }
}
