// <copyright file="OutputGlossaryMatcherTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Exercises local glossary matching against unmodified provider output.
/// </summary>
public class OutputGlossaryMatcherTests
{
  /// <summary>
  ///     An explicit output variant overrides the source literal. Only
  ///     occurrences from the original text can trigger another rule.
  /// </summary>
  [Fact]
  public void Apply_ShouldMatchOnlyOriginalOutput()
  {
    var matcher = new OutputGlossaryMatcher(
      [
        new("Crystal", "Aetheryte") { OutputMatch = "aether crystal" },
        new("Aetheryte", "Portal"),
      ]);

    matcher.Apply("Crystal, aether crystal, Aetheryte, aether crystal.")
      .Should().Be("Crystal, Aetheryte, Portal, Aetheryte.");
  }

  /// <summary>
  ///     A later, longer phrase wins, allowing a shorter non-overlapping
  ///     term to remain applicable at the original starting position.
  /// </summary>
  [Fact]
  public void Apply_ShouldPreferLongestOverlappingPhrase()
  {
    var matcher = new OutputGlossaryMatcher(
      [
        new("the aether", "loser"),
        new("the", "o"),
        new("crystal", "cristal"),
        new("aether crystal", "Aetheryte"),
      ]);

    matcher.Apply("the aether crystal, crystal").Should().Be("o Aetheryte, cristal");
  }

  /// <summary>
  ///     Equal length matches prefer the first occurrence and then file order.
  /// </summary>
  [Fact]
  public void Apply_ShouldResolveTiesDeterministically()
  {
    var matcher = new OutputGlossaryMatcher(
      [
        new("B C", "later"),
        new("A B", "first"),
        new("A B", "second"),
      ]);

    matcher.Apply("A B C").Should().Be("first C");
  }

  /// <summary>
  ///     Terms and replacements are literals even when they contain
  ///     regular expression metacharacters.
  /// </summary>
  [Fact]
  public void Apply_ShouldPreservePunctuationAndCase()
  {
    var matcher = new OutputGlossaryMatcher([new("A.B", "$1")]);

    matcher.Apply("(A.B), A-B, a.b, A.B!").Should().Be("($1), A-B, a.b, $1!");
  }

  /// <summary>
  ///     Replacement text must not terminate a native string or start a payload.
  /// </summary>
  [Fact]
  public void Apply_ShouldRejectNativeControlBytes()
  {
    var matcher = new OutputGlossaryMatcher(
      [
        new("A", "a\0b"),
        new("B", "b\u0002c"),
        new("C", "c\u0003d"),
        new("D", "safe"),
      ]);

    matcher.Apply("A B C D").Should().Be("A B C safe");
  }

  /// <summary>
  ///     Checks word boundaries on both sides of each candidate, including
  ///     supplementary characters and decomposed accents.
  /// </summary>
  [Fact]
  public void Apply_ShouldKeepUnmatchedWordsIntact()
  {
    const string text = "ÉGate Gate2 Gate_ Gate\u0301 𠮷Gate Gate𠮷 Gates";
    var matcher = new OutputGlossaryMatcher([new("Gate", "Portal")]);

    matcher.Apply(text).Should().BeSameAs(text);
    matcher.Apply(string.Empty).Should().BeEmpty();
    new OutputGlossaryMatcher([]).Apply("Gate").Should().Be("Gate");
  }
}
