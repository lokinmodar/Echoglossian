// <copyright file="DialogueGlossaryTermProtector.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text;

namespace Echoglossian.Translators.Helpers;

/// <summary>
///     Protects exact dialogue glossary terms with deterministic opaque markers
///     before provider translation and restores configured targets after the
///     provider returns those markers unchanged.
/// </summary>
public static class DialogueGlossaryTermProtector
{
    /// <summary>Prefix reserved for temporary glossary placeholders in provider payloads.</summary>
    internal const string BaseMarkerPrefix = "[[EGLO_GLOSS_";
    private const string MarkerSuffix = "]]";

    /// <summary>
    ///     Captures the protected source text plus the marker-to-target mapping
    ///     required to restore the final translated output.
    /// </summary>
    /// <param name="OriginalText">The original visible source text.</param>
    /// <param name="ProtectedText">The source text rewritten with opaque markers.</param>
    /// <param name="MarkerPrefix">The deterministic marker prefix chosen for the request.</param>
    /// <param name="Occurrences">The protected glossary occurrences in source order.</param>
    public readonly record struct ProtectionResult(
        string OriginalText,
        string ProtectedText,
        string MarkerPrefix,
        IReadOnlyList<ProtectedOccurrence> Occurrences)
    {
        /// <summary>Gets the distinct glossary rows needed for the line and any requested speaker translation.</summary>
        internal IReadOnlyList<StructuredDialogueGlossaryEntry> MatchedEntries { get; init; } = [];
    }

    /// <summary>
    ///     Captures one protected glossary occurrence.
    /// </summary>
    /// <param name="Marker">The opaque marker inserted into the protected text.</param>
    /// <param name="SourceText">The matched source glossary term.</param>
    /// <param name="TargetText">The configured target glossary term.</param>
    public readonly record struct ProtectedOccurrence(
        string Marker,
        string SourceText,
        string TargetText);

    /// <summary>
    ///     Describes the outcome of restoring protected glossary markers from a
    ///     provider response.
    /// </summary>
    /// <param name="Succeeded">Whether restoration succeeded.</param>
    /// <param name="RestoredText">The restored text when successful.</param>
    /// <param name="FailureReason">The stable failure reason when restoration failed.</param>
    public readonly record struct RestoreResult(
        bool Succeeded,
        string RestoredText,
        string? FailureReason);

    /// <summary>
    ///     Rewrites source glossary terms in the current source text to stable
    ///     opaque markers using longest-match-first phrase matching.
    /// </summary>
    /// <param name="sourceText">The current visible source text.</param>
    /// <param name="glossaryEntries">The glossary entries active for the request.</param>
    /// <returns>The protected text plus the marker mapping required for restoration.</returns>
    public static ProtectionResult Protect(
        string sourceText,
        IReadOnlyList<StructuredDialogueGlossaryEntry>? glossaryEntries)
    {
        return Protect(sourceText, glossaryEntries, null);
    }

    /// <summary>Collects glossary rows in the same pass that assigns markers to the line, leaving the speaker visible.</summary>
    internal static ProtectionResult Protect(
        string sourceText,
        IReadOnlyList<StructuredDialogueGlossaryEntry>? glossaryEntries,
        string? speakerName)
    {
        sourceText ??= string.Empty;
        if (glossaryEntries is not { Count: > 0 })
        {
            return new ProtectionResult(sourceText, sourceText, string.Empty, []);
        }

        var candidates = SelectCandidates(glossaryEntries, sourceText, speakerName);
        if (candidates.Length == 0)
        {
            return new ProtectionResult(sourceText, sourceText, string.Empty, []);
        }

        var markerPrefix = ResolveMarkerPrefix(sourceText);
        var builder = new StringBuilder(sourceText.Length);
        var occurrences = new List<ProtectedOccurrence>();
        var matchedEntries = new List<StructuredDialogueGlossaryEntry>();
        var cursor = 0;
        foreach (var (offset, entry) in FindCandidateMatches(sourceText, candidates))
        {
            builder.Append(sourceText, cursor, offset - cursor);
            var marker = BuildMarker(markerPrefix, occurrences.Count);
            builder.Append(marker);
            occurrences.Add(new ProtectedOccurrence(marker, entry.SourceText, entry.TargetText));
            matchedEntries.Add(entry);
            cursor = offset + entry.SourceText.Length;
        }

        builder.Append(sourceText, cursor, sourceText.Length - cursor);
        if (!string.IsNullOrWhiteSpace(speakerName))
        {
            foreach (var (_, entry) in FindCandidateMatches(speakerName, candidates))
            {
                matchedEntries.Add(entry);
            }
        }

        return new ProtectionResult(
            sourceText,
            builder.ToString(),
            markerPrefix,
            occurrences)
        {
            MatchedEntries = matchedEntries.Distinct().ToArray(),
        };
    }

