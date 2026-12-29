// <copyright file="ConcurrentTranslationRequestCache.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Concurrent;

namespace Echoglossian.Translators.Helpers;

/// <summary>
///     Provides a small per-translator cache that keeps accepted translations in
///     memory and coalesces concurrent in-flight requests for the same source
///     key.
/// </summary>
public sealed class ConcurrentTranslationRequestCache : ConcurrentTranslationRequestCache<string?>
{
}

/// <summary>Coalesces equivalent provider requests and retains their complete accepted results.</summary>
/// <typeparam name="T">The provider result, including any jointly translated fields.</typeparam>
public class ConcurrentTranslationRequestCache<T>
{
    // Translation workers join and leave under the same lock so the last
    // waiter detaches its request before a new caller can reuse the key.
    private readonly Dictionary<string, SharedRequest> inFlightTranslations = new();
    private readonly ConcurrentDictionary<string, T> persistedTranslations = new();

    /// <summary>
    ///     Tries to get a completed cached translation for the supplied key.
    /// </summary>
    /// <param name="cacheKey">The normalized translation cache key.</param>
    /// <param name="translatedText">Receives the cached translated text.</param>
    /// <returns>
    ///     <see langword="true" /> when a completed cached translation exists;
    ///     otherwise, <see langword="false" />.
    /// </returns>
    public bool TryGetValue(string cacheKey, out T translatedText)
    {
        return this.persistedTranslations.TryGetValue(cacheKey, out translatedText!);
    }

    /// <summary>
    ///     Stores a completed translated text for the supplied key.
    /// </summary>
    /// <param name="cacheKey">The normalized translation cache key.</param>
    /// <param name="translatedText">The translated text to remember.</param>
    public void Remember(string cacheKey, T translatedText)
    {
        this.persistedTranslations[cacheKey] = translatedText;
    }

    /// <summary>
    ///     Returns a shared in-flight task for the supplied key or creates one
    ///     when no equivalent translation request is currently running.
    /// </summary>
    /// <param name="cacheKey">The normalized translation cache key.</param>
    /// <param name="factory">
    ///     Factory used to create the translation task when no request is
    ///     already in flight for the key.
    /// </param>
    /// <returns>
    ///     The completed translated text for the shared request, or
    ///     <see langword="null" /> when the request produced no translation.
    /// </returns>
    public Task<T> GetOrAddAsync(
        string cacheKey,
        Func<Task<T>> factory)
    {
        return this.GetOrAddAsync(cacheKey, _ => factory(), CancellationToken.None);
    }

    /// <summary>
    ///     Shares a translation while allowing each caller to stop waiting
    ///     independently. Only the last caller can cancel the provider.
    /// </summary>
    /// <param name="cacheKey">The normalized translation cache key.</param>
    /// <param name="factory">Starts the provider with the shared request token.</param>
    /// <param name="cancellationToken">Cancels only this caller's wait.</param>
    /// <returns>The shared translation result.</returns>
    public async Task<T> GetOrAddAsync(
        string cacheKey,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SharedRequest request;
        bool start;
        lock (this.inFlightTranslations)
        {
            if (this.TryGetValue(cacheKey, out var completed))
            {
                return completed;
            }

            if (!this.inFlightTranslations.TryGetValue(cacheKey, out request!))
            {
                request = new SharedRequest();
                this.inFlightTranslations.Add(cacheKey, request);
            }

            start = ++request.Waiters == 1;
        }

        if (start)
        {
            _ = request.RunAsync(factory);
        }

        try
        {
            return await request.Result.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            bool last;
            lock (this.inFlightTranslations)
            {
                last = --request.Waiters == 0;
                if (last)
                {
                    this.inFlightTranslations.Remove(cacheKey);
                }
            }

            if (last)
            {
                _ = request.RetireAsync();
            }
        }
    }

    /// <summary>Owns the provider token and result for a single generation of a key.</summary>
    private sealed class SharedRequest
    {
        private readonly CancellationTokenSource transport = new();
        private readonly TaskCompletionSource<T> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets or sets the number of callers still waiting for this request.</summary>
        internal int Waiters { get; set; }

        /// <summary>Gets the result shared by all current callers.</summary>
        internal Task<T> Result => this.completion.Task;

        /// <summary>Starts the factory outside the cache lock and forwards its outcome to all callers.</summary>
        internal async Task RunAsync(Func<CancellationToken, Task<T>> factory)
        {
            try
            {
                this.completion.SetResult(await factory(this.transport.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException exception)
            {
                this.completion.SetCanceled(exception.CancellationToken);
            }
            catch (Exception exception)
            {
                this.completion.SetException(exception);
            }
        }

        /// <summary>Observes late failures and keeps the token alive until the provider and callbacks finish.</summary>
        internal async Task RetireAsync()
        {
            if (!this.Result.IsCompleted)
            {
                await this.transport.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await ((Task)this.Result).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            this.transport.Dispose();
        }
    }
}
