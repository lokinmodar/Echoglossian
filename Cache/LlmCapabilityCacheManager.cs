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
    private static long generation;
    private static bool isPreloaded;

    /// <summary>
    ///     Gets the current cache generation.
    /// </summary>
    internal static long Generation
    {
        get
        {
            lock (SyncLock)
            {
                return generation;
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
    internal static Task WaitUntilPreloadedAsync(CancellationToken cancellationToken)
    {
        Task completion;
        lock (SyncLock)
        {
            completion = preloadCompletion.Task;
        }

        return completion.WaitAsync(cancellationToken);
    }

    /// <summary>Publishes the committed startup projection for one generation.</summary>
    /// <param name="rules">The detached persisted rule definitions.</param>
    /// <param name="observations">The detached persisted observations.</param>
    /// <param name="expectedGeneration">The generation captured before the read.</param>
    internal static void PublishPreloaded(
        IReadOnlyList<LlmCapabilityRuleDefinition> rules,
        IReadOnlyList<LlmModelCapabilityObservation> observations,
        long expectedGeneration)
    {
        lock (SyncLock)
        {
            if (generation != expectedGeneration)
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
        PublishRules([rule], Generation);
    }

    /// <summary>Publishes committed persisted rules for one cache generation.</summary>
    /// <param name="rules">The committed rule definitions.</param>
    /// <param name="expectedGeneration">The generation captured before persistence.</param>
    internal static void PublishRules(
        IReadOnlyList<LlmCapabilityRuleDefinition> rules,
        long expectedGeneration)
    {
        lock (SyncLock)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            var updatedRules = cachedRules.ToList();
            foreach (var rule in rules)
            {
                updatedRules.RemoveAll(existing =>
                    HasSameLookupIdentity(existing, rule));
                updatedRules.Add(rule);
            }

            cachedRules = Array.AsReadOnly(updatedRules.ToArray());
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
        PublishObservation(observation, Generation);
    }

    /// <summary>Publishes one committed observation for one cache generation.</summary>
    /// <param name="observation">The committed observation.</param>
    /// <param name="expectedGeneration">The generation captured before persistence.</param>
    internal static void PublishObservation(
        LlmModelCapabilityObservation observation,
        long expectedGeneration)
    {
        lock (SyncLock)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            var updatedObservations = cachedObservations
                .Where(existing => !HasSameObservationIdentity(existing, observation))
                .Prepend(CloneObservation(observation))
                .OrderByDescending(static row => row.ObservedAtUtc)
                .Take(128)
                .ToArray();
            cachedObservations = Array.AsReadOnly(updatedObservations);
        }
    }

    /// <summary>
    ///     Clears the runtime capability snapshots.
    /// </summary>
    public static void Clear()
    {
        lock (SyncLock)
        {
            generation++;
            isPreloaded = false;
            preloadCompletion = CreatePreloadCompletion();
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
