// <copyright file="NamePlateCacheManager.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Game.Gui.NamePlate;

using Echoglossian.EFCoreSqlite.Models;

namespace Echoglossian.Cache;

/// <summary>
///     Manages in-memory nameplate translation rows so the NamePlateGui runtime
///     does not query SQLite during frequent nameplate redraws.
/// </summary>
public static class NamePlateCacheManager
{
  private static readonly object CacheLock = new();

  private static readonly Dictionary<string, NamePlateMessage> ExactCache =
      new(StringComparer.Ordinal);

  private static long revision;

  private static bool isPreloaded;

  private static long generation;

  /// <summary>
  ///     Gets whether the startup database projection was published.
  /// </summary>
  public static bool IsPreloaded => Volatile.Read(ref isPreloaded);

  /// <summary>
  ///     Gets the cache lifetime used to reject late publications.
  /// </summary>
  internal static long Generation => Interlocked.Read(ref generation);

  /// <summary>
  ///     Gets the cache revision, incremented after every cache mutation.
  /// </summary>
  public static long Revision => Interlocked.Read(ref revision);

  /// <summary>
  ///     Publishes all nameplate translation rows loaded for this cache lifetime.
  /// </summary>
  /// <param name="rows">The detached committed rows.</param>
  /// <param name="expectedGeneration">The cache lifetime captured by the read.</param>
  internal static void PublishPreloaded(
      IReadOnlyList<NamePlateMessage> rows,
      long expectedGeneration)
  {
    lock (CacheLock)
    {
      if (generation != expectedGeneration)
      {
        return;
      }

      var committedKeys = ExactCache.Keys.ToHashSet(StringComparer.Ordinal);
      foreach (var row in rows.OrderBy(static row => row.Id))
      {
        if (row.NamePlateKind == null ||
            string.IsNullOrWhiteSpace(row.OriginalNamePlateText) ||
            string.IsNullOrWhiteSpace(row.OriginalLang) ||
            string.IsNullOrWhiteSpace(row.TranslationLang) ||
            string.IsNullOrWhiteSpace(row.TranslatedNamePlateText) ||
            committedKeys.Contains(BuildKey(row)))
        {
          continue;
        }

        ExactCache[BuildKey(row)] = row;
      }

      isPreloaded = true;
      Interlocked.Increment(ref revision);
    }
  }

  /// <summary>
  ///     Updates or inserts one cached nameplate translation row.
  /// </summary>
  /// <param name="newRecord">The row to cache.</param>
  public static void Update(NamePlateMessage newRecord)
  {
    Update(newRecord, Generation);
  }

  /// <summary>
  ///     Updates one row only while its originating cache lifetime is active.
  /// </summary>
  /// <param name="newRecord">The detached committed row.</param>
  /// <param name="expectedGeneration">The cache lifetime captured by the write.</param>
  internal static void Update(
      NamePlateMessage newRecord,
      long expectedGeneration)
  {
    if (newRecord == null ||
        newRecord.NamePlateKind == null ||
        string.IsNullOrWhiteSpace(newRecord.OriginalNamePlateText))
    {
      return;
    }

    lock (CacheLock)
    {
      if (generation != expectedGeneration)
      {
        return;
      }

      ExactCache[BuildKey(newRecord)] = newRecord;
      Interlocked.Increment(ref revision);
    }
  }

  /// <summary>
  ///     Attempts to find a cached row for the specified nameplate scope.
  /// </summary>
  /// <param name="kind">The Dalamud nameplate kind.</param>
  /// <param name="originalText">The original visible nameplate text.</param>
  /// <param name="scope">The required translation reuse scope.</param>
  /// <returns>The matching cached row, or <see langword="null" />.</returns>
  public static NamePlateMessage? TryFindMatch(
      NamePlateKind kind,
      string originalText,
      TranslationReuseScope scope)
  {
    if (string.IsNullOrWhiteSpace(originalText) ||
        string.IsNullOrWhiteSpace(scope.SourceLanguageCode) ||
        string.IsNullOrWhiteSpace(scope.TargetLanguageCode))
    {
      return null;
    }

    lock (CacheLock)
    {
      if (scope.RequireMatchingEngine)
      {
        return ExactCache.TryGetValue(
            BuildKey(
                (int)kind,
                originalText,
                scope.SourceLanguageCode,
                scope.TargetLanguageCode,
                scope.TranslationEngine),
            out var strictMatch) &&
            scope.Matches(
                strictMatch.OriginalLang,
                strictMatch.TranslationLang,
                strictMatch.TranslationEngine)
            ? strictMatch
            : null;
      }

      return ExactCache.Values.FirstOrDefault(row =>
          row.NamePlateKind == (int)kind &&
          string.Equals(
              row.OriginalNamePlateText,
              originalText,
              StringComparison.Ordinal) &&
          scope.Matches(
              row.OriginalLang,
              row.TranslationLang,
              row.TranslationEngine));
    }
  }

  /// <summary>
  ///     Clears the in-memory nameplate cache.
  /// </summary>
  public static void Clear()
  {
    lock (CacheLock)
    {
      ExactCache.Clear();
      isPreloaded = false;
      Interlocked.Increment(ref generation);
      Interlocked.Increment(ref revision);
    }

    PluginRuntimeLog.Debug(
        "NamePlateCacheManager",
        "Cleared NamePlate cache.");
  }

  private static string BuildKey(NamePlateMessage row)
  {
    return BuildKey(
        row.NamePlateKind,
        row.OriginalNamePlateText,
        row.OriginalLang,
        row.TranslationLang,
        row.TranslationEngine);
  }

  private static string BuildKey(
      int? kind,
      string? originalText,
      string? sourceLanguage,
      string? targetLanguage,
      int? engine)
  {
    var normalizedSourceLanguage = RuntimeLanguageHelper.NormalizeLanguage(
        sourceLanguage).ToLowerInvariant();
    var normalizedTargetLanguage = RuntimeLanguageHelper.NormalizeLanguage(
        targetLanguage).ToLowerInvariant();
    var engineIdentity = engine?.ToString(CultureInfo.InvariantCulture) ?? "null";
    return $"{kind?.ToString(CultureInfo.InvariantCulture) ?? string.Empty}|{normalizedSourceLanguage}|{normalizedTargetLanguage}|{engineIdentity}|{originalText ?? string.Empty}";
  }
}
