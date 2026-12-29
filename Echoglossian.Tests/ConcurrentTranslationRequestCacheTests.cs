// <copyright file="ConcurrentTranslationRequestCacheTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.Helpers;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the shared concurrent translation request cache used by the
///     translator implementations.
/// </summary>
public class ConcurrentTranslationRequestCacheTests
{
    /// <summary>
    ///     Verifies that concurrent requests for the same key share a single
    ///     in-flight task.
    /// </summary>
    /// <returns>A task that completes when the assertion finishes.</returns>
    [Fact]
    public async Task GetOrAddAsync_ConcurrentSameKey_CoalescesFactoryExecution()
    {
        var cache = new ConcurrentTranslationRequestCache();
        var invocationCount = 0;
        var releaseGate = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string?> Factory()
        {
            Interlocked.Increment(ref invocationCount);
            await releaseGate.Task;
            return "translated";
        }

        var first = cache.GetOrAddAsync("line", Factory);
        var second = cache.GetOrAddAsync("line", Factory);
        releaseGate.SetResult(true);

        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, invocationCount);
        Assert.All(results, static result => Assert.Equal("translated", result));
    }

    /// <summary>Leaving a shared request must not interrupt a remaining caller, including legacy callers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrAddAsync_FirstCallerCancels_KeepsOtherWaiter(bool legacyWaiter)
    {
        var cache = new ConcurrentTranslationRequestCache();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var provider = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken transport = default;
        var departing = cache.GetOrAddAsync("line", token =>
        {
            transport = token;
            return provider.Task;
        }, first.Token);
        var remaining = legacyWaiter
            ? cache.GetOrAddAsync("line", () => throw new InvalidOperationException("Duplicate request"))
            : cache.GetOrAddAsync("line", _ => throw new InvalidOperationException("Duplicate request"), second.Token);

        first.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => departing.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(first.Token, error.CancellationToken);
        Assert.False(transport.IsCancellationRequested);
        Assert.False(remaining.IsCompleted);
        provider.SetResult("translated");
        Assert.Equal("translated", await remaining.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(transport.IsCancellationRequested);
    }

    /// <summary>Only the last departure cancels the provider, and a retry can start before it finishes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrAddAsync_LastCallerCancels_RetrySurvivesLateFailure(bool twoCallers)
    {
        var cache = new ConcurrentTranslationRequestCache();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var abandoned = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryStarted = new TaskCompletionSource<Task<string?>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken transport = default;
        var owner = cache.GetOrAddAsync("line", token =>
        {
            transport = token;
            return abandoned.Task;
        }, first.Token);
        using var registration = transport.Register(() =>
            retryStarted.SetResult(cache.GetOrAddAsync("line", () => replacement.Task)));
        if (twoCallers)
        {
            var follower = cache.GetOrAddAsync(
                "line", _ => throw new InvalidOperationException("Duplicate request"), second.Token);
            second.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => follower.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(transport.IsCancellationRequested);
        }

        first.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner.WaitAsync(TimeSpan.FromSeconds(5)));
        var retry = await retryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(transport.IsCancellationRequested);
        Assert.False(abandoned.Task.IsCompleted);

        abandoned.SetException(new InvalidOperationException("Late provider failure"));
        var joined = cache.GetOrAddAsync("line", () => throw new InvalidOperationException("Lost retry"));
        replacement.SetResult("fresh");
        Assert.Equal("fresh", await retry.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("fresh", await joined.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>A caller already cancelled before admission must never start a provider request.</summary>
    [Fact]
    public async Task GetOrAddAsync_PreCancelled_DoesNotInvokeFactory()
    {
        var cache = new ConcurrentTranslationRequestCache();
        var cancelled = new CancellationToken(canceled: true);
        var calls = 0;

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.GetOrAddAsync("line", _ =>
            {
                calls++;
                return Task.FromResult<string?>("unexpected");
            }, cancelled));

        Assert.Equal(cancelled, error.CancellationToken);
        Assert.Equal(0, calls);
    }

    /// <summary>Both synchronous and asynchronous factory failures release the key for the next request.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetOrAddAsync_FactoryFails_AllowsRetry(bool synchronous)
    {
        var cache = new ConcurrentTranslationRequestCache();
        var failure = new InvalidOperationException("Provider failed");
        var failed = cache.GetOrAddAsync(
            "line", _ => synchronous ? throw failure : Task.FromException<string?>(failure), CancellationToken.None);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => failed));
        Assert.Equal("fresh", await cache.GetOrAddAsync("line", () => Task.FromResult<string?>("fresh")));
    }

    /// <summary>Provider cancellation reaches all active callers and leaves the key available for retry.</summary>
    [Fact]
    public async Task GetOrAddAsync_ProviderCancels_CancelsBothWaitersAndAllowsRetry()
    {
        var cache = new ConcurrentTranslationRequestCache();
        var provider = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = cache.GetOrAddAsync("line", _ => provider.Task, CancellationToken.None);
        var second = cache.GetOrAddAsync("line", () => throw new InvalidOperationException("Duplicate request"));
        var cancelled = new CancellationToken(canceled: true);

        provider.SetCanceled(cancelled);

        foreach (var caller in new[] { first, second })
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => caller.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(cancelled, error.CancellationToken);
            Assert.True(caller.IsCanceled);
        }

        Assert.Equal("fresh", await cache.GetOrAddAsync("line", () => Task.FromResult<string?>("fresh")));
    }

    /// <summary>A completed cache hit bypasses both factory overloads.</summary>
    [Fact]
    public async Task GetOrAddAsync_RememberedResult_SkipsBothFactories()
    {
        var cache = new ConcurrentTranslationRequestCache();
        cache.Remember("line", "saved");

        Assert.Equal("saved", await cache.GetOrAddAsync("line", () => throw new InvalidOperationException()));
        Assert.Equal("saved", await cache.GetOrAddAsync(
            "line", _ => throw new InvalidOperationException(), CancellationToken.None));
    }

    /// <summary>
    ///     Verifies that remembered translations are returned through the stable
    ///     cache lookup path.
    /// </summary>
    [Fact]
    public void Remember_TryGetValue_RoundTripsStoredTranslation()
    {
        var cache = new ConcurrentTranslationRequestCache();

        cache.Remember("line", "translated");

        var found = cache.TryGetValue("line", out var translatedText);

        Assert.True(found);
        Assert.Equal("translated", translatedText);
    }
}
