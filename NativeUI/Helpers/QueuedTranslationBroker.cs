// <copyright file="QueuedTranslationBroker.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Concurrent;
using System.Threading;
using Echoglossian.Translators;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Describes the atomic result of attempting broker admission.</summary>
internal enum QueuedTranslationAdmission
{
    /// <summary>The request was accepted.</summary>
    Accepted,
    /// <summary>A previous terminal failure is still cooling down.</summary>
    FailureCooldown,
    /// <summary>The exact identity already has an active request.</summary>
    AlreadyInFlight,
    /// <summary>The caller subscribed to an existing active request.</summary>
    JoinedInFlight,
    /// <summary>The broker has started shutdown.</summary>
    RejectedShutdown,
}

/// <summary>
///     Keeps a shared in-memory translation cache and drains translation
///     requests through a single paced background pump so dense UI refreshes do
///     not spam the translator or create request bursts.
/// </summary>
public sealed class QueuedTranslationBroker : IDisposable, IAsyncDisposable
{
    private sealed record QueuedTranslationRequest(
        string Key,
        Func<Task<string>> Resolver,
        QueuedTranslationRequestState State,
        string? SurfaceIdentity,
        int RateLimitAttempt);

    private sealed record QueuedTranslationSubscriber(
        Action<string>? OnResolved,
        Action<bool>? OnTerminalFailure);

    private sealed class QueuedTranslationRequestState
    {
        /// <summary>Initializes the subscribers and optional lifetime promotion callback.</summary>
        /// <param name="subscriber">The admitting subscriber.</param>
        /// <param name="tryRetain">Attempts to promote the resolver lifetime for a later subscriber.</param>
        internal QueuedTranslationRequestState(
            QueuedTranslationSubscriber subscriber,
            Func<bool>? tryRetain)
        {
            this.Subscribers.Add(subscriber);
            this.TryRetain = tryRetain;
        }

        /// <summary>Gets all callers awaiting this exact resolver generation.</summary>
        internal List<QueuedTranslationSubscriber> Subscribers { get; } = [];

        /// <summary>Gets the atomic resolver-lifetime promotion callback.</summary>
        internal Func<bool>? TryRetain { get; }
    }

    private readonly ConcurrentDictionary<string, string> translationCache = new();
    private readonly Dictionary<string, QueuedTranslationRequestState> translationInFlight = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> failedTranslations = new();
    private readonly ConcurrentQueue<QueuedTranslationRequest> pendingRequests = new();
    private readonly SemaphoreSlim pendingRequestsSignal = new(0);
    private readonly CancellationTokenSource shutdownTokenSource = new();
    private readonly object pacingLock = new();
    private readonly object lifecycleGate = new();
    private readonly CancellationToken shutdownToken;
    private readonly Action<string>? errorLog;
    private readonly TimeSpan failureRetryCooldown;
    private readonly TimeSpan minimumRequestSpacing;
    private readonly int maxRateLimitRetries;
    private readonly TimeSpan rateLimitCooldown;
    private readonly TimeSpan requestTimeout;
    private readonly Action<string>? warningLog;
    private DateTime nextAvailableRequestUtc = DateTime.MinValue;
    private int pumpStarted;
    private Task? pumpTask;
    private Task? shutdownTask;
    private int shutdownRequested;

    /// <summary>
    ///     Initializes a new instance of the <see cref="QueuedTranslationBroker" />
    ///     class using a conservative policy for the active translation engine.
    /// </summary>
    /// <param name="engine">The configured translation engine.</param>
    /// <param name="warningLog">Optional warning logger.</param>
    /// <param name="errorLog">Optional error logger.</param>
    public QueuedTranslationBroker(
        Echoglossian.TransEngines engine,
        Action<string>? warningLog = null,
        Action<string>? errorLog = null)
        : this(
            ResolveMinimumRequestSpacing(engine),
            TimeSpan.FromSeconds(30),
            ResolveRequestTimeout(engine),
            ResolveRateLimitCooldown(engine),
            maxRateLimitRetries: 2,
            warningLog,
            errorLog)
    {
    }

