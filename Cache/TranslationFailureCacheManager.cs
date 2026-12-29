// <copyright file="TranslationFailureCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;

namespace Echoglossian.Cache;

/// <summary>
///     Manages an in-memory cache of exact translation failures so the plugin
///     does not keep re-sending identical known-failing text requests.
/// </summary>
public static class TranslationFailureCacheManager
{
    private static readonly object SyncLock = new();
    private static readonly Dictionary<string, List<TranslationFailure>> Cache =
        new(StringComparer.Ordinal);
    private static readonly Dictionary<string, List<TransientTranslationFailure>> TransientCache =
        new(StringComparer.Ordinal);
    private static TaskCompletionSource preloadCompletion = CreatePreloadCompletion();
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
    /// <returns>A task completed after preload publication.</returns>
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
    /// <param name="rows">The detached persistent failure rows.</param>
    /// <param name="expectedGeneration">The generation captured before the read.</param>
    internal static void PublishPreloaded(
        IReadOnlyList<TranslationFailure> rows,
        long expectedGeneration)
    {
        lock (SyncLock)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            Cache.Clear();
            foreach (var row in rows)
            {
                IndexRecord(Clone(row));
            }

            TransientCache.Clear();
            isPreloaded = true;
            _ = preloadCompletion.TrySetResult();
        }
    }

    /// <summary>
    ///     Updates or inserts one cached translation-failure row.
    /// </summary>
    /// <param name="newRecord">The row to cache.</param>
    public static void Update(TranslationFailure newRecord)
    {
        Update(newRecord, Generation);
    }

    /// <summary>Publishes one committed failure row for one cache generation.</summary>
    /// <param name="newRecord">The committed detached row.</param>
    /// <param name="expectedGeneration">The generation captured before persistence.</param>
    internal static void Update(
        TranslationFailure newRecord,
        long expectedGeneration)
    {
        if (newRecord == null ||
            string.IsNullOrWhiteSpace(newRecord.SourceText) ||
            string.IsNullOrWhiteSpace(newRecord.SourceTextHash))
        {
            return;
        }

        lock (SyncLock)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            var bucket = GetBucket(
                newRecord.SourceTextHash,
                newRecord.SourceLanguage,
                newRecord.TargetLanguage,
                newRecord.TranslationEngine);
            var existing = bucket.FirstOrDefault(row =>
                string.Equals(
                    row.SourceText,
                    newRecord.SourceText,
                    StringComparison.Ordinal));
            if (existing != null)
            {
                bucket.Remove(existing);
            }

            bucket.Add(Clone(newRecord));
        }
    }

    /// <summary>
    ///     Determines whether one exact translation request is already known to
    ///     fail for the given source/target language pair and engine.
    /// </summary>
    /// <param name="sourceText">The exact sanitized source text.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="translationEngine">The translation engine identifier.</param>
    /// <returns>
    ///     <see langword="true" /> when the exact request is already cached as
    ///     a known failure; otherwise <see langword="false" />.
    /// </returns>
    public static bool Contains(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine)
    {
        return Contains(sourceText, sourceLanguage, targetLanguage, translationEngine, null);
    }

    /// <summary>Determines whether an applicable exact failure is cached.</summary>
    public static bool Contains(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        Func<TranslationFailure, bool>? isApplicable)
    {
        return Contains(sourceText, sourceLanguage, targetLanguage, translationEngine, isApplicable, null);
    }

    /// <summary>Scopes temporary errors to the requesting service without changing persistent lookups.</summary>
    internal static bool Contains(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        Func<TranslationFailure, bool>? isApplicable,
        object? transientScope)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return false;
        }

        var hash = TranslationFailureKey.ComputeSourceTextHash(sourceText);
        var lookupKey = TranslationFailureKey.BuildLookupKey(
            hash,
            sourceLanguage,
            targetLanguage,
            translationEngine);
        lock (SyncLock)
        {
            if (Cache.TryGetValue(lookupKey, out var rows) && rows.Any(row =>
                TranslationPersistenceGuard.IsPersistentFailureReason(
                    row.FailureReason) &&
                (isApplicable == null || isApplicable(row)) &&
                string.Equals(
                    row.SourceText,
                    sourceText,
                    StringComparison.Ordinal)))
            {
                return true;
            }

            return ContainsTransientFailure(
                lookupKey,
                sourceText,
                isApplicable,
                translationEngine,
                transientScope);
        }
    }

    /// <summary>
    ///     Determines whether one exact translation request is cached as a
    ///     persistent failure, excluding transient runtime-only failures.
    /// </summary>
    /// <param name="sourceText">The exact sanitized source text.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="translationEngine">The translation engine identifier.</param>
    /// <returns>
    ///     <see langword="true" /> when a persistent exact failure exists;
    ///     otherwise, <see langword="false" />.
    /// </returns>
    public static bool ContainsPersistent(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine)
    {
        return ContainsPersistent(sourceText, sourceLanguage, targetLanguage, translationEngine, null);
    }

    /// <summary>Determines whether an applicable persistent exact failure is cached.</summary>
    public static bool ContainsPersistent(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        Func<TranslationFailure, bool>? isApplicable)
    {
        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return false;
        }

        var hash = TranslationFailureKey.ComputeSourceTextHash(sourceText);
        var lookupKey = TranslationFailureKey.BuildLookupKey(
            hash,
            sourceLanguage,
            targetLanguage,
            translationEngine);
        lock (SyncLock)
        {
            return Cache.TryGetValue(lookupKey, out var rows) &&
                   rows.Any(row =>
                       TranslationPersistenceGuard.IsPersistentFailureReason(
                           row.FailureReason) &&
                       (isApplicable == null || isApplicable(row)) &&
                       string.Equals(
                           row.SourceText,
                           sourceText,
                           StringComparison.Ordinal));
        }
    }

    /// <summary>
    ///     Remembers one exact translation request as a transient runtime
    ///     failure without persisting it to the database.
    /// </summary>
    /// <param name="sourceText">The exact sanitized source text.</param>
    /// <param name="sourceLanguage">The source language code.</param>
    /// <param name="targetLanguage">The target language code.</param>
    /// <param name="translationEngine">The translation engine identifier.</param>
    /// <param name="failureReason">The normalized failure reason.</param>
    /// <param name="ttl">The in-memory lifetime of the transient failure.</param>
    public static void RememberTransientFailure(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        string failureReason,
        TimeSpan ttl)
    {
        RememberTransientFailure(sourceText, sourceLanguage, targetLanguage, translationEngine, failureReason, ttl, null);
    }

    /// <summary>Records a temporary error for one service or a shared pending database entry.</summary>
    internal static void RememberTransientFailure(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        string failureReason,
        TimeSpan ttl,
        object? transientScope)
    {
        if (string.IsNullOrWhiteSpace(sourceText) ||
            string.IsNullOrWhiteSpace(failureReason) ||
            ttl <= TimeSpan.Zero)
        {
            return;
        }

        var hash = TranslationFailureKey.ComputeSourceTextHash(sourceText);
        lock (SyncLock)
        {
            var bucket = GetTransientBucket(
                hash,
                sourceLanguage,
                targetLanguage,
                translationEngine);
            var now = DateTime.UtcNow;
            bucket.RemoveAll(entry => entry.ExpiresAtUtc <= now ||
                (ReferenceEquals(entry.Scope, transientScope) &&
                 string.Equals(entry.SourceText, sourceText, StringComparison.Ordinal)));
            bucket.Add(new TransientTranslationFailure(
                sourceText,
                failureReason,
                now.Add(ttl),
                transientScope));
        }
    }

    /// <summary>
    ///     Clears the in-memory cache.
    /// </summary>
    public static void Clear()
    {
        lock (SyncLock)
        {
            generation++;
            isPreloaded = false;
            preloadCompletion = CreatePreloadCompletion();
            Cache.Clear();
            TransientCache.Clear();
        }

        PluginRuntimeLog.Debug("[TranslationFailureCacheManager] Cleared translation-failure cache.");
    }

    private static void IndexRecord(TranslationFailure record)
    {
        GetBucket(
            record.SourceTextHash ?? string.Empty,
            record.SourceLanguage,
            record.TargetLanguage,
            record.TranslationEngine).Add(record);
    }

    private static List<TranslationFailure> GetBucket(
        string sourceTextHash,
        string? sourceLanguage,
        string? targetLanguage,
        int translationEngine)
    {
        var key = TranslationFailureKey.BuildLookupKey(
            sourceTextHash,
            sourceLanguage,
            targetLanguage,
            translationEngine);
        if (!Cache.TryGetValue(key, out var rows))
        {
            rows = [];
            Cache[key] = rows;
        }

        return rows;
    }

    private static bool ContainsTransientFailure(
        string lookupKey,
        string sourceText,
        Func<TranslationFailure, bool>? isApplicable,
        int translationEngine,
        object? transientScope)
    {
        if (!TransientCache.TryGetValue(lookupKey, out var entries) ||
            entries.Count == 0)
        {
            return false;
        }

        var now = DateTime.UtcNow;
        entries.RemoveAll(entry => entry.ExpiresAtUtc <= now);
        if (entries.Count == 0)
        {
            TransientCache.Remove(lookupKey);
            return false;
        }

        return entries.Any(entry =>
            (entry.Scope == null || ReferenceEquals(entry.Scope, transientScope)) &&
            string.Equals(entry.SourceText, sourceText, StringComparison.Ordinal) &&
            (isApplicable == null || isApplicable(new TranslationFailure
            {
                SourceText = entry.SourceText,
                TranslationEngine = translationEngine,
                FailureReason = entry.FailureReason,
            })));
    }

    private static List<TransientTranslationFailure> GetTransientBucket(
        string sourceTextHash,
        string? sourceLanguage,
        string? targetLanguage,
        int translationEngine)
    {
        var key = TranslationFailureKey.BuildLookupKey(
            sourceTextHash,
            sourceLanguage,
            targetLanguage,
            translationEngine);
        if (!TransientCache.TryGetValue(key, out var rows))
        {
            rows = [];
            TransientCache[key] = rows;
        }

        return rows;
    }

    private static TaskCompletionSource CreatePreloadCompletion()
    {
        return new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TranslationFailure Clone(TranslationFailure value)
    {
        return new TranslationFailure
        {
            Id = value.Id,
            SourceText = value.SourceText,
            SourceTextHash = value.SourceTextHash,
            SourceLanguage = value.SourceLanguage,
            TargetLanguage = value.TargetLanguage,
            TranslationEngine = value.TranslationEngine,
            FailureReason = value.FailureReason,
            FirstSeenOrigin = value.FirstSeenOrigin,
            LastSeenOrigin = value.LastSeenOrigin,
            FailureCount = value.FailureCount,
            CreatedDate = value.CreatedDate,
            UpdatedDate = value.UpdatedDate,
            RowVersion = value.RowVersion?.ToArray(),
        };
    }

    private sealed record TransientTranslationFailure(
        string SourceText,
        string FailureReason,
        DateTime ExpiresAtUtc,
        object? Scope);
}


