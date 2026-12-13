// <copyright file="LlmCapabilityCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Translators.Capabilities;

namespace Echoglossian.Cache;

/// <summary>
///     Maintains DB-free runtime snapshots of persisted LLM capability data.
/// </summary>
public static class LlmCapabilityCacheManager
{
    private static readonly object SyncLock = new();
    private static TaskCompletionSource preloadCompletion = CreatePreloadCompletion();
    private static IReadOnlyList<LlmCapabilityRuleDefinition> cachedRules =
        Array.AsReadOnly(Array.Empty<LlmCapabilityRuleDefinition>());
    private static IReadOnlyList<LlmModelCapabilityObservation> cachedObservations =
        Array.AsReadOnly(Array.Empty<LlmModelCapabilityObservation>());
    private static long revision;
    private static bool isPreloaded;

    /// <summary>
    ///     Gets the revision used to validate startup reads against resets and
    ///     committed writes.
    /// </summary>
    internal static long Revision
    {
        get
        {
            lock (SyncLock)
            {
                return revision;
            }
        }
    }

    /// <summary>Gets whether the committed startup projection is available.</summary>
    internal static bool IsPreloaded
    {
        get
        {
            lock (SyncLock)
            {
                return isPreloaded;
            }
        }
    }

    /// <summary>Waits until the committed startup projection is available.</summary>
    /// <param name="cancellationToken">The token that cancels the wait.</param>
    /// <returns>A task completed when preload publishes.</returns>
    internal static async Task WaitUntilPreloadedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task completion;
            lock (SyncLock)
            {
                if (isPreloaded)
                {
                    return;
                }

                completion = preloadCompletion.Task;
            }

            await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Publishes the startup projection if the read is still current.</summary>
    /// <param name="rules">The detached persisted rule definitions.</param>
    /// <param name="observations">The detached persisted observations.</param>
    /// <param name="expectedRevision">The revision captured before the read.</param>
    internal static void PublishPreloaded(
        IReadOnlyList<LlmCapabilityRuleDefinition> rules,
        IReadOnlyList<LlmModelCapabilityObservation> observations,
        long expectedRevision)
    {
        lock (SyncLock)
        {
            if (isPreloaded || revision != expectedRevision)
            {
                return;
            }

            cachedRules = Array.AsReadOnly(rules.ToArray());
            cachedObservations = Array.AsReadOnly(
                observations.Select(CloneObservation).ToArray());
            isPreloaded = true;
            _ = preloadCompletion.TrySetResult();
        }
    }

    /// <summary>
    ///     Gets the current persisted capability rule definitions without
    ///     querying SQLite.
    /// </summary>
    /// <returns>The cached rule definitions.</returns>
    public static IReadOnlyList<LlmCapabilityRuleDefinition> GetRuleDefinitions()
    {
        lock (SyncLock)
        {
            return cachedRules;
        }
    }

    /// <summary>Gets the committed observation snapshot without querying SQLite.</summary>
    /// <returns>The cached provider-feedback observations.</returns>
    internal static IReadOnlyList<LlmModelCapabilityObservation> GetObservationDefinitions()
    {
        lock (SyncLock)
        {
            return cachedObservations;
        }
    }

    /// <summary>
    ///     Publishes one persisted rule to the DB-free runtime cache.
    /// </summary>
    /// <param name="rule">The persisted rule definition to publish.</param>
    internal static void PublishRule(LlmCapabilityRuleDefinition rule)
    {
        PublishRules([rule]);
    }

    /// <summary>Publishes committed rules in writer order.</summary>
    /// <param name="rules">The committed rule definitions.</param>
    internal static void PublishRules(IReadOnlyList<LlmCapabilityRuleDefinition> rules)
    {
        lock (SyncLock)
        {
            var updatedRules = cachedRules.ToList();
            foreach (var rule in rules)
            {
                updatedRules.RemoveAll(existing =>
                    HasSameLookupIdentity(existing, rule));
                updatedRules.Add(rule);
            }

            cachedRules = Array.AsReadOnly(updatedRules.ToArray());
            revision++;
        }
    }