    /// <summary>
    ///     Initializes a new instance of the <see cref="QueuedTranslationBroker" />
    ///     class with explicit timing parameters for tests and narrow tuning.
    /// </summary>
    /// <param name="minimumRequestSpacing">The minimum gap between request starts.</param>
    /// <param name="failureRetryCooldown">The cooldown applied after a failed request for one key.</param>
    /// <param name="requestTimeout">The timeout applied to one resolver execution.</param>
    /// <param name="rateLimitCooldown">The global cooldown applied after rate-limit signals.</param>
    /// <param name="maxRateLimitRetries">The number of broker-level retries after rate-limit signals.</param>
    /// <param name="warningLog">Optional warning logger.</param>
    /// <param name="errorLog">Optional error logger.</param>
    internal QueuedTranslationBroker(
        TimeSpan minimumRequestSpacing,
        TimeSpan failureRetryCooldown,
        TimeSpan requestTimeout,
        TimeSpan rateLimitCooldown,
        int maxRateLimitRetries,
        Action<string>? warningLog = null,
        Action<string>? errorLog = null)
    {
        this.shutdownToken = this.shutdownTokenSource.Token;
        this.minimumRequestSpacing = minimumRequestSpacing;
        this.failureRetryCooldown = failureRetryCooldown;
        this.requestTimeout = requestTimeout;
        this.rateLimitCooldown = rateLimitCooldown;
        this.maxRateLimitRetries = Math.Max(0, maxRateLimitRetries);
        this.warningLog = warningLog;
        this.errorLog = errorLog;
    }

    /// <summary>Gets cancellation owned by the broker lifetime.</summary>
    internal CancellationToken ShutdownToken => this.shutdownToken;

    /// <summary>Gets the number of subscribers attached to active requests.</summary>
    internal int InFlightSubscriberCount
    {
        get
        {
            lock (this.lifecycleGate)
            {
                return this.translationInFlight.Values.Sum(state => state.Subscribers.Count);
            }
        }
    }

    /// <summary>Gets the number of admitted requests waiting for the broker pump.</summary>
    internal int PendingRequestCount => this.pendingRequests.Count;

    /// <summary>
    ///     Returns a cached translation if we already resolved it.
    /// </summary>
    public bool TryGetCached(string key, out string translatedText)
    {
        return this.translationCache.TryGetValue(key, out translatedText!);
    }

  /// <summary>
  ///     Queues a translation request if one is not already in flight for the key.
  /// </summary>
    public bool Queue(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved = null)
    {
        return this.Queue(
            key,
            resolver,
            onResolved,
            surfaceIdentity: null);
    }

    /// <summary>
    ///     Queues a translation request if one is not already in flight for the
    ///     key and associates one optional surface identifier with broker
    ///     diagnostics.
    /// </summary>
    /// <param name="key">The stable translation cache key.</param>
    /// <param name="resolver">The translation resolver to execute.</param>
    /// <param name="surfaceIdentity">
    ///     Optional surface identifier used in diagnostics so failures can be
    ///     traced back to the owning runtime.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when the request was queued; otherwise,
    ///     <see langword="false" />.
    /// </returns>
    public bool Queue(
        string key,
        Func<Task<string>> resolver,
        string? surfaceIdentity)
    {
        return this.Queue(
            key,
            resolver,
            onResolved: null,
            surfaceIdentity);
    }

    /// <summary>
    ///     Queues a translation request if one is not already in flight for the
    ///     key and associates one optional surface identifier with broker
    ///     diagnostics.
    /// </summary>
    /// <param name="key">The stable translation cache key.</param>
    /// <param name="resolver">The translation resolver to execute.</param>
    /// <param name="onResolved">Optional callback invoked after caching.</param>
    /// <param name="surfaceIdentity">
    ///     Optional surface identifier used in diagnostics so failures can be
    ///     traced back to the owning runtime.
    /// </param>
    public bool Queue(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved,
        string? surfaceIdentity)
    {
        return this.Queue(key, resolver, onResolved, surfaceIdentity, onTerminalFailure: null);
    }

