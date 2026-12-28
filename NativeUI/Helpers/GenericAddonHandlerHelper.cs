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
  /// <param name="translatorResolution">The captured translator for this operation.</param>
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
    var fields = atkValues.Select(pair => new TranslationField($"a{pair.Key}", pair.Value))
        .Concat(stringArray.Select(pair => new TranslationField($"s{pair.Key}", pair.Value)))
        .Concat(textNodes.Select(pair => new TranslationField($"t{pair.Key}", pair.Value)));
    var builder = new StringBuilder();
    var chunk = new Dictionary<string, string>(StringComparer.Ordinal);
    var translated = new Dictionary<string, string>(StringComparer.Ordinal);

    foreach (var field in fields)
    {
      // Literal separators cannot be represented safely by this batch format.
      var length = field.Name.Length + 1 + field.Text.Length;
      if (length > MaxChunkLength || field.Name.Contains('|') || field.Text.Contains('|'))
      {
        continue;
      }

      if (builder.Length > 0 && builder.Length + 1 + length > MaxChunkLength)
      {
        await TranslateChunkAsync();
        builder.Clear();
        chunk.Clear();
      }

      if (builder.Length > 0)
      {
        builder.Append('|');
      }

      builder.Append(field.Name).Append('|').Append(field.Text);
      chunk.Add(field.Name, field.Text);
    }

    if (builder.Length > 0)
    {
      await TranslateChunkAsync();
    }

    var atk = new SortedDictionary<int, string>();
    var array = new SortedDictionary<int, string>();
    var nodes = new SortedDictionary<string, string>(StringComparer.Ordinal);
    var changed = false;
    if (!await CompleteAsync('a', originalAtkSnapshot, atk) ||
        !await CompleteAsync('s', originalArraySnapshot, array) ||
        !await CompleteAsync('t', originalTextNodeSnapshot, nodes) ||
        !changed)
    {
      return null;
    }

    return new DbFirstGameWindowPayload(atk, array, nodes);

    /// <summary>Accepts only unambiguous translations belonging to this chunk.</summary>
    async Task TranslateChunkAsync()
    {
      var response = await service.TranslateAcceptedTextAsync(
          builder.ToString(), sourceLanguage, targetLanguage, translatorResolution);
      if (response == null)
      {
        return;
      }

      var parts = response.Split('|');
      if (parts.Length % 2 != 0)
      {
        return;
      }

      var seen = new HashSet<string>(StringComparer.Ordinal);
      for (var i = 0; i < parts.Length; i += 2)
      {
        var key = parts[i];
        if (!chunk.TryGetValue(key, out var original))
        {
          continue;
        }

        if (!seen.Add(key))
        {
          translated.Remove(key);
          continue;
        }

        var value = parts[i + 1];
        if (TranslationResultGuard.IsPersistableTranslation(value) &&
            !string.Equals(value.Trim(), original.Trim(), StringComparison.Ordinal))
        {
          translated.Add(key, value);
        }
      }
    }

    /// <summary>Fills snapshot keys only, preserving accepted labels that legitimately stay unchanged.</summary>
    async Task<bool> CompleteAsync<TKey>(
        char prefix,
        IReadOnlyDictionary<TKey, string> snapshot,
        SortedDictionary<TKey, string> destination)
        where TKey : notnull
    {
      foreach (var (key, original) in snapshot)
      {
        if (!translated.TryGetValue($"{prefix}{key}", out var value))
        {
          value = await service.TranslateAcceptedTextAsync(
              original, sourceLanguage, targetLanguage, translatorResolution);
          if (string.IsNullOrWhiteSpace(value))
          {
            return false;
          }
        }

        destination.Add(key, value);
        changed |= !string.Equals(value.Trim(), original.Trim(), StringComparison.Ordinal);
      }

      return true;
    }
  }
}
