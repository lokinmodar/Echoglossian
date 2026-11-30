// <copyright file="MapTextPresentationLookup.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;

namespace Echoglossian;

/// <summary>
///     Represents one unambiguous canonical map translation pair.
/// </summary>
/// <param name="OriginalText">The sheet-owned original text.</param>
/// <param name="TranslatedText">The committed translated text.</param>
internal sealed record MapTextPresentationPair(
    string OriginalText,
    string TranslatedText);

/// <summary>
///     Provides one immutable cache-only lookup for a selected map context.
/// </summary>
internal sealed class MapTextPresentationLookup
{
    private static readonly Regex WhitespacePattern = new(
        @"\s+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IReadOnlyDictionary<string, MapTextPresentationPair>
        originals;
    private readonly IReadOnlyDictionary<string, MapTextPresentationPair>
        translations;

    private MapTextPresentationLookup(
        IReadOnlyDictionary<string, MapTextPresentationPair> originals,
        IReadOnlyDictionary<string, MapTextPresentationPair> translations)
    {
        this.originals = originals;
        this.translations = translations;
    }

    /// <summary>Gets the number of unambiguous original-text pairs.</summary>
    internal int Count => this.originals.Count;

    /// <summary>
    ///     Builds one lookup exclusively from the immutable sheet catalog and
    ///     committed shared MapText cache.
    /// </summary>
    /// <param name="catalog">The active sheet catalog.</param>
    /// <param name="identities">The typed identities in the map context.</param>
    /// <param name="scope">The captured translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <returns>The immutable presentation lookup.</returns>
    internal static MapTextPresentationLookup Build(
        MapSheetCatalog catalog,
        IEnumerable<MapTextIdentity> identities,
        TranslationReuseScope scope,
        string? gameVersion)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(identities);

        var originalCandidates = new Dictionary<string, MapTextPresentationPair>(
            StringComparer.Ordinal);
        var translatedCandidates = new Dictionary<string, MapTextPresentationPair>(
            StringComparer.Ordinal);
        var ambiguousOriginals = new HashSet<string>(StringComparer.Ordinal);
        var ambiguousTranslations = new HashSet<string>(StringComparer.Ordinal);

        foreach (var identity in identities.Distinct())
        {
            if (!catalog.TryGetSource(identity, out var source))
            {
                continue;
            }

            var payload = source.ToPayload();
            var row = ReferenceTextCacheRegistry.MapTexts
                .TryFindCanonicalMatch(
                    identity.ReferenceId,
                    scope,
                    gameVersion,
                    payload.ComputeSourceContentHash());
            if (row == null || row.SourceKind != identity.SourceKind)
            {
                continue;
            }

            AddPair(
                source.Name,
                row.TranslatedName,
                originalCandidates,
                translatedCandidates,
                ambiguousOriginals,
                ambiguousTranslations);
            AddPair(
                source.SecondaryText,
                row.TranslatedDescription,
                originalCandidates,
                translatedCandidates,
                ambiguousOriginals,
                ambiguousTranslations);
            AddPair(
                source.NamePrepositional,
                row.TranslatedNamePrepositional,
                originalCandidates,
                translatedCandidates,
                ambiguousOriginals,
                ambiguousTranslations);
        }

        foreach (var ambiguousOriginal in ambiguousOriginals)
        {
            originalCandidates.Remove(ambiguousOriginal);
        }

        foreach (var ambiguousTranslation in ambiguousTranslations)
        {
            translatedCandidates.Remove(ambiguousTranslation);
        }

        return new MapTextPresentationLookup(
            originalCandidates,
            translatedCandidates);
    }

    /// <summary>
    ///     Tries to resolve either a canonical original or an already-applied
    ///     translated value to one unambiguous pair.
    /// </summary>
    /// <param name="visibleText">The live native text.</param>
    /// <param name="pair">The resolved canonical pair.</param>
    /// <returns>True when exactly one pair owns the visible text.</returns>
    internal bool TryResolve(
        string? visibleText,
        out MapTextPresentationPair pair)
    {
        pair = null!;
        var comparableText = NormalizeComparableText(visibleText);
        if (string.IsNullOrWhiteSpace(comparableText))
        {
            return false;
        }

        var hasOriginal = this.originals.TryGetValue(
            comparableText,
            out var originalPair);
        var hasTranslation = this.translations.TryGetValue(
            comparableText,
            out var translatedPair);
        if (hasOriginal && hasTranslation && originalPair != translatedPair)
        {
            return false;
        }

        pair = originalPair ?? translatedPair!;
        return pair != null;
    }

    /// <summary>
    ///     Normalizes native map text only for exact sheet-backed comparison.
    /// </summary>
    /// <param name="text">The native or canonical text.</param>
    /// <returns>The comparable visible text.</returns>
    internal static string NormalizeComparableText(string? text)
    {
        var visibleText = MapSurfaceStringArraySchema.NormalizeVisibleMapText(
            text);
        return string.IsNullOrWhiteSpace(visibleText)
            ? string.Empty
            : WhitespacePattern.Replace(visibleText, " ");
    }

    private static void AddPair(
        string? originalText,
        string? translatedText,
        IDictionary<string, MapTextPresentationPair> originals,
        IDictionary<string, MapTextPresentationPair> translations,
        ISet<string> ambiguousOriginals,
        ISet<string> ambiguousTranslations)
    {
        var originalKey = NormalizeComparableText(originalText);
        var translatedKey = NormalizeComparableText(translatedText);
        if (string.IsNullOrWhiteSpace(originalKey) ||
            string.IsNullOrWhiteSpace(translatedKey))
        {
            return;
        }

        var pair = new MapTextPresentationPair(
            originalText!.Trim(),
            translatedText!.Trim());
        AddCandidate(originals, ambiguousOriginals, originalKey, pair);
        AddCandidate(
            translations,
            ambiguousTranslations,
            translatedKey,
            pair);
    }

    private static void AddCandidate(
        IDictionary<string, MapTextPresentationPair> candidates,
        ISet<string> ambiguousKeys,
        string key,
        MapTextPresentationPair pair)
    {
        if (ambiguousKeys.Contains(key))
        {
            return;
        }

        if (candidates.TryGetValue(key, out var existing) && existing != pair)
        {
            candidates.Remove(key);
            ambiguousKeys.Add(key);
            return;
        }

        candidates[key] = pair;
    }
}