    /// <summary>Queues work with an optional notification after the broker exhausts its retry policy.</summary>
    /// <param name="key">The stable translation identity.</param>
    /// <param name="resolver">The translation resolver.</param>
    /// <param name="onResolved">The success callback invoked after caching.</param>
    /// <param name="surfaceIdentity">The diagnostic surface identity.</param>
    /// <param name="onTerminalFailure">Receives true for broker shutdown cancellation, or false for terminal provider failure.</param>
    /// <returns>Whether the request was admitted.</returns>
    public bool Queue(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved,
        string? surfaceIdentity,
        Action<bool>? onTerminalFailure)
    {
        return this.TryQueue(key, resolver, onResolved, surfaceIdentity, onTerminalFailure) == QueuedTranslationAdmission.Accepted;
    }

    /// <summary>Admits a request atomically while preserving the reason for rejection.</summary>
    /// <param name="key">The stable request identity.</param>
    /// <param name="resolver">The provider resolver.</param>
    /// <param name="onResolved">The successful cached-result callback.</param>
    /// <param name="surfaceIdentity">The diagnostic surface identity.</param>
    /// <param name="onTerminalFailure">The terminal failure or shutdown callback.</param>
    /// <returns>The admission decision made under the lifecycle gate.</returns>
    internal QueuedTranslationAdmission TryQueue(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved,
        string? surfaceIdentity,
        Action<bool>? onTerminalFailure)
    {
        return this.TryQueueCore(
            key,
            resolver,
            onResolved,
            surfaceIdentity,
            onTerminalFailure,
            joinExisting: false,
            retainExisting: false,
            tryRetainOnJoin: null);
    }

    /// <summary>Admits a request or subscribes to the matching active request.</summary>
    /// <param name="key">The stable request identity.</param>
    /// <param name="resolver">The provider resolver used only for a new request.</param>
    /// <param name="onResolved">The successful cached-result callback.</param>
    /// <param name="surfaceIdentity">The diagnostic surface identity.</param>
    /// <param name="onTerminalFailure">The terminal failure or shutdown callback.</param>
    /// <param name="retainExisting">Whether this subscriber keeps the active resolver alive.</param>
    /// <param name="tryRetainOnJoin">Atomically promotes a newly admitted resolver for a retaining subscriber.</param>
    /// <returns>The admission or subscription decision made under the lifecycle gate.</returns>
    internal QueuedTranslationAdmission TryQueueOrJoin(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved,
        string? surfaceIdentity,
        Action<bool>? onTerminalFailure,
        bool retainExisting,
        Func<bool> tryRetainOnJoin)
    {
        return this.TryQueueCore(
            key,
            resolver,
            onResolved,
            surfaceIdentity,
            onTerminalFailure,
            joinExisting: true,
            retainExisting,
            tryRetainOnJoin);
    }

