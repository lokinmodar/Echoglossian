// <copyright file="LlmCapabilityPersistenceRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;

namespace Echoglossian.Translators.Capabilities;

/// <summary>Owns the process-lifetime coordinated capability writer.</summary>
internal static class LlmCapabilityPersistenceRuntime
{
    private static LlmCapabilityPersistenceWriter? writer;

    /// <summary>
    ///     Gets a value indicating whether provider work may consume the
    ///     committed capability projection.
    /// </summary>
    internal static bool IsPreloadReady =>
        Volatile.Read(ref writer) is null || LlmCapabilityCacheManager.IsPreloaded;

    /// <summary>Registers the process-lifetime writer.</summary>
    /// <param name="value">The writer to register.</param>
    internal static void Register(LlmCapabilityPersistenceWriter value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var previous = Interlocked.CompareExchange(ref writer, value, null);
        if (previous is not null && !ReferenceEquals(previous, value))
        {
            throw new InvalidOperationException(
                "An LLM capability persistence writer is already registered.");
        }
    }

    /// <summary>Unregisters the supplied writer and disables late publication.</summary>
    /// <param name="value">The writer to retire.</param>
    internal static void Unregister(LlmCapabilityPersistenceWriter value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (ReferenceEquals(
                Interlocked.CompareExchange(ref writer, null, value),
                value))
        {
            value.DisablePublication();
        }
    }

    /// <summary>Schedules one provider-feedback observation.</summary>
    /// <param name="observation">The observation snapshot.</param>
    /// <param name="completion">The terminal persistence completion.</param>
    /// <returns>The bounded admission outcome.</returns>
    internal static PersistenceAdmissionStatus TryRecordObservation(
        LlmModelCapabilityObservation observation,
        out Task<PersistenceWriteResult> completion)
    {
        var current = Volatile.Read(ref writer);
        if (current is null)
        {
            completion = RejectedWrite();
            return PersistenceAdmissionStatus.RejectedShutdown;
        }

        return current.TryRecordObservation(observation, out completion);
    }

    /// <summary>Persists one rule batch through the registered writer.</summary>
    /// <param name="rules">The rule snapshots.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns>The terminal persistence result.</returns>
    internal static Task<PersistenceWriteResult> PersistRulesAsync(
        IReadOnlyList<LlmModelCapabilityRule> rules,
        CancellationToken cancellationToken = default)
    {
        var current = Volatile.Read(ref writer);
        return current is null
            ? RejectedWrite()
            : current.PersistRulesAsync(rules, cancellationToken);
    }

    /// <summary>
    ///     Waits for the registered writer's committed startup projection.
    /// </summary>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>
    ///     A task completed immediately when no plugin runtime is registered,
    ///     or after the registered writer publishes preload data.
    /// </returns>
    internal static Task WaitUntilPreloadedAsync(
        CancellationToken cancellationToken)
    {
        var current = Volatile.Read(ref writer);
        return current is null
            ? Task.CompletedTask
            : current.WaitUntilPreloadedAsync(cancellationToken);
    }

    private static Task<PersistenceWriteResult> RejectedWrite()
    {
        return Task.FromResult(new PersistenceWriteResult(
            PersistenceCompletionStatus.Rejected,
            0,
            null));
    }
}
