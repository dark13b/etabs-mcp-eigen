using System.Collections.Concurrent;
using EtabsMcp.Application.Results;
using EtabsMcp.Domain.Analysis;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Domain.Inspection;
using EtabsMcp.Domain.Results;

namespace EtabsMcp.UnitTests;

public sealed class ResultStoreTests
{
    [Fact]
    public void Stored_results_receive_unique_opaque_ids_with_at_least_128_bits_of_entropy()
    {
        var store = new InMemoryResultStore();
        var binding = AnalysisBinding();

        var first = store.Store(binding, "q1", [BaseReaction()]);
        var second = store.Store(binding, "q2", [BaseReaction()]);

        Assert.StartsWith(ResultId.Prefix, first.ResultId);
        Assert.Equal(26, first.ResultId.Length);
        Assert.True(ResultId.IsValid(first.ResultId));
        Assert.True(ResultId.IsValid(second.ResultId));
        Assert.NotEqual(first.ResultId, second.ResultId);
    }

    [Fact]
    public void Store_snapshots_the_input_and_rejects_unknown_or_malformed_ids()
    {
        var store = new InMemoryResultStore();
        var source = new List<BaseReactionResult> { BaseReaction() };
        var id = store.Store(AnalysisBinding(), "q", source).ResultId;
        source[0] = BaseReaction() with { Case = "CHANGED" };

        var stored = store.GetById<BaseReactionResult>(id, ResultFamily.BaseReactions, AnalysisBinding());

        Assert.Equal("DEAD", stored.Rows[0].Case);
        Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>("res_invalid", ResultFamily.BaseReactions, AnalysisBinding()));
        Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>("unknown", ResultFamily.BaseReactions, AnalysisBinding()));
    }

    [Fact]
    public void Query_cache_hits_and_duplicate_store_calls_reuse_one_result_id_and_descriptor()
    {
        var store = new InMemoryResultStore();
        var binding = AnalysisBinding();
        var first = store.Store(binding, "q", [BaseReaction()]);

        Assert.True(store.TryGetByQuery<BaseReactionResult>(binding, "q", out var hit));
        var duplicate = store.Store(binding, "q", [BaseReaction()]);

        Assert.Equal(first.ResultId, hit!.ResultId);
        Assert.Equal(first.ResultId, duplicate.ResultId);
        Assert.True(store.TryGetDescriptor(first.ResultId, out var descriptor));
        Assert.Equal(ResultFamily.BaseReactions, descriptor!.Family);
        Assert.Equal(1, descriptor.RowCount);
    }

    [Fact]
    public void Lookup_validates_exact_type_and_all_binding_dimensions()
    {
        var store = new InMemoryResultStore();
        var binding = AnalysisBinding();
        var id = store.Store(binding, "q", [BaseReaction()]).ResultId;

        var wrongType = Assert.Throws<EtabsMcpException>(() =>
            store.GetById<FrameForceResult>(id, ResultFamily.FrameForces, new("model-1", "r1", ResultFamily.FrameForces, 1)));
        var wrongModel = Assert.Throws<EtabsMcpException>(() =>
            store.GetById<BaseReactionResult>(id, ResultFamily.BaseReactions, binding with { ModelInstanceId = "model-2" }));
        var wrongRevision = Assert.Throws<EtabsMcpException>(() =>
            store.GetById<BaseReactionResult>(id, ResultFamily.BaseReactions, binding with { ModelRevision = "r2" }));
        var wrongGeneration = Assert.Throws<EtabsMcpException>(() =>
            store.GetById<BaseReactionResult>(id, ResultFamily.BaseReactions, binding with { AnalysisGeneration = 2 }));

        Assert.Equal(ErrorCode.ResultTypeMismatch, wrongType.Code);
        Assert.Equal(ErrorCode.ResultModelMismatch, wrongModel.Code);
        Assert.Equal(ErrorCode.ResultStale, wrongRevision.Code);
        Assert.Equal(ErrorCode.ResultStale, wrongGeneration.Code);
    }

    [Fact]
    public void Expired_results_are_removed_lazily_and_report_expiry_for_handle_lookup()
    {
        var clock = new ManualTimeProvider();
        var options = new ResultStoreOptions(TimeSpan.FromMinutes(1), 4, 1_000_000, 1_000_000);
        var store = new InMemoryResultStore(options, clock);
        var id = store.Store(AnalysisBinding(), "q", [BaseReaction()]).ResultId;

        clock.Advance(TimeSpan.FromMinutes(1));
        var error = Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>(id, ResultFamily.BaseReactions, AnalysisBinding()));

        Assert.Equal(ErrorCode.ResultExpired, error.Code);
        Assert.Equal(0, store.Diagnostics.EntryCount);
        Assert.Equal(1, store.Diagnostics.ExpiryCount);
    }

    [Fact]
    public void Lru_eviction_keeps_recently_used_entries()
    {
        var options = new ResultStoreOptions(TimeSpan.FromMinutes(1), 2, 1_000_000, 1_000_000);
        var store = new InMemoryResultStore(options);
        var binding = AnalysisBinding();
        var first = store.Store(binding, "q1", [BaseReaction()]).ResultId;
        var second = store.Store(binding, "q2", [BaseReaction()]).ResultId;
        Assert.True(store.TryGetByQuery<BaseReactionResult>(binding, "q1", out _));
        var third = store.Store(binding, "q3", [BaseReaction()]).ResultId;

        var evicted = Assert.Throws<EtabsMcpException>(() => store.GetById<BaseReactionResult>(second, ResultFamily.BaseReactions, binding));
        var retained = store.GetById<BaseReactionResult>(first, ResultFamily.BaseReactions, binding);
        var inserted = store.GetById<BaseReactionResult>(third, ResultFamily.BaseReactions, binding);

        Assert.Equal(ErrorCode.ResultNotFound, evicted.Code);
        Assert.Single(retained.Rows);
        Assert.Single(inserted.Rows);
        Assert.Equal(1, store.Diagnostics.EvictionCount);
    }

    [Fact]
    public void Total_serialized_byte_budget_evicts_before_inserting_the_new_entry()
    {
        var probe = new InMemoryResultStore();
        var binding = AnalysisBinding();
        probe.Store(binding, "probe", [BaseReaction()]);
        var entryBytes = probe.Diagnostics.BudgetedBytes;
        var store = new InMemoryResultStore(new ResultStoreOptions(TimeSpan.FromMinutes(1), 10, entryBytes * 2 - 1, entryBytes * 2 - 1));

        store.Store(binding, "q1", [BaseReaction()]);
        store.Store(binding, "q2", [BaseReaction()]);

        Assert.Equal(1, store.Diagnostics.EntryCount);
        Assert.Equal(1, store.Diagnostics.EvictionCount);
        Assert.True(store.Diagnostics.BudgetedBytes <= entryBytes * 2 - 1);
    }

    [Fact]
    public void Single_entry_budget_rejects_caching_without_truncating_the_result()
    {
        var probe = new InMemoryResultStore();
        probe.Store(AnalysisBinding(), "probe", [BaseReaction()]);
        var entryBytes = probe.Diagnostics.BudgetedBytes;
        var store = new InMemoryResultStore(new ResultStoreOptions(TimeSpan.FromMinutes(1), 10, entryBytes, entryBytes - 1));

        var error = Assert.Throws<EtabsMcpException>(() => store.Store(AnalysisBinding(), "q", [BaseReaction()]));

        Assert.Equal(ErrorCode.ResultTooLarge, error.Code);
        Assert.Equal(0, store.Diagnostics.EntryCount);
    }

    [Fact]
    public void Concurrent_queries_and_insertions_remain_bounded_and_consistent()
    {
        var options = new ResultStoreOptions(TimeSpan.FromMinutes(1), 16, 1_000_000, 1_000_000);
        var store = new InMemoryResultStore(options);
        var binding = AnalysisBinding();
        var errors = new ConcurrentBag<Exception>();

        Parallel.For(0, 64, index =>
        {
            try
            {
                store.Store(binding, $"q{index}", [BaseReaction()]);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        });

        Parallel.For(0, 64, _ =>
        {
            try
            {
            store.TryGetByQuery<BaseReactionResult>(binding, "q63", out StoredResult<BaseReactionResult>? ignored);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        });

        Assert.Empty(errors);
        Assert.InRange(store.Diagnostics.EntryCount, 0, 16);
    }

    private static ResultBinding AnalysisBinding() => new("model-1", "r1", ResultFamily.BaseReactions, 1);

    private static BaseReactionResult BaseReaction() => new(
        "DEAD", "Static", 0,
        new CanonicalValue(1, "kN"), new(2, "kN"), new(3, "kN"),
        new(4, "kN-m"), new(5, "kN-m"), new(6, "kN-m"),
        new(0, "m"), new(0, "m"), new(0, "m"));

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan duration) => now += duration;
    }
}