    /// <summary>Admits, rejects, or joins one request under the broker lifecycle gate.</summary>
    /// <param name="key">The stable request identity.</param>
    /// <param name="resolver">The provider resolver used only for a new request.</param>
    /// <param name="onResolved">The successful cached-result callback.</param>
    /// <param name="surfaceIdentity">The diagnostic surface identity.</param>
    /// <param name="onTerminalFailure">The terminal failure or shutdown callback.</param>
    /// <param name="joinExisting">Whether to subscribe when the identity is already active.</param>
    /// <param name="retainExisting">Whether this subscriber keeps the active resolver alive.</param>
    /// <param name="tryRetainOnJoin">Atomically promotes a newly admitted resolver for a retaining subscriber.</param>
    /// <returns>The admission decision.</returns>
    private QueuedTranslationAdmission TryQueueCore(
        string key,
        Func<Task<string>> resolver,
        Action<string>? onResolved,
        string? surfaceIdentity,
        Action<bool>? onTerminalFailure,
        bool joinExisting,
        bool retainExisting,
        Func<bool>? tryRetainOnJoin)
    {
        lock (this.lifecycleGate)
        {
            if (Volatile.Read(ref this.shutdownRequested) != 0)
            {
                return QueuedTranslationAdmission.RejectedShutdown;
            }

            if (this.failedTranslations.TryGetValue(key, out var lastFailureUtc) &&
                DateTime.UtcNow - lastFailureUtc < this.failureRetryCooldown)
            {
                return QueuedTranslationAdmission.FailureCooldown;
            }

            if (this.translationInFlight.TryGetValue(key, out var existing))
            {
                if (!joinExisting)
                {
                    return QueuedTranslationAdmission.AlreadyInFlight;
                }

                var retained = !retainExisting || existing.TryRetain is null || existing.TryRetain();
                if (retained)
                {
                    existing.Subscribers.Add(new QueuedTranslationSubscriber(onResolved, onTerminalFailure));
                    return QueuedTranslationAdmission.JoinedInFlight;
                }

                // Cancellation won the promotion race. Replace only the active
                // registry entry; the cancelled request retains its subscribers
                // and will finish independently before this successor is pumped.
                this.translationInFlight.Remove(key);
            }

            var state = new QueuedTranslationRequestState(
                new QueuedTranslationSubscriber(onResolved, onTerminalFailure),
                tryRetainOnJoin);
            this.translationInFlight[key] = state;

            this.pendingRequests.Enqueue(
                new QueuedTranslationRequest(
                    key,
                    resolver,
                    state,
                    surfaceIdentity,
                    RateLimitAttempt: 0));
            this.pendingRequestsSignal.Release();
            this.StartPump();

            return QueuedTranslationAdmission.Accepted;
        }
    }

    /// <summary>
    ///     Starts the shared background pump once for the lifetime of the broker.
    /// </summary>
    private void StartPump()
    {
        if (Interlocked.CompareExchange(ref this.pumpStarted, 1, 0) != 0)
        {
            return;
        }

        this.pumpTask = Task.Run(this.ProcessQueueAsync);
    }

