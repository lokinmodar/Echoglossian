// <copyright file="OutputGlossaryMatcher.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text;

namespace Echoglossian.Translators.Helpers;

/// <summary>
///     Applies language-filtered glossary rows to original provider output.
/// </summary>
internal sealed class OutputGlossaryMatcher
{
  private readonly Dictionary<char, List<(string Term, string Target)>> rules = [];

  /// <summary>
  ///     Initializes a new instance of the <see cref="OutputGlossaryMatcher"/> class.
  /// </summary>
  /// <param name="entries">The applicable glossary rows in file order.</param>
  public OutputGlossaryMatcher(IReadOnlyList<StructuredDialogueGlossaryEntry> entries)
  {
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (var entry in entries)
    {
      var term = entry.OutputMatch ?? entry.SourceText;
      // Do not insert terminators or SeString payload delimiters into native text.
      if (string.IsNullOrWhiteSpace(term) ||
        string.IsNullOrWhiteSpace(entry.TargetText) ||
        entry.TargetText.AsSpan().ContainsAny('\0', '\u0002', '\u0003') ||
        !seen.Add(term))
      {
        continue;
      }

      if (!this.rules.TryGetValue(term[0], out var candidates))
      {
        candidates = [];
        this.rules.Add(term[0], candidates);
      }

      candidates.Add((term, entry.TargetText));
    }
  }

  /// <summary>
  ///     Resolves overlapping phrases by length, then position. Inserted
  ///     translations are never scanned for additional matches.
  /// </summary>
  /// <param name="text">The unmodified translation.</param>
  /// <returns>The text to display.</returns>
  public string Apply(string text)
  {
    List<(int Start, int Length, string Target)>? matches = null;
    for (var start = 0; start < text.Length; start++)
    {
      if (!this.rules.TryGetValue(text[start], out var candidates))
      {
        continue;
      }

      foreach (var (term, target) in candidates)
      {
        if (text.AsSpan(start).StartsWith(term, StringComparison.Ordinal) &&
          IsBoundary(text, start) &&
          IsBoundary(text, start + term.Length))
        {
          matches ??= [];
          matches.Add((start, term.Length, target));
        }
      }
    }

    if (matches == null)
    {
      return text;
    }

    // A longer phrase can begin inside a shorter match found earlier.
    var occupied = new bool[text.Length];
    var accepted = new List<(int Start, int Length, string Target)>();
    foreach (var match in matches.OrderByDescending(static match => match.Length))
    {
      var range = occupied.AsSpan(match.Start, match.Length);
      if (range.Contains(true))
      {
        continue;
      }

      range.Fill(true);
      accepted.Add(match);
    }

    var result = new StringBuilder(text.Length);
    var cursor = 0;
    foreach (var match in accepted.OrderBy(static match => match.Start))
    {
      result.Append(text, cursor, match.Start - cursor);
      result.Append(match.Target);
      cursor = match.Start + match.Length;
    }

    return result.Append(text, cursor, text.Length - cursor).ToString();
  }

  /// <summary>
  ///     Checks that a candidate does not start or end inside a word.
  /// </summary>
  /// <param name="text">The original translation.</param>
  /// <param name="index">The position between two characters.</param>
  /// <returns>Whether this is a valid boundary.</returns>
  private static bool IsBoundary(string text, int index)
  {
    return index == 0 || index == text.Length ||
      !IsWordCharacter(text, index - 1) || !IsWordCharacter(text, index);
  }

  /// <summary>
  ///     Keeps matches from splitting a word, including letters outside the
  ///     basic multilingual plane and accents written as combining marks.
  /// </summary>
  /// <param name="text">The original translation.</param>
  /// <param name="index">Either UTF-16 unit of the character to inspect.</param>
  /// <returns>Whether this character continues a word.</returns>
  private static bool IsWordCharacter(string text, int index)
  {
    if (index > 0 && char.IsSurrogatePair(text, index - 1))
    {
      index--;
    }

    return char.IsLetterOrDigit(text, index) ||
      CharUnicodeInfo.GetUnicodeCategory(text, index) is
        UnicodeCategory.ConnectorPunctuation or
        UnicodeCategory.NonSpacingMark or
        UnicodeCategory.SpacingCombiningMark or
        UnicodeCategory.EnclosingMark;
  }
}
