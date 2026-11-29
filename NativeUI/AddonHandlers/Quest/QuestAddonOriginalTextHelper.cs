// <copyright file="QuestAddonOriginalTextHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Resolves whether a quest-addon row should keep using the previously
///     captured original text or switch to the currently visible text.
/// </summary>
internal static class QuestAddonOriginalTextHelper
{
  /// <summary>
  ///     Builds an exact translated-to-original lookup while excluding
  ///     unchanged and ambiguous translated values.
  /// </summary>
  /// <param name="previousTexts">
  ///     Previously applied original and translated display-text pairs.
  /// </param>
  /// <returns>
  ///     Unique translated display texts mapped to their original source text.
  /// </returns>
  public static IReadOnlyDictionary<string, string>
      BuildUniqueTranslatedTextLookup(
          IEnumerable<(
              string OriginalText,
              string TranslatedDisplayText)> previousTexts)
  {
    ArgumentNullException.ThrowIfNull(previousTexts);

    var originalTextByTranslatedText = new Dictionary<string, string>(
        StringComparer.Ordinal);
    var ambiguousTranslatedTexts = new HashSet<string>(StringComparer.Ordinal);
    foreach (var (originalText, translatedDisplayText) in previousTexts)
    {
      if (string.IsNullOrWhiteSpace(originalText) ||
          string.IsNullOrWhiteSpace(translatedDisplayText) ||
          string.Equals(
              originalText,
              translatedDisplayText,
              StringComparison.Ordinal) ||
          ambiguousTranslatedTexts.Contains(translatedDisplayText))
      {
        continue;
      }

      if (!originalTextByTranslatedText.TryGetValue(
              translatedDisplayText,
              out var existingOriginalText))
      {
        originalTextByTranslatedText[translatedDisplayText] = originalText;
        continue;
      }

      if (!string.Equals(
              existingOriginalText,
              originalText,
              StringComparison.Ordinal))
      {
        originalTextByTranslatedText.Remove(translatedDisplayText);
        ambiguousTranslatedTexts.Add(translatedDisplayText);
      }
    }

    return originalTextByTranslatedText;
  }

  /// <summary>
  ///     Resolves the original text for a visible quest-addon row while
  ///     allowing stable recovery from previously applied translated text.
  /// </summary>
  /// <param name="visibleText">The text currently visible in the addon.</param>
  /// <param name="previousOriginalText">The last captured original text.</param>
  /// <param name="previousTranslatedDisplayText">
  ///     The translated text exactly as it would have been written into the
  ///     native UI for the previous row state.
  /// </param>
  /// <returns>
  ///     The original source text that should back the current visible row.
  /// </returns>
  public static string ResolveOriginalVisibleText(
      string visibleText,
      string? previousOriginalText,
      string? previousTranslatedDisplayText)
  {
    if (string.IsNullOrWhiteSpace(previousOriginalText))
    {
      return visibleText;
    }

    if (string.Equals(
            visibleText,
            previousOriginalText,
            StringComparison.Ordinal))
    {
      return previousOriginalText;
    }

    if (!string.IsNullOrWhiteSpace(previousTranslatedDisplayText) &&
        string.Equals(
            visibleText,
            previousTranslatedDisplayText,
            StringComparison.Ordinal))
    {
      return previousOriginalText;
    }

    return visibleText;
  }

  /// <summary>
  ///     Resolves original text after a native row has been recreated or moved
  ///     and its stable identity is no longer available.
  /// </summary>
  /// <param name="visibleText">The text currently visible in the addon.</param>
  /// <param name="originalTextByTranslatedText">
  ///     Unique exact translated display texts mapped to their source text.
  /// </param>
  /// <returns>
  ///     The recovered original source text, or the visible text when the
  ///     previous plugin-owned translation cannot be identified uniquely.
  /// </returns>
  public static string ResolveOriginalVisibleText(
      string visibleText,
      IReadOnlyDictionary<string, string> originalTextByTranslatedText)
  {
    ArgumentNullException.ThrowIfNull(originalTextByTranslatedText);

    return originalTextByTranslatedText.TryGetValue(
        visibleText,
        out var originalText)
        ? originalText
        : visibleText;
  }
}