    /// <summary>
    ///     Processes queued translations sequentially with a small pacing gap.
    /// </summary>
    private async Task ProcessQueueAsync()
    {
        try
        {
            while (!this.shutdownToken.IsCancellationRequested)
            {
                await this.pendingRequestsSignal.WaitAsync(
                    this.shutdownToken).ConfigureAwait(false);

                while (!this.shutdownToken.IsCancellationRequested && this.pendingRequests.TryDequeue(out var request))
                {
                    try
                    {
                        await this.DelayForNextRequestSlotAsync(
                            this.shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        this.NotifyTerminalFailure(
                            this.CompleteRequest(request),
                            cancelled: true);
                        throw;
                    }

                    await this.ProcessRequestAsync(request)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            while (this.pendingRequests.TryDequeue(out var pending))
            {
                this.NotifyTerminalFailure(
                    this.CompleteRequest(pending),
                    cancelled: true);
            }

            Interlocked.Exchange(ref this.pumpStarted, 0);
        }
    }

    /// <summary>
    ///     Ensures translation requests start at a controlled pace.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for shutdown.</param>
    private async Task DelayForNextRequestSlotAsync(
        CancellationToken cancellationToken)
    {
        var delay = TimeSpan.Zero;
        lock (this.pacingLock)
        {
            var nowUtc = DateTime.UtcNow;
            if (nowUtc < this.nextAvailableRequestUtc)
            {
                delay = this.nextAvailableRequestUtc - nowUtc;
            }

            this.nextAvailableRequestUtc =
                (nowUtc > this.nextAvailableRequestUtc
                    ? nowUtc
                    : this.nextAvailableRequestUtc) + this.minimumRequestSpacing;
        }

        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Resolves a single queued translation request.
    /// </summary>
    /// <param name="request">The queued translation request.</param>
    private async Task ProcessRequestAsync(QueuedTranslationRequest request)
    {
        var requeued = false;
        var resolved = false;
        var cancelled = false;
        string? resolvedText = null;
        try
        {
            using var retryScope = TranslationBrokerRateLimitRetryContext.Enter(
                request.RateLimitAttempt);
            var translatedText = await request.Resolver().WaitAsync(
                this.requestTimeout,
                this.shutdownToken).ConfigureAwait(false);
            if (LooksLikeRateLimitPayload(translatedText))
            {
                requeued = this.TryRequeueAfterRateLimit(
                    request,
                    translatedText);
                if (requeued)
                {
                    return;
                }

                this.failedTranslations[request.Key] = DateTime.UtcNow;
                return;
            }

            if (LooksLikeFailurePayload(translatedText))
            {
                this.failedTranslations[request.Key] = DateTime.UtcNow;
                return;
            }

            if (!string.IsNullOrWhiteSpace(translatedText))
            {
                this.translationCache[request.Key] = translatedText;
                this.failedTranslations.TryRemove(request.Key, out _);
                resolved = true;
                resolvedText = translatedText;
                return;
            }

            this.failedTranslations[request.Key] = DateTime.UtcNow;
        }
        catch (TimeoutException)
        {
            this.warningLog?.Invoke(
                $"[QueuedTranslationBroker] Translation timed out after {this.requestTimeout.TotalSeconds:F0}s for '{request.Key}'{FormatSurfaceIdentitySuffix(request.SurfaceIdentity)}.");
            this.failedTranslations[request.Key] = DateTime.UtcNow;
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex) when (LooksLikeRateLimitException(ex))
        {
            requeued = this.TryRequeueAfterRateLimit(request, ex.Message);
            if (!requeued)
            {
                this.failedTranslations[request.Key] = DateTime.UtcNow;
            }
        }
        catch (TranslationFieldRejectedException exception)
        {
            if (exception.FailureReason != global::Echoglossian.Translators.TranslationService.KnownFailureCacheReason)
            {
                this.warningLog?.Invoke(
                    $"[QueuedTranslationBroker] Translation field '{exception.FieldName}' was rejected: {exception.FailureReason}{FormatSurfaceIdentitySuffix(request.SurfaceIdentity)}.");
            }

            this.failedTranslations[request.Key] = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            this.errorLog?.Invoke(
                $"[QueuedTranslationBroker] Error resolving '{request.Key}'{FormatSurfaceIdentitySuffix(request.SurfaceIdentity)}: {ex}");
            this.failedTranslations[request.Key] = DateTime.UtcNow;
        }
        finally
        {
            if (!requeued)
            {
                var subscribers = this.CompleteRequest(request);
                if (resolved)
                {
                    this.NotifyResolved(subscribers, resolvedText!);
                }
                else
                {
                    this.NotifyTerminalFailure(
                        subscribers,
                        cancelled || Volatile.Read(ref this.shutdownRequested) != 0);
                }
            }
        }
    }

    /// <summary>Atomically completes one active request and captures its subscribers.</summary>
    /// <param name="request">The exact resolver generation completing.</param>
    /// <returns>The subscribers detached from the completed request.</returns>
    private IReadOnlyList<QueuedTranslationSubscriber> CompleteRequest(
        QueuedTranslationRequest request)
    {
        lock (this.lifecycleGate)
        {
            if (this.translationInFlight.TryGetValue(request.Key, out var active) &&
                ReferenceEquals(active, request.State))
            {
                this.translationInFlight.Remove(request.Key);
            }

            return request.State.Subscribers;
        }
    }

    /// <summary>Reports one success without allowing a subscriber to stop the broker pump.</summary>
    /// <param name="subscribers">The subscribers detached from the completed request.</param>
    /// <param name="translatedText">The resolved translation.</param>
    private void NotifyResolved(
        IReadOnlyList<QueuedTranslationSubscriber> subscribers,
        string translatedText)
    {
        foreach (var subscriber in subscribers)
        {
            try
            {
                subscriber.OnResolved?.Invoke(translatedText);
            }
            catch (Exception exception)
            {
                this.errorLog?.Invoke($"[QueuedTranslationBroker] Success callback failed: {exception.Message}");
            }
        }
    }

    /// <summary>Reports one terminal failure without allowing a subscriber to stop the broker pump.</summary>
    /// <param name="subscribers">The subscribers detached from the failed request.</param>
    /// <param name="cancelled">Whether broker shutdown cancelled the request.</param>
    private void NotifyTerminalFailure(
        IReadOnlyList<QueuedTranslationSubscriber> subscribers,
        bool cancelled)
    {
        foreach (var subscriber in subscribers)
        {
            try
            {
                subscriber.OnTerminalFailure?.Invoke(cancelled);
            }
            catch (Exception exception)
            {
                this.errorLog?.Invoke($"[QueuedTranslationBroker] Terminal callback failed: {exception.Message}");
            }
        }
    }

    /// <summary>
    ///     Applies a global cooldown and optionally requeues the request after a
    ///     detected rate-limit signal.
    /// </summary>
    /// <param name="request">The active request.</param>
    /// <param name="details">The failure details used for diagnostics.</param>
    /// <returns>
    ///     <see langword="true" /> when the request was requeued for another
    ///     attempt; otherwise, <see langword="false" />.
    /// </returns>
    private bool TryRequeueAfterRateLimit(
        QueuedTranslationRequest request,
        string details)
    {
        lock (this.lifecycleGate)
        {
            if (Volatile.Read(ref this.shutdownRequested) != 0)
            {
                return false;
            }

            this.ExtendGlobalCooldown(this.rateLimitCooldown);

            if (request.RateLimitAttempt >= this.maxRateLimitRetries)
            {
                this.warningLog?.Invoke(
                    $"[QueuedTranslationBroker] Rate limit persisted for '{request.Key}' after {request.RateLimitAttempt + 1} attempts. " +
                    $"Cooling queue for {this.rateLimitCooldown.TotalSeconds:F0}s{FormatSurfaceIdentitySuffix(request.SurfaceIdentity)}. Details: {FormatDiagnosticPreview(details)}");
                return false;
            }

            this.warningLog?.Invoke(
                $"[QueuedTranslationBroker] Rate limit detected for '{request.Key}'. " +
                $"Cooling queue for {this.rateLimitCooldown.TotalSeconds:F0}s before retry {request.RateLimitAttempt + 2}. " +
                $"Details{FormatSurfaceIdentityLabel(request.SurfaceIdentity)}: {FormatDiagnosticPreview(details)}");

            this.pendingRequests.Enqueue(
                request with
                {
                    RateLimitAttempt = request.RateLimitAttempt + 1,
                });
            this.pendingRequestsSignal.Release();
            return true;
        }
    }

    /// <summary>
    ///     Extends the next allowed request slot by a global cooldown window.
    /// </summary>
    /// <param name="cooldown">The cooldown to apply.</param>
    private void ExtendGlobalCooldown(TimeSpan cooldown)
    {
        lock (this.pacingLock)
        {
            var cooldownUntilUtc = DateTime.UtcNow + cooldown;
            if (cooldownUntilUtc > this.nextAvailableRequestUtc)
            {
                this.nextAvailableRequestUtc = cooldownUntilUtc;
            }
        }
    }

    /// <summary>
    ///     Determines whether a resolver payload represents one of the
    ///     translator error strings that should not be cached as a translation.
    /// </summary>
    /// <param name="translatedText">The resolver payload.</param>
    /// <returns>
    ///     <see langword="true" /> when the payload looks like a translator
    ///     failure string; otherwise, <see langword="false" />.
    /// </returns>
    private static bool LooksLikeFailurePayload(string? translatedText)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
        {
            return false;
        }

        var trimmed = translatedText.Trim();
        if (!trimmed.StartsWith("[", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return trimmed.Contains(
                   Resources.TranslationError,
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "translation error",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "http error",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "json error",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "request failed with status code",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "returned an empty",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "unavailable",
                   StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains(
                   "please check your api key",
                   StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Determines whether a payload is specifically signaling
    ///     server-side throttling or quota pressure.
    /// </summary>
    /// <param name="translatedText">The resolver payload.</param>
    /// <returns>
    ///     <see langword="true" /> when the payload looks like a rate-limit
    ///     response; otherwise, <see langword="false" />.
    /// </returns>
    private static bool LooksLikeRateLimitPayload(string? translatedText)
    {
        return LooksLikeFailurePayload(translatedText) &&
               ContainsRateLimitToken(translatedText);
    }

    /// <summary>
    ///     Determines whether an exception likely represents server-side
    ///     throttling or quota pressure.
    /// </summary>
    /// <param name="exception">The thrown exception.</param>
    /// <returns>
    ///     <see langword="true" /> when the exception looks like a rate-limit
    ///     signal; otherwise, <see langword="false" />.
    /// </returns>
    private static bool LooksLikeRateLimitException(Exception exception)
    {
        return ContainsRateLimitToken(exception.ToString());
    }

    /// <summary>
    ///     Determines whether the supplied diagnostic text contains one of the
    ///     common 429 or rate-limit markers.
    /// </summary>
    /// <param name="diagnosticText">The diagnostic text to inspect.</param>
    /// <returns>
    ///     <see langword="true" /> when the text contains a rate-limit marker;
    ///     otherwise, <see langword="false" />.
    /// </returns>
    private static bool ContainsRateLimitToken(string? diagnosticText)
    {
        if (string.IsNullOrWhiteSpace(diagnosticText))
        {
            return false;
        }

        return diagnosticText.Contains(
                   "429",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "too many requests",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "toomanyrequests",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "rate limit",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "retry-after",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "quota",
                   StringComparison.OrdinalIgnoreCase) ||
               diagnosticText.Contains(
                   "resource exhausted",
                   StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Returns a short single-line diagnostic preview.
    /// </summary>
    /// <param name="details">The details to format.</param>
    /// <returns>The preview text.</returns>
    private static string FormatDiagnosticPreview(string details)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return "<empty>";
        }

        var preview = details.ReplaceLineEndings(" ").Trim();
        const int maxLength = 180;
        if (preview.Length <= maxLength)
        {
            return preview;
        }

        return preview[..maxLength] + "...";
    }

    /// <summary>
    ///     Formats one optional surface suffix for broker diagnostics.
    /// </summary>
    /// <param name="surfaceIdentity">The surface identifier to append.</param>
    /// <returns>The formatted surface suffix or an empty string.</returns>
    private static string FormatSurfaceIdentitySuffix(string? surfaceIdentity)
    {
        return string.IsNullOrWhiteSpace(surfaceIdentity)
            ? string.Empty
            : $" on '{surfaceIdentity}'";
    }

    /// <summary>
    ///     Formats one optional surface label for free-form diagnostic text.
    /// </summary>
    /// <param name="surfaceIdentity">The surface identifier to append.</param>
    /// <returns>The formatted label or an empty string.</returns>
    private static string FormatSurfaceIdentityLabel(string? surfaceIdentity)
    {
        return string.IsNullOrWhiteSpace(surfaceIdentity)
            ? string.Empty
            : $" for '{surfaceIdentity}'";
    }

    /// <summary>
    ///     Returns the conservative inter-request spacing for the configured
    ///     engine family.
    /// </summary>
    /// <param name="engine">The active translation engine.</param>
    /// <returns>The minimum spacing between queued request starts.</returns>
    private static TimeSpan ResolveMinimumRequestSpacing(
        Echoglossian.TransEngines engine)
    {
        return engine switch
        {
            Echoglossian.TransEngines.ChatGPT or
                Echoglossian.TransEngines.DeepSeek or
                Echoglossian.TransEngines.Gemini or
                Echoglossian.TransEngines.OpenRouter =>
                TimeSpan.FromSeconds(1.5),
            Echoglossian.TransEngines.Ollama or
                Echoglossian.TransEngines.LmStudio =>
                TimeSpan.FromMilliseconds(250),
            Echoglossian.TransEngines.Google or
                Echoglossian.TransEngines.GTranslate or
                Echoglossian.TransEngines.YandexPublic or
                Echoglossian.TransEngines.LibreTranslate =>
                TimeSpan.FromSeconds(1),
            _ => TimeSpan.FromMilliseconds(750),
        };
    }

    /// <summary>
    ///     Returns the timeout to apply to one resolver execution.
    /// </summary>
    /// <param name="engine">The active translation engine.</param>
    /// <returns>The timeout for one queued request.</returns>
    private static TimeSpan ResolveRequestTimeout(
        Echoglossian.TransEngines engine)
    {
        return engine switch
        {
            Echoglossian.TransEngines.ChatGPT or
                Echoglossian.TransEngines.DeepSeek or
                Echoglossian.TransEngines.Gemini or
                Echoglossian.TransEngines.OpenRouter =>
                TimeSpan.FromSeconds(90),
            Echoglossian.TransEngines.Ollama or
                Echoglossian.TransEngines.LmStudio =>
                TimeSpan.FromMinutes(2),
            _ => TimeSpan.FromSeconds(45),
        };
    }

    /// <summary>
    ///     Returns the global queue cooldown applied after rate-limit signals.
    /// </summary>
    /// <param name="engine">The active translation engine.</param>
    /// <returns>The cooldown window for the shared queue.</returns>
    private static TimeSpan ResolveRateLimitCooldown(
        Echoglossian.TransEngines engine)
    {
        return engine switch
        {
            Echoglossian.TransEngines.Ollama or
                Echoglossian.TransEngines.LmStudio =>
                TimeSpan.FromSeconds(5),
            _ => TimeSpan.FromSeconds(20),
        };
    }

    /// <summary>
    ///     Releases broker resources and stops the background pump.
    /// </summary>
    public void Dispose()
    {
        _ = this.BeginShutdown();
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => new(this.BeginShutdown());

    /// <summary>Rejects new requests while leaving the worker available for ordered teardown.</summary>
    internal void StopAccepting()
    {
        lock (this.lifecycleGate)
        {
            Volatile.Write(ref this.shutdownRequested, 1);
        }
    }

    /// <summary>Closes admission before cancelling the worker outside the lifecycle lock.</summary>
    /// <returns>The shared completion for cancellation and pump shutdown.</returns>
    private Task BeginShutdown()
    {
        TaskCompletionSource completion;
        Task worker;
        lock (this.lifecycleGate)
        {
            if (this.shutdownTask is not null)
            {
                return this.shutdownTask;
            }

            Volatile.Write(ref this.shutdownRequested, 1);
            worker = this.pumpTask ?? Task.CompletedTask;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            this.shutdownTask = completion.Task;
        }

        _ = this.CompleteShutdownAsync(worker, completion);
        return completion.Task;
    }

    /// <summary>Retires broker resources only after cancellation callbacks and the worker finish.</summary>
    /// <param name="worker">The last admitted pump task.</param>
    /// <param name="completion">The completion shared by every caller.</param>
    /// <returns>A task completed after reporting the shutdown outcome.</returns>
    private async Task CompleteShutdownAsync(Task worker, TaskCompletionSource completion)
    {
        try
        {
            try
            {
                await Task.WhenAll(this.shutdownTokenSource.CancelAsync(), worker)
                    .ConfigureAwait(false);
            }
            finally
            {
                this.pendingRequestsSignal.Dispose();
                this.shutdownTokenSource.Dispose();
            }

            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
            _ = completion.Task.Exception;
            this.errorLog?.Invoke($"[QueuedTranslationBroker] Shutdown failed: {exception}");
        }
    }
}
