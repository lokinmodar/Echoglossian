// <copyright file="ToastMessageCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;

namespace Echoglossian.Cache;

/// <summary>
///     Owns the committed in-memory projection of historical toast rows.
/// </summary>
internal static class ToastMessageCacheManager
{
    private static readonly object CacheGate = new();

    private static readonly Dictionary<string, ToastMessage> ExactCache =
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
        IReadOnlyList<ToastMessage> rows,
        long expectedGeneration)
    {
        lock (CacheGate)
        {
            if (generation != expectedGeneration)
            {
                return;
            }

            var committedKeys = ExactCache.Keys.ToHashSet(StringComparer.Ordinal);
            foreach (var row in rows.OrderBy(static row => row.Id))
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
        ToastMessage row,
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

    /// <summary>Finds one committed toast row using the historical lookup rules.</summary>
    /// <param name="lookup">The requested toast identity.</param>
    /// <param name="scope">The captured translation reuse policy.</param>
    /// <returns>The matching row, or <see langword="null" />.</returns>
    internal static ToastMessage? TryFindMatch(
        ToastMessage lookup,
        TranslationReuseScope scope)
    {
        if (string.IsNullOrWhiteSpace(lookup.ToastType) ||
            string.IsNullOrWhiteSpace(lookup.OriginalToastMessage) ||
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
                        lookup.ToastType,
                        lookup.OriginalToastMessage,
                        scope.SourceLanguageCode,
                        scope.TargetLanguageCode,
                        scope.TranslationEngine),
                    out var exact) &&
                    scope.Matches(
                        exact.OriginalLang,
                        exact.TranslationLang,
                        exact.TranslationEngine)
                    ? exact
                    : null;
            }

            return ExactCache.Values
                .Where(row =>
                    string.Equals(
                        row.ToastType,
                        lookup.ToastType,
                        StringComparison.Ordinal) &&
                    string.Equals(
                        row.OriginalToastMessage,
                        lookup.OriginalToastMessage,
                        StringComparison.Ordinal) &&
                    scope.Matches(
                        row.OriginalLang,
                        row.TranslationLang,
                        row.TranslationEngine))
                .OrderByDescending(static row =>
                    row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
                .ThenByDescending(static row => row.Id)
                .FirstOrDefault();
        }
    }

    /// <summary>Returns a detached snapshot for compatibility diagnostics.</summary>
    /// <param name="toastType">The historical toast type.</param>
    /// <returns>The matching committed rows.</returns>
    internal static List<ToastMessage> GetSnapshot(string toastType)
    {
        lock (CacheGate)
        {
            return ExactCache.Values
                .Where(row => string.Equals(
                    row.ToastType,
                    toastType,
                    StringComparison.Ordinal))
                .OrderBy(static row => row.Id)
                .ToList();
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

    private static string? BuildKey(ToastMessage row)
    {
        if (string.IsNullOrWhiteSpace(row.ToastType) ||
            string.IsNullOrWhiteSpace(row.OriginalToastMessage) ||
            string.IsNullOrWhiteSpace(row.OriginalLang) ||
            string.IsNullOrWhiteSpace(row.TranslationLang))
        {
            return null;
        }

        return BuildKey(
            row.ToastType,
            row.OriginalToastMessage,
            row.OriginalLang,
            row.TranslationLang,
            row.TranslationEngine);
    }

    private static string BuildKey(
        string toastType,
        string originalText,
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
        return $"{toastType}|{normalizedSource}|{normalizedTarget}|{engineIdentity}|{originalText}";
    }
}
