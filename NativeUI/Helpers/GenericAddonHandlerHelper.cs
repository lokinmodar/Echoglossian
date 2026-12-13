// <copyright file="GenericAddonHandlerHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.NativeUI.AddonHandlers.Common;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Helper for performing async translation logic outside unsafe context.
/// </summary>
public static class GenericAddonHandlerHelper
{
  private const int MaxChunkLength = 4000;

  /// <summary>
  /// Performs async translation for one DB-first payload without persisting it.
  /// </summary>
  /// <param name="atkValues">The ATK values to translate.</param>
  /// <param name="stringArray">The StringArrayData values to translate.</param>
  /// <param name="textNodes">The text-node values to translate.</param>
  /// <param name="originalAtkSnapshot">The original ATK snapshot.</param>
  /// <param name="originalArraySnapshot">The original StringArray snapshot.</param>
  /// <param name="originalTextNodeSnapshot">The original text-node snapshot.</param>
  /// <param name="sourceLanguage">The source language.</param>
  /// <param name="targetLanguage">The target language.</param>
  /// <param name="service">The translation service.</param>
  /// <returns>
  /// One translated payload when coverage is complete; otherwise
  /// <see langword="null" />.
  /// </returns>
  internal static async Task<DbFirstGameWindowPayload?> TranslatePayloadAsync(
      IReadOnlyDictionary<int, string> atkValues,
      IReadOnlyDictionary<int, string> stringArray,
      IReadOnlyDictionary<string, string> textNodes,
      IReadOnlyDictionary<int, string> originalAtkSnapshot,
      IReadOnlyDictionary<int, string> originalArraySnapshot,
      IReadOnlyDictionary<string, string> originalTextNodeSnapshot,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationService service,
      TranslationService.TranslatorResolution? translatorResolution = null)
  {
    var allPairs = new List<string>();
    allPairs.AddRange(atkValues.Select(kvp => $"a{kvp.Key}|{kvp.Value}"));
    allPairs.AddRange(stringArray.Select(kvp => $"s{kvp.Key}|{kvp.Value}"));
    allPairs.AddRange(textNodes.Select(kvp => $"t{kvp.Key}|{kvp.Value}"));

    var builder = new StringBuilder();
    var translatedMap = new Dictionary<string, string>();

    foreach (var pair in allPairs)
    {
      if (builder.Length + pair.Length + 1 > MaxChunkLength)
      {
        await TranslateAndMergeAsync(
            service,
            builder.ToString(),
            translatedMap,
            sourceLanguage,
            targetLanguage,
            translatorResolution);
        builder.Clear();
      }

      if (builder.Length > 0)
      {
        builder.Append('|');
      }

      builder.Append(pair);
    }

    if (builder.Length > 0)
    {
      await TranslateAndMergeAsync(
          service,
          builder.ToString(),
          translatedMap,
          sourceLanguage,
          targetLanguage,
          translatorResolution);
    }

    var updatedAtk = new Dictionary<int, string>();
    var updatedArray = new Dictionary<int, string>();
    var updatedTextNodes = new Dictionary<string, string>(
        StringComparer.Ordinal);

    foreach (var (key, val) in translatedMap)
    {
      if (key.StartsWith('a') && int.TryParse(key[1..], out var a))
      {
        updatedAtk[a] = val;
      }
      else if (key.StartsWith('s') && int.TryParse(key[1..], out var s))
      {
        updatedArray[s] = val;
      }
      else if (key.StartsWith('t'))
      {
        updatedTextNodes[key[1..]] = val;
      }
    }

    if (!HasCompleteTranslationCoverage(
            updatedAtk,
            updatedArray,
            updatedTextNodes,
            originalAtkSnapshot,
            originalArraySnapshot,
            originalTextNodeSnapshot))
    {
      await TranslateMissingEntriesIndividuallyAsync(
          service,
          updatedAtk,
          updatedArray,
          updatedTextNodes,
          originalAtkSnapshot,
          originalArraySnapshot,
          originalTextNodeSnapshot,
          sourceLanguage,
          targetLanguage,
          translatorResolution);
    }

    if (!HasCompleteTranslationCoverage(
            updatedAtk,
            updatedArray,
            updatedTextNodes,
            originalAtkSnapshot,
            originalArraySnapshot,
            originalTextNodeSnapshot))
    {
      return null;
    }

    return new DbFirstGameWindowPayload(
        new SortedDictionary<int, string>(updatedAtk),
        new SortedDictionary<int, string>(updatedArray),
        new SortedDictionary<string, string>(
            updatedTextNodes,
            StringComparer.Ordinal));
  }

