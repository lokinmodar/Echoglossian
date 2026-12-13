// <copyright file="QuestTooltipTextHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Identifies quest-marker Tooltip text without treating its level prefix
///     as part of the canonical quest title.
/// </summary>
internal static class QuestTooltipTextHelper
{
    private const int MaximumLevelPrefixLength = 16;

    /// <summary>
    ///     Tries to split one normalized Tooltip string into its visual level
    ///     prefix and a quest title confirmed by the active Lumina quest sheet.
    /// </summary>
    /// <param name="sourceText">The game-owned Tooltip text.</param>
    /// <param name="resolveQuestId">
    ///     Resolves one candidate canonical quest title to its sheet row id.
    /// </param>
    /// <param name="marker">Receives the resolved marker identity.</param>
    /// <returns>
    ///     <see langword="true" /> when the text is a level-prefixed quest
    ///     marker; otherwise <see langword="false" />.
    /// </returns>
    internal static bool TryResolveMarker(
        string? sourceText,
        Func<string, string?> resolveQuestId,
        out QuestTooltipMarker marker)
    {
        ArgumentNullException.ThrowIfNull(resolveQuestId);
        marker = default;

        var normalizedText = TooltipTextNormalizationHelper.NormalizeForCapture(
            sourceText);
        if (normalizedText.Length == 0 || normalizedText.Contains('\n'))
        {
            return false;
        }

        for (var separatorIndex = normalizedText.IndexOf(' ');
             separatorIndex >= 0;
             separatorIndex = normalizedText.IndexOf(' ', separatorIndex + 1))
        {
            var candidateStart = separatorIndex + 1;
            while (candidateStart < normalizedText.Length &&
                   normalizedText[candidateStart] == ' ')
            {
                candidateStart++;
            }

            if (candidateStart >= normalizedText.Length)
            {
                break;
            }

            var prefix = normalizedText[..candidateStart].TrimEnd();
            if (prefix.Length == 0 ||
                prefix.Length > MaximumLevelPrefixLength ||
                !IsLevelPrefix(prefix))
            {
                continue;
            }

            var questName = normalizedText[candidateStart..].Trim();
            var questId = resolveQuestId(questName)?.Trim();
            if (string.IsNullOrWhiteSpace(questId))
            {
                continue;
            }

            marker = new QuestTooltipMarker(prefix, questName, questId);
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Checks the compact label-plus-number shape used by native quest
    ///     marker level prefixes without hard-coding one client language.
    /// </summary>
    /// <param name="prefix">The candidate prefix.</param>
    /// <returns><see langword="true" /> when the prefix has the expected shape.</returns>
    private static bool IsLevelPrefix(string prefix)
    {
        var segments = prefix.Split(
            ' ',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length == 2 &&
               segments[0].Any(char.IsLetter) &&
               segments[1].Any(char.IsDigit);
    }

    /// <summary>
    ///     Rebuilds the visible Tooltip text with its game-owned level prefix
    ///     and the committed canonical quest-title translation.
    /// </summary>
    /// <param name="marker">The resolved marker identity.</param>
    /// <param name="translatedQuestName">The committed translated quest title.</param>
    /// <returns>The presentation text for the native Tooltip node.</returns>
    internal static string BuildTranslatedText(
        QuestTooltipMarker marker,
        string translatedQuestName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(translatedQuestName);
        return $"{marker.LevelPrefix} {translatedQuestName.Trim()}";
    }
}

/// <summary>
///     Describes one quest marker resolved from native Tooltip presentation.
/// </summary>
/// <param name="LevelPrefix">The game-owned visual level prefix.</param>
/// <param name="QuestName">The canonical source quest title.</param>
/// <param name="QuestId">The canonical Lumina quest row id.</param>
internal readonly record struct QuestTooltipMarker(
    string LevelPrefix,
    string QuestName,
    string QuestId);

/// <summary>
///     Represents cache-first canonical quest-title resolution for one Tooltip
///     text value.
/// </summary>
/// <param name="IsQuestMarker">
///     Whether the source was confirmed as a level-prefixed quest marker.
/// </param>
/// <param name="TranslatedText">
///     The rebuilt translated text when a committed QuestPlate projection is
///     ready; otherwise <see langword="null" />.
/// </param>
/// <param name="AllowsGenericFallback">Whether the canonical lookup completed without a usable title.</param>
internal readonly record struct QuestTooltipTextResolution(
    bool IsQuestMarker,
    string? TranslatedText,
    bool AllowsGenericFallback = false)
{
    /// <summary>Gets a result for text that is not a quest marker.</summary>
    internal static QuestTooltipTextResolution NotQuestMarker => new(false, null);

    /// <summary>Gets a result for a recognized marker awaiting its committed row.</summary>
    internal static QuestTooltipTextResolution Pending => new(true, null);

    /// <summary>Gets a result for a quest marker with no translated canonical title.</summary>
    internal static QuestTooltipTextResolution Missing => new(true, null, true);

    /// <summary>Creates a resolved canonical quest-marker result.</summary>
    /// <param name="translatedText">The translated presentation text.</param>
    /// <returns>The resolved result.</returns>
    internal static QuestTooltipTextResolution Resolved(string translatedText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(translatedText);
        return new QuestTooltipTextResolution(true, translatedText);
    }
}