    /// <summary>
    ///     Restores configured glossary targets from one provider response that
    ///     must preserve every required opaque marker exactly once.
    /// </summary>
    /// <param name="translatedText">The provider response text.</param>
    /// <param name="protectionResult">The protection mapping for the request.</param>
    /// <returns>The restoration result.</returns>
    public static RestoreResult TryRestore(
        string translatedText,
        ProtectionResult protectionResult)
    {
        foreach (var occurrence in protectionResult.Occurrences)
        {
            var markerCount = CountOccurrences(
                translatedText,
                occurrence.Marker);
            if (markerCount == 0)
            {
                return new RestoreResult(
                    false,
                    string.Empty,
                    "missing-required-marker");
            }

            if (markerCount > 1)
            {
                return new RestoreResult(
                    false,
                    string.Empty,
                    "duplicated-required-marker");
            }
        }

        var restoredText = translatedText;
        foreach (var occurrence in protectionResult.Occurrences)
        {
            restoredText = restoredText.Replace(
                occurrence.Marker,
                occurrence.TargetText,
                StringComparison.Ordinal);
        }

        if (!PreservesMarkers(protectionResult.OriginalText, restoredText))
        {
            return new RestoreResult(
                false,
                string.Empty,
                "unexpected-marker");
        }

        return new RestoreResult(
            true,
            restoredText,
            null);
    }

    /// <summary>Allows marker reordering but requires the same literal markers with the same multiplicities.</summary>
    internal static bool PreservesMarkers(string? originalText, string? translatedText)
    {
        var remaining = translatedText ?? string.Empty;
        var source = originalText ?? string.Empty;
        var offset = source.IndexOf(BaseMarkerPrefix, StringComparison.Ordinal);
        while (offset >= 0)
        {
            var end = source.IndexOf(MarkerSuffix, offset + BaseMarkerPrefix.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                return false;
            }

            var next = end + MarkerSuffix.Length;
            var marker = source[offset..next];
            var position = remaining.IndexOf(marker, StringComparison.Ordinal);
            if (position < 0)
            {
                return false;
            }

            remaining = remaining.Remove(position, marker.Length);
            offset = source.IndexOf(BaseMarkerPrefix, next, StringComparison.Ordinal);
        }

        return !remaining.Contains(BaseMarkerPrefix, StringComparison.Ordinal);
    }

    /// <summary>Checks the reviewer's exact target phrase using the same boundaries as the original line.</summary>
    internal static bool ContainsWholeTerm(string text, string term)
    {
        if (string.IsNullOrWhiteSpace(term))
        {
            return false;
        }

        var offset = text.IndexOf(term, StringComparison.Ordinal);
        while (offset >= 0)
        {
            if (IsWholeTermMatch(text, offset, term))
            {
                return true;
            }

            offset = text.IndexOf(term, offset + 1, StringComparison.Ordinal);
        }

        return false;
    }

    /// <summary>Enumerates non-overlapping whole terms, preferring the longest match and then file order.</summary>
    internal static IEnumerable<(int Offset, StructuredDialogueGlossaryEntry Entry)> FindMatches(
        string sourceText,
        IReadOnlyList<StructuredDialogueGlossaryEntry> glossaryEntries)
    {
        return FindCandidateMatches(sourceText, SelectCandidates(glossaryEntries, sourceText, null));
    }

