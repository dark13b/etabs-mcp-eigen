using EtabsMcp.Application.Editing;
using EtabsMcp.Application.Security;
using EtabsMcp.Domain.Errors;

namespace EtabsMcp.UnitTests;

public sealed class ConfirmationTokenStoreTests
{
    [Fact]
    public void Expired_token_has_explicit_error_and_cannot_be_reused()
    {
        var time = new AdjustableTimeProvider(DateTimeOffset.Parse("2026-07-12T00:00:00Z")); var store = new ConfirmationTokenStore(time); var grant = store.Issue("cs1", "r1");
        time.Advance(TimeSpan.FromMinutes(11));
        var expired = Assert.Throws<EtabsMcpException>(() => store.Consume(grant.Token, "cs1", "r1")); Assert.Equal(ErrorCode.ConfirmationExpired, expired.Code);
        var reused = Assert.Throws<EtabsMcpException>(() => store.Consume(grant.Token, "cs1", "r1")); Assert.Equal(ErrorCode.ConfirmationRequired, reused.Code);
    }

    [Fact]
    public void Mismatched_consume_attempt_does_not_burn_the_real_grant()
    {
        var gate = new InMemoryHumanApprovalGate();
        var store = new ConfirmationTokenStore(approvalGate: gate);
        var token = store.Issue("cs1", "r1").Token;
        gate.Approve(token);

        var mismatched = Assert.Throws<EtabsMcpException>(() => store.Consume(token, "cs1", "wrong-revision"));
        Assert.Equal(ErrorCode.ConfirmationRequired, mismatched.Code);

        // The real grant must still be usable: a wrong guess on the same token
        // must not consume the single-use slot out from under the real caller.
        store.Consume(token, "cs1", "r1");
    }

    [Fact]
    public async Task Concurrent_consumers_allow_exactly_one_success()
    {
        var gate = new InMemoryHumanApprovalGate();
        var store = new ConfirmationTokenStore(approvalGate: gate); var token = store.Issue("cs1", "r1").Token;
        gate.Approve(token);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => { try { store.Consume(token, "cs1", "r1"); return true; } catch (EtabsMcpException) { return false; } })));
        Assert.Single(outcomes, value => value);
    }

    [Fact]
    public void Expired_grants_are_swept_before_the_outstanding_grant_budget_is_checked()
    {
        var time = new AdjustableTimeProvider(DateTimeOffset.Parse("2026-07-12T00:00:00Z"));
        var store = new ConfirmationTokenStore(time);
        for (var index = 0; index < 100; index++) store.Issue($"cs{index}", "r1");

        var full = Assert.Throws<EtabsMcpException>(() => store.Issue("over-budget", "r1"));
        Assert.Equal(ErrorCode.ResponseTooLarge, full.Code);

        time.Advance(TimeSpan.FromMinutes(11));
        var replacement = store.Issue("replacement", "r1");
        Assert.False(string.IsNullOrWhiteSpace(replacement.Token));
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan duration) => now += duration;
    }
}
