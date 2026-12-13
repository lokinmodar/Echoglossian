// <copyright file="HindiTalkProbeSample.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
namespace Echoglossian.NativeUI.Helpers;

/// <summary>The bounded sample and its internal glyph lookup keys for the Debug Talk probe.</summary>
internal static unsafe class HindiTalkProbeSample
{
  internal const int LanguageId = 43;
  internal const string Text = "कृपया किताब खोलिए.\nशिक्षक ने प्रश्न पूछा. \uE03C";

  /// <summary>Keeps authored line breaks while suspending the game's wrapping and node sizing.</summary>
  /// <param name="flags">The text node's current flags.</param>
  /// <returns>The flags to use while displaying the fixed sample.</returns>
  internal static TextFlags GetExplicitLineFlags(TextFlags flags)
  {
    return (flags & ~(TextFlags.WordWrap | TextFlags.AutoAdjustNodeSize | TextFlags.Ellipsis)) |
        TextFlags.MultiLine;
  }

  /// <summary>Releases the flags changed by the sample, preserving other live node flags.</summary>
  /// <param name="original">The flags before the sample was applied.</param>
  /// <param name="live">The flags on the current node.</param>
  /// <returns>The flags to use after the probe ends.</returns>
  internal static TextFlags RestoreTextFlags(TextFlags original, TextFlags live)
  {
    var changed = original ^ GetExplicitLineFlags(original);
    return (live & ~changed) | (original & changed);
  }

  /// <summary>Gets the shaped words. Noncharacters serve only as internal atlas keys.</summary>
  internal static IReadOnlyList<Word> Words { get; } = Text
      .Split([' ', '\n', '.'], StringSplitOptions.RemoveEmptyEntries)
      .Where(word => word[0] is >= '\u0900' and <= '\u097F')
      .Distinct(StringComparer.Ordinal)
      .Select((word, index) => new Word(
          word,
          Encoding.UTF8.GetBytes(word),
          NativeFontFace.ToKey(new Rune(word[0])),
          new Rune(0xFDD0 + index)))
      .ToArray();

  /// <summary>Matches a complete sample word without reading past the terminating byte.</summary>
  /// <param name="text">The game's UTF-8 cursor.</param>
  /// <param name="baseKey">The first scalar's packed UTF-8 key.</param>
  /// <param name="baseLength">The game's width of the initial scalar in bytes.</param>
  /// <param name="key">The internal key of the positioned word.</param>
  /// <returns>The number of additional bytes to advance after the native layout succeeds.</returns>
  internal static int MatchWord(byte* text, uint baseKey, int baseLength, out uint key)
  {
    key = 0;
    foreach (var word in Words)
    {
      if (word.InitialKey != baseKey)
      {
        continue;
      }

      var index = baseLength;
      while (index < word.Utf8.Length && text[index] == word.Utf8[index])
      {
        index++;
      }

      if (index == word.Utf8.Length && text[index] is 0 or (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'.')
      {
        key = NativeFontFace.ToKey(word.Glyph);
        return index - baseLength;
      }
    }

    return 0;
  }

  /// <summary>Stores a sample word and its match keys.</summary>
  /// <param name="Text">The original Hindi word.</param>
  /// <param name="Utf8">Its UTF-8 bytes.</param>
  /// <param name="InitialKey">Its first packed UTF-8 scalar.</param>
  /// <param name="Glyph">The internal rasterized glyph key.</param>
  internal sealed record Word(string Text, byte[] Utf8, uint InitialKey, Rune Glyph);
}
#endif
