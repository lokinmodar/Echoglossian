// <copyright file="StringArrayDataPersistenceHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Globalization;

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;

using Microsoft.EntityFrameworkCore;

namespace Echoglossian;

/// <summary>
///     Persists <see cref="StringArrayDatas" /> rows using the canonical
///     DB-first lookup contract.
/// </summary>
public static class StringArrayDataPersistenceHelper
{
    /// <summary>
    ///     Creates a canonical <see cref="StringArrayDatas" /> row from
    ///     structured payloads.
    /// </summary>
    /// <param name="type">The logical string-array type or family.</param>
    /// <param name="originalLang">The language of the original payload.</param>
    /// <param name="translationLang">The target translation language.</param>
    /// <param name="translationEngine">The translation engine identifier.</param>
    /// <param name="gameVersion">The game version associated with the payload.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated canonical payload, if available.</param>
    /// <returns>The canonical DB row.</returns>
    public static StringArrayDatas CreateCanonicalRow(
        string type,
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        StringArrayStructuredPayload originalPayload,
        StringArrayStructuredPayload? translatedPayload = null)
    {
        ArgumentNullException.ThrowIfNull(originalPayload);

        return new StringArrayDatas(
            type: type,
            size: originalPayload.Slots.Count,
            rawData: null,
            formattedRawData: null,
            originalLang: originalLang,
            originalStrings: JsonConvert.SerializeObject(
                originalPayload.Slots.ToDictionary(
                    pair => pair.Key.ToString(CultureInfo.InvariantCulture),
                    pair => pair.Value.OriginalText)),
            translationLang: translationLang,
            translatedStrings: translatedPayload == null
                ? null
                : JsonConvert.SerializeObject(
                    translatedPayload.Slots
                        .Where(pair => !string.IsNullOrWhiteSpace(pair.Value.TranslatedText))
                        .ToDictionary(
                            pair => pair.Key.ToString(CultureInfo.InvariantCulture),
                            pair => pair.Value.TranslatedText)),
            translatedStringsWithPayloads: null,
            translationEngine: translationEngine,
            gameVersion: gameVersion,
            createdAt: DateTime.UtcNow,
            updatedAt: DateTime.UtcNow)
        {
            ContextKey = originalPayload.ContextKey,
            SchemaVersion = originalPayload.SchemaVersion,
            SourceContentHash = originalPayload.ComputeSourceContentHash(),
            OriginalStructuredPayload = originalPayload.Serialize(),
            TranslatedStructuredPayload = translatedPayload?.Serialize(),
        };
    }

    /// <summary>
    ///     Inserts or updates a <see cref="StringArrayDatas" /> row using the
    ///     canonical lookup scope when available, and a legacy formatted-raw-data
    ///     fallback during transition.
    /// </summary>
    /// <param name="configDirectory">The plugin config directory containing the SQLite database.</param>
    /// <param name="stringArrayData">The string-array payload to persist.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A status message describing the result.</returns>
    public static async Task<string> InsertStringArrayDataAsync(
        string configDirectory,
        StringArrayDatas stringArrayData,
        CancellationToken cancellationToken = default)
    {
        await using var context = await new EchoglossianDbContextRuntimeFactory(
                configDirectory)
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            if (!IsValidForPersistence(stringArrayData))
            {
                return "Invalid data.";
            }

            var result = await UpsertAsync(
                    context,
                    stringArrayData,
                    cancellationToken)
                .ConfigureAwait(false);
            var inserted = context.Entry(result.Row).State == EntityState.Added;
            if (result.Changed)
            {
                await context.SaveChangesAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            return inserted ? "New record inserted." : "Record updated.";
        }
        catch (Exception ex)
        {
            return $"Error inserting StringArrayData: {ex.Message}";
        }
    }

