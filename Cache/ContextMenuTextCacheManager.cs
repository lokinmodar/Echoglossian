// <copyright file="ContextMenuTextCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;

namespace Echoglossian.Cache;

/// <summary>
///     Owns the committed in-memory projection of dedicated context-menu rows.
/// </summary>
internal static class ContextMenuTextCacheManager
{
    private static readonly object CacheGate = new();

    private static readonly Dictionary<string, ContextMenuText> ExactCache =
        new(StringComparer.Ordinal);

    private static bool isPreloaded;
    private static long generation;
    private static long revision;

    /// <summary>Gets whether the startup database projection was published.</summary>
    internal static bool IsPreloaded => Volatile.Read(ref isPreloaded);

    /// <summary>Gets the active cache lifetime.</summary>
    internal static long Generation => Interlocked.Read(ref generation);

    /// <summary>Gets the committed projection revision.</summary>
    internal static long Revision => Interlocked.Read(ref revision);

    /// <summary>
    ///     Publishes a startup snapshot without overwriting rows committed after
    ///     the read began.
    /// </summary>
    /// <param name="rows">The detached database rows.</param>
    /// <param name="expectedGeneration">The cache lifetime captured by the read.</param>
    internal static void PublishPreloaded(
        IReadOnlyList<ContextMenuText> rows,
        long expectedGeneration)
    {
        lock (CacheGate)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            var committedKeys = ExactCache.Keys.ToHashSet(StringComparer.Ordinal);
            foreach (var row in rows
                         .OrderBy(static row => row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
                         .ThenBy(static row => row.Id))
            {
                var key = BuildKey(row);
                if (key == null || committedKeys.Contains(key))
                {
                    continue;
                }

                ExactCache[key] = row;
            }

            isPreloaded = true;
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>Publishes one committed row for the active cache lifetime.</summary>
    /// <param name="row">The detached committed row.</param>
    /// <param name="expectedGeneration">The cache lifetime captured by the write.</param>
    internal static void Update(
        ContextMenuText row,
        long expectedGeneration)
    {
        var key = BuildKey(row);
        if (key == null)
        {
            return;
        }

        lock (CacheGate)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            ExactCache[key] = row;
            Interlocked.Increment(ref revision);
        }
    }

    /// <summary>Finds one dedicated context-menu row using historical semantics.</summary>
    /// <param name="lookup">The requested persisted identity.</param>
    /// <param name="scope">The captured translation reuse policy.</param>
    /// <returns>The matching row, or <see langword="null" />.</returns>
    internal static ContextMenuText? TryFindMatch(
        ContextMenuText lookup,
        TranslationReuseScope scope)
    {
        if (!HasIdentity(lookup) ||
            string.IsNullOrWhiteSpace(scope.SourceLanguageCode) ||
            string.IsNullOrWhiteSpace(scope.TargetLanguageCode))
        {
            return null;
        }

        lock (CacheGate)
        {
            if (scope.RequireMatchingEngine)
            {
                return ExactCache.TryGetValue(
                    BuildKey(
                        lookup,
                        scope.SourceLanguageCode,
                        scope.TargetLanguageCode,
                        scope.TranslationEngine),
                    out var exact) &&
                    scope.Matches(
                        exact.OriginalLang,
                        exact.TranslationLang,
                        exact.TranslationEngine) &&
                    TranslationResultGuard.IsPersistableTranslation(
                        exact.TranslatedTextsAsText)
                    ? exact
                    : null;
            }

            return ExactCache.Values
                .Where(row =>
                    HasSameCanonicalIdentity(row, lookup) &&
                    scope.Matches(
                        row.OriginalLang,
                        row.TranslationLang,
                        row.TranslationEngine) &&
                    TranslationResultGuard.IsPersistableTranslation(
                        row.TranslatedTextsAsText))
                .OrderByDescending(static row =>
                    row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
                .ThenByDescending(static row => row.Id)
                .FirstOrDefault();
        }
    }

    /// <summary>Clears the current plugin-lifetime projection.</summary>
    internal static void Clear()
    {
        lock (CacheGate)
        {
            ExactCache.Clear();
            isPreloaded = false;
            Interlocked.Increment(ref generation);
            Interlocked.Increment(ref revision);
        }
    }

    private static bool HasIdentity(ContextMenuText row)
    {
        return !string.IsNullOrWhiteSpace(row.AddonName) &&
               !string.IsNullOrWhiteSpace(row.OriginalTextsAsText) &&
               !string.IsNullOrWhiteSpace(row.GameVersion) &&
               !string.IsNullOrWhiteSpace(row.SourceContentHash);
    }

    private static bool HasSameCanonicalIdentity(
        ContextMenuText left,
        ContextMenuText right)
    {
        return string.Equals(left.AddonName, right.AddonName, StringComparison.Ordinal) &&
               string.Equals(
                   left.OriginalTextsAsText,
                   right.OriginalTextsAsText,
                   StringComparison.Ordinal) &&
               string.Equals(left.GameVersion, right.GameVersion, StringComparison.Ordinal) &&
               string.Equals(
                   left.SourceContentHash,
                   right.SourceContentHash,
                   StringComparison.Ordinal);
    }

    private static string? BuildKey(ContextMenuText row)
    {
        if (!HasIdentity(row) ||
            string.IsNullOrWhiteSpace(row.OriginalLang) ||
            string.IsNullOrWhiteSpace(row.TranslationLang))
        {
            return null;
        }

        return BuildKey(
            row,
            row.OriginalLang,
            row.TranslationLang,
            row.TranslationEngine);
    }

    private static string BuildKey(
        ContextMenuText row,
        string? sourceLanguage,
        string? targetLanguage,
        int? engine)
    {
        var normalizedSource = RuntimeLanguageHelper.NormalizeLanguage(
            sourceLanguage).ToLowerInvariant();
        var normalizedTarget = RuntimeLanguageHelper.NormalizeLanguage(
            targetLanguage).ToLowerInvariant();
        var engineIdentity = engine?.ToString(CultureInfo.InvariantCulture) ??
                             "null";
        return $"{row.AddonName}|{normalizedSource}|{normalizedTarget}|{engineIdentity}|{row.GameVersion}|{row.SourceContentHash}|{row.OriginalTextsAsText}";
    }
}
