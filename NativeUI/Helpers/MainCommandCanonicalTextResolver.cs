// <copyright file="MainCommandCanonicalTextResolver.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Lumina.Text.ReadOnly;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Resolves canonical original and translated MainCommand labels from the
///     sheet-backed <see cref="MainCommandText" /> cache.
/// </summary>
public static class MainCommandCanonicalTextResolver
{
    internal const int FirstCategoryPayloadIndex = 3;
    internal const int LastCategoryPayloadIndex = 9;

    /// <summary>
    ///     Gets whether one live <c>_MainCommand</c> payload is fully covered
    ///     by the stable MainCommandCategory row-id mapping.
    /// </summary>
    /// <param name="sourceValues">The captured live payload.</param>
    /// <returns>
    ///     <see langword="true" /> when every captured index maps to one
    ///     MainCommandCategory row identifier; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public static bool IsCanonicalCategoryPayload(
        SortedDictionary<int, string> sourceValues)
    {
        return sourceValues.Count > 0 &&
               sourceValues.Keys.All(
                   static payloadIndex =>
                       TryMapCategoryId(payloadIndex, out _));
    }

    /// <summary>
    ///     Resolves translated <c>_MainCommand</c> category labels by the
    ///     payload index's stable MainCommandCategory row identifier.
    /// </summary>
    /// <param name="sourceValues">The live category labels.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="translatedValues">
    ///     Receives canonical translated labels and source fallbacks.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one category translation is
    ///     ready; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryResolveTranslatedCategoryIntMap(
        SortedDictionary<int, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<int, string> translatedValues)
        => TryResolveTranslatedCategoryIntMap(sourceValues, scope, gameVersion, out translatedValues, out _);

    /// <summary>Captures display text and checked native labels from the same revision and scope.</summary>
    internal static bool TryResolveTranslatedCategoryIntMap(
        SortedDictionary<int, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<int, string> translatedValues,
        out Dictionary<int, ReadOnlySeString>? formattedValues)
    {
        translatedValues = [];
        formattedValues = null;
        var translatedAny = false;
        var package = ReferenceTextCacheRegistry.ActivePackage;

        foreach (var (payloadIndex, liveText) in sourceValues)
        {
            if (!TryMapCategoryId(payloadIndex, out var categoryId))
            {
                translatedValues[payloadIndex] = liveText;
                continue;
            }

            var category = package?.Find(nameof(MainCommandCategoryText), categoryId, scope, gameVersion);
            var display = category?.Name?.Resolve();
            if ((category?.Name == null ? category?.Field.Name : display?.Text) is { } title)
            {
                if (display != null)
                {
                    (formattedValues ??= [])[payloadIndex] = display.Native;
                }

                translatedValues[payloadIndex] = title;
                translatedAny = true;
                continue;
            }

            var row = ReferenceTextCacheRegistry.MainCommandCategoryTexts
                .TryFindSourceIdentityMatch(
                    categoryId,
                    scope,
                    gameVersion);
            if (row == null)
            {
                translatedValues[payloadIndex] = liveText;
                continue;
            }

            var canonicalOriginal = string.IsNullOrWhiteSpace(row.OriginalName)
                ? liveText
                : row.OriginalName;
            if (string.IsNullOrWhiteSpace(row.TranslatedName))
            {
                translatedValues[payloadIndex] = canonicalOriginal;
                continue;
            }

            translatedValues[payloadIndex] = row.TranslatedName;
            translatedAny = true;
        }

        return translatedAny;
    }

    /// <summary>
    ///     Recovers original <c>_MainCommand</c> category labels by the
    ///     payload index's stable MainCommandCategory row identifier.
    /// </summary>
    /// <param name="sourceValues">The currently visible category labels.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="originalValues">
    ///     Receives canonical source labels and live fallbacks.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one canonical category source
    ///     row resolves; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryResolveOriginalCategoryIntMap(
        SortedDictionary<int, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<int, string> originalValues)
    {
        originalValues = [];
        var resolvedAny = false;
        var package = ReferenceTextCacheRegistry.ActivePackage;

        foreach (var (payloadIndex, liveText) in sourceValues)
        {
            if (!TryMapCategoryId(payloadIndex, out var categoryId))
            {
                originalValues[payloadIndex] = liveText;
                continue;
            }

            if (package?.Find(nameof(MainCommandCategoryText), categoryId, scope, gameVersion) is { } category)
            {
                originalValues[payloadIndex] = category.Original.Name;
                resolvedAny = true;
                continue;
            }

            var row = ReferenceTextCacheRegistry.MainCommandCategoryTexts
                .TryFindSourceIdentityMatch(
                    categoryId,
                    scope,
                    gameVersion);
            if (row == null || string.IsNullOrWhiteSpace(row.OriginalName))
            {
                originalValues[payloadIndex] = liveText;
                continue;
            }

            originalValues[payloadIndex] = row.OriginalName;
            resolvedAny = true;
        }

        return resolvedAny;
    }

    /// <summary>
    ///     Maps one <c>_MainCommand</c> category payload index to the stable
    ///     MainCommandCategory row identifier used by the native button.
    /// </summary>
    /// <param name="payloadIndex">The live ATK payload index.</param>
    /// <param name="categoryId">The mapped MainCommandCategory row identifier.</param>
    /// <returns>
    ///     <see langword="true" /> when the index belongs to a category
    ///     button; otherwise <see langword="false" />.
    /// </returns>
    internal static bool TryMapCategoryId(
        int payloadIndex,
        out uint categoryId)
    {
        if (payloadIndex < FirstCategoryPayloadIndex ||
            payloadIndex > LastCategoryPayloadIndex)
        {
            categoryId = 0;
            return false;
        }

        categoryId = (uint)(payloadIndex - FirstCategoryPayloadIndex + 1);
        return true;
    }

    /// <summary>
    ///     Tries to translate one integer-keyed MainCommand payload map from
    ///     canonical cache data.
    /// </summary>
    /// <param name="sourceValues">The original visible values.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="translatedValues">
    ///     Receives the translated values when any entry resolves.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one visible entry resolves to
    ///     a different translated value; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryResolveTranslatedIntMap(
        SortedDictionary<int, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<int, string> translatedValues)
    {
        translatedValues = [];
        var changed = false;

        foreach (var (key, originalText) in sourceValues)
        {
            var translatedText = ResolveTranslatedText(
                originalText,
                scope,
                gameVersion);
            if (!string.Equals(
                    translatedText,
                    originalText,
                    StringComparison.Ordinal))
            {
                changed = true;
            }

            translatedValues[key] = translatedText;
        }

        return changed;
    }

    /// <summary>
    ///     Tries to recover one canonical original integer-keyed MainCommand
    ///     payload map from visible translated values.
    /// </summary>
    /// <param name="sourceValues">The currently visible values.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="originalValues">
    ///     Receives the canonical original values when any entry resolves.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one visible entry resolves to
    ///     a different canonical original value; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public static bool TryResolveOriginalIntMap(
        SortedDictionary<int, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<int, string> originalValues)
    {
        originalValues = [];
        var changed = false;

        foreach (var (key, visibleText) in sourceValues)
        {
            var originalText = ResolveOriginalText(
                visibleText,
                scope,
                gameVersion);
            if (!string.Equals(
                    originalText,
                    visibleText,
                    StringComparison.Ordinal))
            {
                changed = true;
            }

            originalValues[key] = originalText;
        }

        return changed;
    }

    /// <summary>
    ///     Tries to translate one text-node MainCommand payload map from
    ///     canonical cache data.
    /// </summary>
    /// <param name="sourceValues">The original visible values.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="translatedValues">
    ///     Receives the translated values when any entry resolves.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one visible entry resolves to
    ///     a different translated value; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryResolveTranslatedTextMap(
        SortedDictionary<string, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<string, string> translatedValues)
    {
        translatedValues = new SortedDictionary<string, string>(
            StringComparer.Ordinal);
        var changed = false;

        foreach (var (key, originalText) in sourceValues)
        {
            var translatedText = ResolveTranslatedText(
                originalText,
                scope,
                gameVersion);
            if (!string.Equals(
                    translatedText,
                    originalText,
                    StringComparison.Ordinal))
            {
                changed = true;
            }

            translatedValues[key] = translatedText;
        }

        return changed;
    }

    /// <summary>
    ///     Tries to recover one canonical original text-node MainCommand
    ///     payload map from visible translated values.
    /// </summary>
    /// <param name="sourceValues">The currently visible values.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="originalValues">
    ///     Receives the canonical original values when any entry resolves.
    /// </param>
    /// <returns>
    ///     <see langword="true" /> when at least one visible entry resolves to
    ///     a different canonical original value; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public static bool TryResolveOriginalTextMap(
        SortedDictionary<string, string> sourceValues,
        TranslationReuseScope scope,
        string? gameVersion,
        out SortedDictionary<string, string> originalValues)
    {
        originalValues = new SortedDictionary<string, string>(
            StringComparer.Ordinal);
        var changed = false;

        foreach (var (key, visibleText) in sourceValues)
        {
            var originalText = ResolveOriginalText(
                visibleText,
                scope,
                gameVersion);
            if (!string.Equals(
                    originalText,
                    visibleText,
                    StringComparison.Ordinal))
            {
                changed = true;
            }

            originalValues[key] = originalText;
        }

        return changed;
    }

    /// <summary>
    ///     Resolves one translated MainCommand label from canonical cache,
    ///     falling back to the original text when no exact translation exists.
    /// </summary>
    /// <param name="originalText">The original visible text.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <returns>The translated text, or the original text.</returns>
    public static string ResolveTranslatedText(
        string originalText,
        TranslationReuseScope scope,
        string? gameVersion)
    {
        return ReferenceTextCacheRegistry.MainCommandTexts.TryFindTranslatedText(
            scope,
            gameVersion,
            originalText,
            out var translatedText)
            ? translatedText
            : originalText;
    }

    /// <summary>
    ///     Resolves one canonical original MainCommand label from canonical
    ///     cache, falling back to the visible text when no exact reverse match
    ///     exists.
    /// </summary>
    /// <param name="visibleText">The currently visible text.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <returns>The canonical original text, or the visible text.</returns>
    public static string ResolveOriginalText(
        string visibleText,
        TranslationReuseScope scope,
        string? gameVersion)
    {
        return ReferenceTextCacheRegistry.MainCommandTexts.TryFindOriginalText(
            scope,
            gameVersion,
            visibleText,
            out var originalText)
            ? originalText
            : visibleText;
    }
}