    /// <summary>
    ///     Publishes one persisted provider-feedback observation to the bounded
    ///     runtime audit snapshot.
    /// </summary>
    /// <param name="observation">The observation to publish.</param>
    internal static void PublishObservation(
        LlmModelCapabilityObservation observation)
    {
        lock (SyncLock)
        {
            var updatedObservations = cachedObservations
                .Where(existing => !HasSameObservationIdentity(existing, observation))
                .Prepend(CloneObservation(observation))
                .OrderByDescending(static row => row.ObservedAtUtc)
                .Take(128)
                .ToArray();
            cachedObservations = Array.AsReadOnly(updatedObservations);
            revision++;
        }
    }

    /// <summary>
    ///     Clears the runtime capability snapshots.
    /// </summary>
    public static void Clear()
    {
        lock (SyncLock)
        {
            revision++;
            // Pending waiters share the signal until a current read succeeds.
            if (isPreloaded)
            {
                preloadCompletion = CreatePreloadCompletion();
            }

            isPreloaded = false;
            cachedRules = Array.AsReadOnly(
                Array.Empty<LlmCapabilityRuleDefinition>());
            cachedObservations = Array.AsReadOnly(
                Array.Empty<LlmModelCapabilityObservation>());
        }
    }

    /// <summary>
    ///     Determines whether two rules address the same persisted lookup
    ///     identity.
    /// </summary>
    /// <param name="left">The first rule to compare.</param>
    /// <param name="right">The second rule to compare.</param>
    /// <returns><see langword="true" /> if both rules share one lookup identity; otherwise, <see langword="false" />.</returns>
    private static bool HasSameLookupIdentity(
        LlmCapabilityRuleDefinition left,
        LlmCapabilityRuleDefinition right)
    {
        return string.Equals(left.Engine, right.Engine, StringComparison.Ordinal) &&
            string.Equals(left.ProviderScope, right.ProviderScope, StringComparison.Ordinal) &&
            string.Equals(left.EndpointScope, right.EndpointScope, StringComparison.Ordinal) &&
            left.MatchType == right.MatchType &&
            string.Equals(left.MatchValue, right.MatchValue, StringComparison.Ordinal) &&
            left.ParameterName == right.ParameterName;
    }

    /// <summary>
    ///     Determines whether two observations represent the same bounded
    ///     provider-feedback event identity.
    /// </summary>
    /// <param name="left">The first observation to compare.</param>
    /// <param name="right">The second observation to compare.</param>
    /// <returns><see langword="true" /> if both observations share one identity; otherwise, <see langword="false" />.</returns>
    private static bool HasSameObservationIdentity(
        LlmModelCapabilityObservation left,
        LlmModelCapabilityObservation right)
    {
        return string.Equals(left.Engine, right.Engine, StringComparison.Ordinal) &&
            string.Equals(left.ProviderScope, right.ProviderScope, StringComparison.Ordinal) &&
            string.Equals(left.EndpointScope, right.EndpointScope, StringComparison.Ordinal) &&
            string.Equals(left.ModelId, right.ModelId, StringComparison.Ordinal) &&
            string.Equals(left.ParameterName, right.ParameterName, StringComparison.Ordinal) &&
            left.StatusCode == right.StatusCode &&
            string.Equals(left.MessageExcerpt, right.MessageExcerpt, StringComparison.Ordinal);
    }

    private static TaskCompletionSource CreatePreloadCompletion()
    {
        return new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static LlmModelCapabilityObservation CloneObservation(
        LlmModelCapabilityObservation value)
    {
        return new LlmModelCapabilityObservation
        {
            Id = value.Id,
            Engine = value.Engine,
            ProviderScope = value.ProviderScope,
            EndpointScope = value.EndpointScope,
            ModelId = value.ModelId,
            ParameterName = value.ParameterName,
            StatusCode = value.StatusCode,
            ProviderErrorCode = value.ProviderErrorCode,
            MessageExcerpt = value.MessageExcerpt,
            ObservedAtUtc = value.ObservedAtUtc,
        };
    }
}