    /// <summary>Sorts only potential matches, sharing the filtered list across both fields.</summary>
    private static StructuredDialogueGlossaryEntry[] SelectCandidates(
        IReadOnlyList<StructuredDialogueGlossaryEntry> glossaryEntries, string sourceText, string? speakerName)
    {
        return glossaryEntries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.SourceText) && !string.IsNullOrWhiteSpace(entry.TargetText) &&
                (sourceText.Contains(entry.SourceText, StringComparison.Ordinal) ||
                 speakerName?.Contains(entry.SourceText, StringComparison.Ordinal) == true))
            .OrderByDescending(static entry => entry.SourceText.Length)
            .ToArray();
    }

    /// <summary>Applies whole-term boundaries and resolves overlaps in a single field.</summary>
    private static IEnumerable<(int Offset, StructuredDialogueGlossaryEntry Entry)> FindCandidateMatches(
        string sourceText, StructuredDialogueGlossaryEntry[] candidates)
    {
        if (candidates.Length == 0)
        {
            yield break;
        }

        for (var cursor = 0; cursor < sourceText.Length; cursor++)
        {
            foreach (var candidate in candidates)
            {
                var term = candidate.SourceText;
                if (!sourceText.AsSpan(cursor).StartsWith(term, StringComparison.Ordinal) ||
                    !IsWholeTermMatch(sourceText, cursor, term))
                {
                    continue;
                }

                yield return (cursor, candidate);
                cursor += term.Length - 1;
                break;
            }
        }
    }

    /// <summary>
    ///     Determines whether a matching glossary term stays outside unrelated
    ///     larger words.
    /// </summary>
    /// <param name="sourceText">The current source text.</param>
    /// <param name="cursor">The match cursor.</param>
    /// <param name="sourceTerm">The matched glossary term.</param>
    /// <returns><see langword="true"/> when the match is safe to protect.</returns>
    private static bool IsWholeTermMatch(
        string sourceText,
        int cursor,
        string sourceTerm)
    {
        var requiresLeadingBoundary = IsWordLike(sourceTerm[0]);
        var requiresTrailingBoundary = IsWordLike(sourceTerm[^1]);

        if (requiresLeadingBoundary &&
            cursor > 0 &&
            IsWordLike(sourceText[cursor - 1]))
        {
            return false;
        }

        var trailingIndex = cursor + sourceTerm.Length;
        if (requiresTrailingBoundary &&
            trailingIndex < sourceText.Length &&
            IsWordLike(sourceText[trailingIndex]))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    ///     Determines whether one character should participate in whole-term
    ///     boundary checks.
    /// </summary>
    /// <param name="value">The character to inspect.</param>
    /// <returns><see langword="true"/> when the character is word-like.</returns>
    private static bool IsWordLike(char value)
    {
        // Kana, ideographs and Hangul can abut names, particles and other terms without a space.
        if (value is >= '\u3040' and <= '\u30ff' or >= '\u31f0' and <= '\u31ff' or
            >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or
            >= '\uac00' and <= '\ud7a3' or >= '\uf900' and <= '\ufaff' or
            >= '\uff66' and <= '\uff9f')
        {
            return false;
        }

        return char.IsLetterOrDigit(value) || value == '_' ||
            char.GetUnicodeCategory(value) is System.Globalization.UnicodeCategory.NonSpacingMark or
                System.Globalization.UnicodeCategory.SpacingCombiningMark;
    }

    /// <summary>
    ///     Chooses a deterministic marker prefix that does not already appear in
    ///     the current source text.
    /// </summary>
    /// <param name="sourceText">The current source text.</param>
    /// <returns>The unique marker prefix for this request.</returns>
    private static string ResolveMarkerPrefix(string sourceText)
    {
        for (var nonce = 0; ; nonce++)
        {
            var candidate = $"{BaseMarkerPrefix}{nonce}_";
            if (!sourceText.Contains(candidate, StringComparison.Ordinal))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    ///     Builds one deterministic marker from the chosen prefix and
    ///     occurrence order.
    /// </summary>
    /// <param name="markerPrefix">The chosen request marker prefix.</param>
    /// <param name="occurrenceIndex">The protected occurrence index.</param>
    /// <returns>The marker text.</returns>
    private static string BuildMarker(
        string markerPrefix,
        int occurrenceIndex)
    {
        return $"{markerPrefix}{occurrenceIndex:D4}{MarkerSuffix}";
    }

    /// <summary>
    ///     Counts exact ordinal occurrences of one marker in one provider
    ///     response string.
    /// </summary>
    /// <param name="translatedText">The provider response text.</param>
    /// <param name="marker">The exact marker to count.</param>
    /// <returns>The occurrence count.</returns>
    private static int CountOccurrences(
        string translatedText,
        string marker)
    {
        if (string.IsNullOrEmpty(translatedText) ||
            string.IsNullOrEmpty(marker))
        {
            return 0;
        }

        var count = 0;
        var searchStart = 0;
        while (searchStart < translatedText.Length)
        {
            var markerIndex = translatedText.IndexOf(
                marker,
                searchStart,
                StringComparison.Ordinal);
            if (markerIndex < 0)
            {
                break;
            }

            count++;
            searchStart = markerIndex + marker.Length;
        }

        return count;
    }
}
