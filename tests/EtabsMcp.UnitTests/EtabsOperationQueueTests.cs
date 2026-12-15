using System.Collections.Concurrent;
using EtabsMcp.Domain.Errors;
using EtabsMcp.Etabs.Threading;

namespace EtabsMcp.UnitTests;

public sealed class EtabsOperationQueueTests
{
    [Fact]
    public async Task Concurrent_requests_execute_fifo_on_one_dedicated_thread()
    {
        await using var queue = new EtabsOperationQueue();
        var executionOrder = new ConcurrentQueue<int>();
        var threadIds = new ConcurrentQueue<int>();

        var operations = Enumerable.Range(1, 3)
            .Select(index => queue.InvokeAsync(() =>
            {
                executionOrder.Enqueue(index);
                threadIds.Enqueue(Environment.CurrentManagedThreadId);
                return index;
            }, TimeSpan.FromSeconds(2)))
            .ToArray();

        var results = await Task.WhenAll(operations);

        Assert.Equal([1, 2, 3], results);
        Assert.Equal([1, 2, 3], executionOrder);
        Assert.Single(threadIds.Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, threadIds.First());
    }

    [Fact]
    public async Task Timeout_is_reported_without_claiming_the_underlying_call_was_cancelled()
    {
        await using var queue = new EtabsOperationQueue();
        using var releaseCall = new ManualResetEventSlim();

        var operation = queue.InvokeAsync(() =>
        {
            releaseCall.Wait();
            return 42;
        }, TimeSpan.FromMilliseconds(50));

        var error = await Assert.ThrowsAsync<EtabsMcpException>(() => operation);
        Assert.Equal(ErrorCode.OperationTimeout, error.Code);

        releaseCall.Set();
        Assert.Equal(7, await queue.InvokeAsync(() => 7, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Queue_rejects_new_work_once_bounded_capacity_is_reached()
    {
        await using var queue = new EtabsOperationQueue();
        using var releaseCall = new ManualResetEventSlim();
        using var callStarted = new ManualResetEventSlim();

        // Occupies the single dedicated worker thread so nothing queued behind
        // it is dequeued while this test fills the bounded buffer. callStarted
        // is set from inside Execute() on the worker thread, so once it is
        // observed here the BlockingCollection is guaranteed to be empty.
        var blocking = queue.InvokeAsync(() =>
        {
            callStarted.Set();
            releaseCall.Wait();
            return 0;
        }, TimeSpan.FromSeconds(5));

        Assert.True(callStarted.Wait(TimeSpan.FromSeconds(2)), "The worker thread did not start executing the blocking call.");

        // Fill the bounded buffer exactly to capacity behind the blocking call.
        var buffered = Enumerable.Range(0, EtabsOperationQueue.MaxQueuedOperations)
            .Select(_ => queue.InvokeAsync(() => 0, TimeSpan.FromSeconds(5)))
            .ToArray();

        var error = await Assert.ThrowsAsync<EtabsMcpException>(
            () => queue.InvokeAsync(() => 0, TimeSpan.FromMilliseconds(50)));
        Assert.Equal(ErrorCode.QueueCapacityExceeded, error.Code);

        releaseCall.Set();
        await blocking;
        await Task.WhenAll(buffered);
    }
}
