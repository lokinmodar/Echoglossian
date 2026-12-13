// <copyright file="TranslationFailurePersistenceRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;

namespace Echoglossian.DBHelpers;

/// <summary>Owns the process-lifetime coordinator-backed failure writer.</summary>
internal static class TranslationFailurePersistenceRuntime
{
    private static TranslationFailurePersistenceWriter? writer;

    /// <summary>
    ///     Gets a value indicating whether provider work may consume the
    ///     committed persistent-failure projection.
    /// </summary>
    internal static bool IsPreloadReady =>
        Volatile.Read(ref writer) is null || TranslationFailureCacheManager.IsPreloaded;

    internal static void Register(TranslationFailurePersistenceWriter registeredWriter)
    {
        ArgumentNullException.ThrowIfNull(registeredWriter);
        var previous = Interlocked.CompareExchange(
            ref writer,
            registeredWriter,
            null);
        if (previous is not null && !ReferenceEquals(previous, registeredWriter))
        {
            throw new InvalidOperationException(
                "A translation failure persistence writer is already registered.");
        }
    }

    internal static void Unregister(TranslationFailurePersistenceWriter registeredWriter)
    {
        ArgumentNullException.ThrowIfNull(registeredWriter);
        if (ReferenceEquals(
                Interlocked.CompareExchange(ref writer, null, registeredWriter),
                registeredWriter))
        {
            registeredWriter.DisablePublication();
        }
    }

    internal static void RecordFailure(string sourceText, string sourceLanguage, string targetLanguage, int engine, string reason, string? origin)
    {
        if (!TranslationPersistenceGuard.IsPersistentFailureReason(reason) || string.IsNullOrWhiteSpace(sourceText))
        {
            return;
        }

        var current = Volatile.Read(ref writer);
        if (current is null)
        {
            return;
        }

        _ = current.TryPersist(
            sourceText,
            sourceLanguage,
            targetLanguage,
            engine,
            reason,
            origin,
            out _);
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
}