    /// <summary>
    ///     Merges one canonical row into a coordinator-owned database context.
    /// </summary>
    /// <param name="context">The coordinator-owned context.</param>
    /// <param name="stringArrayData">The caller-owned row to snapshot.</param>
    /// <param name="cancellationToken">The worker cancellation token.</param>
    /// <returns>The tracked row and whether persistence changed it.</returns>
    internal static async Task<(StringArrayDatas Row, bool Changed)> UpsertAsync(
        EchoglossianDbContext context,
        StringArrayDatas stringArrayData,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(stringArrayData);
        if (!IsValidForPersistence(stringArrayData))
        {
            throw new ArgumentException(
                "The StringArrayData row does not have a valid persistence identity.",
                nameof(stringArrayData));
        }

        var candidates = await BuildLookupCandidatesQuery(
                context.StringArrayDatas,
                stringArrayData)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existing = candidates.FirstOrDefault(row =>
            LookupLanguagesMatch(row, stringArrayData));
        existing ??= context.StringArrayDatas.Local.FirstOrDefault(row =>
            context.Entry(row).State == EntityState.Added &&
            LookupIdentityMatches(row, stringArrayData));
        if (existing == null)
        {
            var inserted = Clone(stringArrayData);
            inserted.Id = 0;
            inserted.RowVersion = null;
            inserted.CreatedAt = DateTime.UtcNow;
            inserted.UpdatedAt = inserted.CreatedAt;
            context.StringArrayDatas.Add(inserted);
            return (inserted, true);
        }

        var before = Clone(existing);
        MergeValues(existing, stringArrayData);
        if (PersistedValuesEqual(before, existing))
        {
            return (existing, false);
        }

        existing.UpdatedAt = DateTime.UtcNow;
        return (existing, true);
    }

    /// <summary>
    ///     Finds a <see cref="StringArrayDatas" /> row using the same canonical
    ///     lookup contract used by persistence.
    /// </summary>
    /// <param name="configDirectory">The plugin config directory containing the SQLite database.</param>
    /// <param name="probe">The probe payload that defines the lookup scope.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching row, or <see langword="null" /> when not found.</returns>
    public static async Task<StringArrayDatas?> FindStringArrayDataAsync(
        string configDirectory,
        StringArrayDatas probe,
        CancellationToken cancellationToken = default)
    {
        if (probe == null)
        {
            return null;
        }

        await using var context = await new EchoglossianDbContextRuntimeFactory(
                configDirectory)
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!HasCanonicalScope(probe))
        {
            try
            {
                return IsValidForPersistence(probe)
                    ? await FindExactAsync(
                            context,
                            probe,
                            cancellationToken)
                        .ConfigureAwait(false)
                    : null;
            }
            catch
            {
                return null;
            }
        }