  private static async Task TranslateAndMergeAsync(
      TranslationService service,
      string chunk,
      Dictionary<string, string> result,
      SourceClientLanguage sourceLanguage,
      string targetLang,
      TranslationService.TranslatorResolution? translatorResolution)
  {
    PluginRuntimeLog.Debug($"Translating chunk of length {chunk.Length} characters.");
    var translated = translatorResolution.HasValue
        ? await service.TranslateAsync(
            chunk,
            sourceLanguage,
            targetLang,
            TranslationSurfaceGroup.Default,
            translatorResolution.Value)
        : await service.TranslateAsync(chunk, sourceLanguage, targetLang);
    if (string.IsNullOrWhiteSpace(translated) ||
        string.Equals(
            translated,
            chunk,
            StringComparison.Ordinal))
    {
      return;
    }

    var parts = translated.Split('|');
    for (int i = 0; i < parts.Length - 1; i += 2)
    {
      var key = parts[i];
      var val = parts[i + 1];
      result[key] = val;
    }
  }

  private static bool HasCompleteTranslationCoverage(
      IReadOnlyDictionary<int, string> translatedAtkValues,
      IReadOnlyDictionary<int, string> translatedStringArrayValues,
      IReadOnlyDictionary<string, string> translatedTextNodes,
      IReadOnlyDictionary<int, string> originalAtkSnapshot,
      IReadOnlyDictionary<int, string> originalArraySnapshot,
      IReadOnlyDictionary<string, string> originalTextNodeSnapshot)
  {
    if (translatedAtkValues.Count == 0 &&
        translatedStringArrayValues.Count == 0 &&
        translatedTextNodes.Count == 0)
    {
      return false;
    }

    foreach (var key in originalAtkSnapshot.Keys)
    {
      if (!translatedAtkValues.ContainsKey(key))
      {
        return false;
      }
    }

    foreach (var key in originalArraySnapshot.Keys)
    {
      if (!translatedStringArrayValues.ContainsKey(key))
      {
        return false;
      }
    }

    foreach (var key in originalTextNodeSnapshot.Keys)
    {
      if (!translatedTextNodes.ContainsKey(key))
      {
        return false;
      }
    }

    return true;
  }

  /// <summary>
  ///     Translates any entries that were missing from the batched response one
  ///     by one so sparse parser failures do not discard an otherwise valid
  ///     payload.
  /// </summary>
  /// <param name="service">The translation service.</param>
  /// <param name="translatedAtkValues">The translated ATK values map to fill.</param>
  /// <param name="translatedStringArrayValues">
  ///     The translated StringArrayData map to fill.
  /// </param>
  /// <param name="originalAtkSnapshot">The original ATK snapshot.</param>
  /// <param name="originalArraySnapshot">The original StringArrayData snapshot.</param>
  /// <param name="sourceLanguage">The source language.</param>
  /// <param name="targetLanguage">The target language.</param>
  private static async Task TranslateMissingEntriesIndividuallyAsync(
      TranslationService service,
      IDictionary<int, string> translatedAtkValues,
      IDictionary<int, string> translatedStringArrayValues,
      IDictionary<string, string> translatedTextNodes,
      IReadOnlyDictionary<int, string> originalAtkSnapshot,
      IReadOnlyDictionary<int, string> originalArraySnapshot,
      IReadOnlyDictionary<string, string> originalTextNodeSnapshot,
      SourceClientLanguage sourceLanguage,
      string targetLanguage,
      TranslationService.TranslatorResolution? translatorResolution)
  {
    foreach (var (index, originalText) in originalAtkSnapshot)
    {
      if (translatedAtkValues.ContainsKey(index))
      {
        continue;
      }

      var translatedText = translatorResolution.HasValue
          ? await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage,
              TranslationSurfaceGroup.Default,
              translatorResolution.Value)
          : await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage);
      if (string.IsNullOrWhiteSpace(translatedText))
      {
        continue;
      }

      translatedAtkValues[index] = translatedText;
    }

    foreach (var (index, originalText) in originalArraySnapshot)
    {
      if (translatedStringArrayValues.ContainsKey(index))
      {
        continue;
      }

      var translatedText = translatorResolution.HasValue
          ? await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage,
              TranslationSurfaceGroup.Default,
              translatorResolution.Value)
          : await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage);
      if (string.IsNullOrWhiteSpace(translatedText))
      {
        continue;
      }

      translatedStringArrayValues[index] = translatedText;
    }

    foreach (var (key, originalText) in originalTextNodeSnapshot)
    {
      if (translatedTextNodes.ContainsKey(key))
      {
        continue;
      }

      var translatedText = translatorResolution.HasValue
          ? await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage,
              TranslationSurfaceGroup.Default,
              translatorResolution.Value)
          : await service.TranslateAsync(
              originalText,
              sourceLanguage,
              targetLanguage);
      if (string.IsNullOrWhiteSpace(translatedText))
      {
        continue;
      }

      translatedTextNodes[key] = translatedText;
    }
  }
}


