// <copyright file="StringArrayDataCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;

namespace Echoglossian.Cache;

/// <summary>
///     Manages the committed in-memory projection of canonical
///     <see cref="StringArrayDatas" /> rows.
/// </summary>
public static class StringArrayDataCacheManager
{
    private static readonly Dictionary<string, List<StringArrayDatas>> Cache =
        new(StringComparer.Ordinal);
    private static readonly object CacheGate = new();
    private static bool isPreloaded;
    private static long generation;
    private static long revision;

    /// <summary>
    ///     Gets a value indicating whether startup preload completed for the
    ///     current cache generation.
    /// </summary>
    public static bool IsPreloaded => Volatile.Read(ref isPreloaded);

    /// <summary>
    ///     Gets the monotonically increasing revision of the canonical cache.
    /// </summary>
    public static long Revision => Interlocked.Read(ref revision);

    /// <summary>Gets the active cache generation.</summary>
    internal static long Generation => Interlocked.Read(ref generation);

    /// <summary>
    ///     Publishes startup rows without replacing newer committed values.
    /// </summary>
    /// <param name="rows">The committed startup projection.</param>
    /// <param name="expectedGeneration">The generation captured before the read.</param>
    internal static void PublishPreloaded(
        IReadOnlyList<StringArrayDatas> rows,
        long expectedGeneration)
    {
        lock (CacheGate)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            foreach (var row in rows)
            {
                if (row == null ||
                    string.IsNullOrWhiteSpace(row.Type) ||
                    FindExistingUnsafe(row) != null)
                {
                    continue;
                }

                IndexUnsafe(row);
            }

            isPreloaded = true;
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>
    ///     Publishes one committed row only while its originating cache
    ///     generation remains active.
    /// </summary>
    /// <param name="newRecord">The row to cache.</param>
    /// <param name="expectedGeneration">The generation captured before persistence.</param>
    internal static void Update(
        StringArrayDatas newRecord,
        long expectedGeneration)
    {
        lock (CacheGate)
        {
            if (generation == expectedGeneration)
            {
                UpdateUnsafe(newRecord);
            }
        }
    }

    /// <summary>Updates or inserts one committed canonical row.</summary>
    /// <param name="newRecord">The row to cache.</param>
    public static void Update(StringArrayDatas newRecord)
    {
        lock (CacheGate)
        {
            UpdateUnsafe(newRecord);
        }
    }

    /// <summary>Attempts to resolve one exact canonical row.</summary>
    /// <param name="type">The logical payload type.</param>
    /// <param name="contextKey">The semantic surface context.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The requested game version.</param>
    /// <param name="sourceContentHash">The stable source hash.</param>
    /// <returns>The matching cached row, or <see langword="null" />.</returns>
    public static StringArrayDatas? TryFindCanonicalMatch(
        string type,
        string contextKey,
        TranslationReuseScope scope,
        string? gameVersion,
        string sourceContentHash)
    {
        if (string.IsNullOrWhiteSpace(type) ||
            string.IsNullOrWhiteSpace(contextKey) ||
            string.IsNullOrWhiteSpace(sourceContentHash))
        {
            return null;
        }

        lock (CacheGate)
        {
            if (!Cache.TryGetValue(type, out var rows) || rows.Count == 0)
            {
                return null;
            }

            return rows.FirstOrDefault(row =>
                row.ContextKey == contextKey &&
                scope.Matches(
                    row.OriginalLang,
                    row.TranslationLang,
                    row.TranslationEngine) &&
                GameVersionLookupHelper.MatchesStoredVersion(
                    row.GameVersion,
                    gameVersion) &&
                row.SourceContentHash == sourceContentHash);
        }
    }

    /// <summary>
    ///     Returns cached candidates for original-payload recovery.
    /// </summary>
    /// <param name="type">The logical payload type.</param>
    /// <param name="contextKey">The semantic surface context.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The requested game version.</param>
    /// <param name="includeHistoricalVersions">
    ///     Whether source-compatible historical versions may be returned.
    /// </param>
    /// <returns>The matching cached rows.</returns>
    public static IReadOnlyList<StringArrayDatas> GetCandidates(
        string type,
        string contextKey,
        TranslationReuseScope scope,
        string? gameVersion,
        bool includeHistoricalVersions = false)
    {
        if (string.IsNullOrWhiteSpace(type) ||
            string.IsNullOrWhiteSpace(contextKey))
        {
            return [];
        }

        lock (CacheGate)
        {
            if (!Cache.TryGetValue(type, out var rows) || rows.Count == 0)
            {
                return [];
            }

            return rows
                .Where(row =>
                    row.ContextKey == contextKey &&
                    scope.Matches(
                        row.OriginalLang,
                        row.TranslationLang,
                        row.TranslationEngine) &&
                    (includeHistoricalVersions ||
                     GameVersionLookupHelper.MatchesStoredVersion(
                         row.GameVersion,
                         gameVersion)))
                .ToList();
        }
    }

    /// <summary>Clears the current cache generation.</summary>
    public static void Clear()
    {
        lock (CacheGate)
        {
            Cache.Clear();
            isPreloaded = false;
            Interlocked.Increment(ref generation);
            Interlocked.Increment(ref revision);
        }

        PluginRuntimeLog.Debug(
            "StringArrayDataCacheManager",
            "Cleared StringArrayData cache.");
    }

    /// <summary>Updates one row while the caller owns the cache lock.</summary>
    /// <param name="newRecord">The committed row.</param>
    private static void UpdateUnsafe(StringArrayDatas newRecord)
    {
        if (newRecord == null || string.IsNullOrWhiteSpace(newRecord.Type))
        {
            return;
        }

        var existing = FindExistingUnsafe(newRecord);
        if (existing != null &&
            Cache.TryGetValue(existing.Type!, out var existingRows))
        {
            existingRows.Remove(existing);
        }

        IndexUnsafe(newRecord);
        Interlocked.Increment(ref revision);
    }

    /// <summary>Indexes one row while the caller owns the cache lock.</summary>
    /// <param name="row">The row to index.</param>
    private static void IndexUnsafe(StringArrayDatas row)
    {
        if (!Cache.TryGetValue(row.Type!, out var rows))
        {
            rows = [];
            Cache[row.Type!] = rows;
        }

        rows.Add(row);
    }

    /// <summary>Finds one row with the same canonical cache identity.</summary>
    /// <param name="record">The identity to match.</param>
    /// <returns>The matching row, or <see langword="null" />.</returns>
    private static StringArrayDatas? FindExistingUnsafe(StringArrayDatas record)
    {
        if (string.IsNullOrWhiteSpace(record.Type) ||
            !Cache.TryGetValue(record.Type, out var rows))
        {
            return null;
        }

        return rows.FirstOrDefault(row =>
            row.ContextKey == record.ContextKey &&
            RuntimeLanguageHelper.LanguagesMatch(
                row.OriginalLang,
                record.OriginalLang) &&
            RuntimeLanguageHelper.LanguagesMatch(
                row.TranslationLang,
                record.TranslationLang) &&
            row.TranslationEngine == record.TranslationEngine &&
            GameVersionLookupHelper.MatchesStoredVersion(
                row.GameVersion,
                record.GameVersion) &&
            row.SourceContentHash == record.SourceContentHash);
    }
}