        return await FindAsync(
            context,
            probe,
            new TranslationReuseScope(
                probe.OriginalLang ?? string.Empty,
                probe.TranslationLang ?? string.Empty,
                probe.TranslationEngine,
                true),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Finds a <see cref="StringArrayDatas" /> row using an explicit
    ///     translation reuse scope.
    /// </summary>
    /// <param name="configDirectory">The plugin config directory containing the SQLite database.</param>
    /// <param name="probe">The probe payload that defines content and version identity.</param>
    /// <param name="scope">The source, target, and engine reuse policy.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching row, or <see langword="null" /> when not found.</returns>
    public static async Task<StringArrayDatas?> FindStringArrayDataAsync(
        string configDirectory,
        StringArrayDatas probe,
        TranslationReuseScope scope,
        CancellationToken cancellationToken = default)
    {
        await using var context = await new EchoglossianDbContextRuntimeFactory(
                configDirectory)
            .CreateDbContextAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            return await FindAsync(
                    context,
                    probe,
                    scope,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Resolves one policy-compatible row through a coordinator-owned
    ///     context.
    /// </summary>
    /// <param name="context">The coordinator-owned context.</param>
    /// <param name="probe">The canonical lookup identity.</param>
    /// <param name="scope">The captured reuse policy.</param>
    /// <param name="cancellationToken">The worker cancellation token.</param>
    /// <returns>The matching detached row, or <see langword="null" />.</returns>
    internal static async Task<StringArrayDatas?> FindAsync(
        EchoglossianDbContext context,
        StringArrayDatas probe,
        TranslationReuseScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!IsValidForPersistence(probe))
        {
            return null;
        }

        var candidates = await BuildReuseLookupCandidatesQuery(
                context.StringArrayDatas.AsNoTracking(),
                probe)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return candidates.FirstOrDefault(row => scope.Matches(
            row.OriginalLang,
            row.TranslationLang,
            row.TranslationEngine));
    }

    /// <summary>
    ///     Builds a policy-aware lookup query for one row.
    /// </summary>
    /// <param name="rows">The source query.</param>
    /// <param name="row">The row that defines content and version identity.</param>
    /// <param name="scope">The source, target, and engine reuse policy.</param>
    /// <returns>The policy-compatible lookup query.</returns>
    private static IQueryable<StringArrayDatas> BuildReuseLookupCandidatesQuery(
        IQueryable<StringArrayDatas> rows,
        StringArrayDatas row)
    {
        var hasRequestedGameVersion =
            GameVersionLookupHelper.HasRequestedVersion(row.GameVersion);
        var matchingRows = HasCanonicalScope(row)
            ? rows.Where(existing =>
                existing.Type == row.Type &&
                existing.ContextKey == row.ContextKey &&
                ((!hasRequestedGameVersion && existing.GameVersion == null) ||
                 (hasRequestedGameVersion &&
                  (existing.GameVersion == null ||
                   existing.GameVersion == row.GameVersion))) &&
                existing.SourceContentHash == row.SourceContentHash)
            : rows.Where(existing =>
                existing.Type == row.Type &&
                ((!hasRequestedGameVersion && existing.GameVersion == null) ||
                 (hasRequestedGameVersion &&
                  (existing.GameVersion == null ||
                   existing.GameVersion == row.GameVersion))) &&
                existing.FormattedRawData == row.FormattedRawData);

        return matchingRows;
    }

    /// <summary>
    ///     Determines whether the payload contains enough identity to be
    ///     persisted safely.
    /// </summary>
    /// <param name="row">The row to validate.</param>
    /// <returns>True when the row has a safe persistence identity.</returns>
    private static bool IsValidForPersistence(StringArrayDatas row)
    {
        if (row == null ||
            string.IsNullOrWhiteSpace(row.Type) ||
            string.IsNullOrWhiteSpace(row.TranslationLang))
        {
            return false;
        }

        return HasCanonicalScope(row)
            ? !string.IsNullOrWhiteSpace(row.OriginalLang)
            : !string.IsNullOrWhiteSpace(row.FormattedRawData);
    }

    /// <summary>
    ///     Builds the lookup query for one row.
    /// </summary>
    /// <param name="rows">The source query.</param>
    /// <param name="row">The row that defines the lookup scope.</param>
    /// <returns>The lookup query.</returns>
    private static IQueryable<StringArrayDatas> BuildLookupCandidatesQuery(
        IQueryable<StringArrayDatas> rows,
        StringArrayDatas row)
    {
        var hasRequestedGameVersion =
            GameVersionLookupHelper.HasRequestedVersion(row.GameVersion);

        if (HasCanonicalScope(row))
        {
            return rows
                .Where(existing =>
                    existing.Type == row.Type &&
                    existing.ContextKey == row.ContextKey &&
                    existing.TranslationLang == row.TranslationLang &&
                    existing.TranslationEngine == row.TranslationEngine &&
                    ((!hasRequestedGameVersion && existing.GameVersion == null) ||
                     (hasRequestedGameVersion &&
                      (existing.GameVersion == null ||
                       existing.GameVersion == row.GameVersion))) &&
                    existing.SourceContentHash == row.SourceContentHash);
        }

        return rows
            .Where(existing =>
                existing.Type == row.Type &&
                existing.TranslationLang == row.TranslationLang &&
                existing.TranslationEngine == row.TranslationEngine &&
                ((!hasRequestedGameVersion && existing.GameVersion == null) ||
                 (hasRequestedGameVersion &&
                  (existing.GameVersion == null ||
                   existing.GameVersion == row.GameVersion))) &&
                existing.FormattedRawData == row.FormattedRawData);
    }

    /// <summary>
    ///     Resolves one exact row for legacy standalone callers.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="probe">The lookup identity.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The matching row, or <see langword="null" />.</returns>
    private static async Task<StringArrayDatas?> FindExactAsync(
        EchoglossianDbContext context,
        StringArrayDatas probe,
        CancellationToken cancellationToken)
    {
        var candidates = await BuildLookupCandidatesQuery(
                context.StringArrayDatas.AsNoTracking(),
                probe)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return candidates.FirstOrDefault(row => LookupLanguagesMatch(row, probe));
    }

    /// <summary>
    ///     Compares the language portion of the persisted lookup identity.
    /// </summary>
    /// <param name="stored">The stored row.</param>
    /// <param name="requested">The requested row.</param>
    /// <returns>Whether the language identity matches.</returns>
    private static bool LookupLanguagesMatch(
        StringArrayDatas stored,
        StringArrayDatas requested)
    {
        return HasCanonicalScope(requested)
            ? RuntimeLanguageHelper.LanguagesMatch(
                stored.OriginalLang,
                requested.OriginalLang)
            : LegacySourceLanguagesMatch(
                stored.OriginalLang,
                requested.OriginalLang);
    }

    /// <summary>
    ///     Matches one tracked or pending row against the stored identity.
    /// </summary>
    /// <param name="stored">The tracked row.</param>
    /// <param name="requested">The requested row.</param>
    /// <returns>Whether the rows share one persistence identity.</returns>
    private static bool LookupIdentityMatches(
        StringArrayDatas stored,
        StringArrayDatas requested)
    {
        return BuildLookupCandidatesQuery(
                new[] { stored }.AsQueryable(),
                requested)
            .Any() &&
            LookupLanguagesMatch(stored, requested);
    }

    /// <summary>
    ///     Compares legacy source identities while preserving matching
    ///     source-less legacy rows.
    /// </summary>
    /// <param name="storedSource">The stored legacy source identity.</param>
    /// <param name="requestedSource">The incoming legacy source identity.</param>
    /// <returns>Whether the legacy source identities match.</returns>
    private static bool LegacySourceLanguagesMatch(
        string? storedSource,
        string? requestedSource)
    {
        if (string.IsNullOrWhiteSpace(storedSource) ||
            string.IsNullOrWhiteSpace(requestedSource))
        {
            return string.IsNullOrWhiteSpace(storedSource) &&
                   string.IsNullOrWhiteSpace(requestedSource);
        }

        return RuntimeLanguageHelper.LanguagesMatch(
            storedSource,
            requestedSource);
    }

    /// <summary>
    ///     Determines whether the row has the canonical lookup fields populated.
    /// </summary>
    /// <param name="row">The row to inspect.</param>
    /// <returns>True when the canonical lookup scope is available.</returns>
    private static bool HasCanonicalScope(StringArrayDatas row)
    {
        return !string.IsNullOrWhiteSpace(row.ContextKey) &&
               !string.IsNullOrWhiteSpace(row.SourceContentHash);
    }

    /// <summary>
    ///     Merges a newer payload into an existing row without discarding
    ///     already-populated translated data when the new payload is sparse.
    /// </summary>
    /// <param name="target">The row already stored in the database.</param>
    /// <param name="source">The newer payload.</param>
    private static void MergeValues(
        StringArrayDatas target,
        StringArrayDatas source)
    {
        target.Type = FirstNonEmpty(source.Type, target.Type);
        target.Size = source.Size > 0 ? source.Size : target.Size;
        target.RawData = source.RawData is { Length: > 0 }
            ? source.RawData
            : target.RawData;
        target.FormattedRawData = FirstNonEmpty(
            source.FormattedRawData,
            target.FormattedRawData);
        target.OriginalLang = FirstNonEmpty(source.OriginalLang, target.OriginalLang);
        target.OriginalStrings = FirstNonEmpty(
            source.OriginalStrings,
            target.OriginalStrings);
        target.TranslationLang = FirstNonEmpty(
            source.TranslationLang,
            target.TranslationLang);
        target.TranslatedStrings = FirstNonEmpty(
            source.TranslatedStrings,
            target.TranslatedStrings);
        target.TranslatedStringsWithPayloads = FirstNonEmpty(
            source.TranslatedStringsWithPayloads,
            target.TranslatedStringsWithPayloads);
        target.TranslationEngine = source.TranslationEngine ?? target.TranslationEngine;
        target.ContextKey = FirstNonEmpty(source.ContextKey, target.ContextKey);
        target.SchemaVersion = source.SchemaVersion ?? target.SchemaVersion;
        target.SourceContentHash = FirstNonEmpty(
            source.SourceContentHash,
            target.SourceContentHash);
        target.OriginalStructuredPayload = FirstNonEmpty(
            source.OriginalStructuredPayload,
            target.OriginalStructuredPayload);
        target.TranslatedStructuredPayload = FirstNonEmpty(
            source.TranslatedStructuredPayload,
            target.TranslatedStructuredPayload);
    }

    /// <summary>
    ///     Copies persisted values so queued work and cache publication do not
    ///     share tracked entities.
    /// </summary>
    /// <param name="row">The row to copy.</param>
    /// <returns>The detached copy.</returns>
    internal static StringArrayDatas Clone(StringArrayDatas row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return new StringArrayDatas(
            row.Type,
            row.Size,
            row.RawData?.ToArray(),
            row.FormattedRawData,
            row.OriginalLang,
            row.OriginalStrings,
            row.TranslationLang,
            row.TranslatedStrings,
            row.TranslatedStringsWithPayloads,
            row.TranslationEngine,
            row.GameVersion,
            row.CreatedAt,
            row.UpdatedAt)
        {
            Id = row.Id,
            ContextKey = row.ContextKey,
            SchemaVersion = row.SchemaVersion,
            SourceContentHash = row.SourceContentHash,
            OriginalStructuredPayload = row.OriginalStructuredPayload,
            TranslatedStructuredPayload = row.TranslatedStructuredPayload,
            RowVersion = row.RowVersion?.ToArray(),
        };
    }

    /// <summary>
    ///     Compares the values updated by <see cref="MergeValues" />.
    /// </summary>
    /// <param name="left">The original values.</param>
    /// <param name="right">The merged values.</param>
    /// <returns>Whether persistence would be unchanged.</returns>
    private static bool PersistedValuesEqual(
        StringArrayDatas left,
        StringArrayDatas right)
    {
        return left.Type == right.Type &&
               left.Size == right.Size &&
               (left.RawData ?? []).SequenceEqual(right.RawData ?? []) &&
               left.FormattedRawData == right.FormattedRawData &&
               left.OriginalLang == right.OriginalLang &&
               left.OriginalStrings == right.OriginalStrings &&
               left.TranslationLang == right.TranslationLang &&
               left.TranslatedStrings == right.TranslatedStrings &&
               left.TranslatedStringsWithPayloads ==
               right.TranslatedStringsWithPayloads &&
               left.TranslationEngine == right.TranslationEngine &&
               left.ContextKey == right.ContextKey &&
               left.SchemaVersion == right.SchemaVersion &&
               left.SourceContentHash == right.SourceContentHash &&
               left.OriginalStructuredPayload == right.OriginalStructuredPayload &&
               left.TranslatedStructuredPayload == right.TranslatedStructuredPayload;
    }

    /// <summary>
    ///     Returns the first non-empty string, preferring the incoming value.
    /// </summary>
    /// <param name="preferred">The candidate incoming value.</param>
    /// <param name="fallback">The existing value.</param>
    /// <returns>The chosen string.</returns>
    private static string? FirstNonEmpty(string? preferred, string? fallback)
    {
        return string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
    }
}
