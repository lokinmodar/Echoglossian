// <copyright file="DialogueGlossaryTermProtectorTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;

using FluentAssertions;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers deterministic dialogue glossary marker protection and restoration.
/// </summary>
public class DialogueGlossaryTermProtectorTests
{
    /// <summary>Only winning terms reach the model, even with overlapping, repeated and unrelated glossary rows.</summary>
    [Fact]
    public void Protect_CapturesDistinctWinningEntriesWithoutDroppingRepeatedMarkers()
    {
        var place = new StructuredDialogueGlossaryEntry("Gold Saucer", "Disco de Ouro", "place", "en", "pt");
        var guide = new StructuredDialogueGlossaryEntry("Guide", "Guia");
        var result = DialogueGlossaryTermProtector.Protect(
            "Guide, Gold Saucer or Gold Saucer?",
            [new("Gold", "Ouro"), place, new("Gold Saucer", "Other"), guide, new("Sea", "Mar")],
            "Guide");

        result.MatchedEntries.Should().Equal(guide, place);
        result.Occurrences.Should().HaveCount(3);
        DialogueGlossaryTermProtector.TryRestore(result.ProtectedText, result).RestoredText
            .Should().Be("Guia, Disco de Ouro or Disco de Ouro?");
    }

    /// <summary>A requested name can be the only field that uses the glossary and never adds a line marker.</summary>
    [Fact]
    public void Protect_MatchesRequestedSpeakerWithoutBodyTerms()
    {
        var guide = new StructuredDialogueGlossaryEntry("Guild Guide", "Guia da guilda");
        StructuredDialogueGlossaryEntry[] entries = [new("Guide", "Guia"), guide, new("Sea", "Mar")];

        var named = DialogueGlossaryTermProtector.Protect("Search here.", entries, "Guild Guide");
        var unnamed = DialogueGlossaryTermProtector.Protect("Search here.", entries);

        named.MatchedEntries.Should().Equal(guide);
        named.ProtectedText.Should().Be("Search here.");
        named.Occurrences.Should().BeEmpty();
        unnamed.MatchedEntries.Should().BeEmpty();
        DialogueGlossaryTermProtector.Protect("No terms.", entries).MatchedEntries.Should().BeEmpty();
    }

    /// <summary>Names next to Japanese particles, ideographs and Hangul are not space-delimited.</summary>
    [Theory]
    [InlineData("王女スフェーンを訪ねて。", "スフェーン", "王女Spheneを訪ねて。")]
    [InlineData("スフェーンはどこ？", "スフェーン", "Spheneはどこ？")]
    [InlineData("去见斯菲恩公主。", "斯菲恩", "去见Sphene公主。")]
    [InlineData("스펜은 어디에?", "스펜", "Sphene은 어디에?")]
    [InlineData("「Sphene」はどこ？", "Sphene", "「Sphene」はどこ？")]
    public void Protect_HandlesUnspacedTermsWithParticles(string source, string term, string expected)
    {
        var protection = DialogueGlossaryTermProtector.Protect(source, [new(term, "Sphene")]);

        Assert.Single(protection.Occurrences);
        Assert.Equal(expected, DialogueGlossaryTermProtector.TryRestore(protection.ProtectedText, protection).RestoredText);
    }

    /// <summary>Injected placeholders must never be displayed, including a different nonce or a truncated token.</summary>
    [Theory]
    [InlineData(false, "[[EGLO_GLOSS_5_0001]]")]
    [InlineData(true, "[[EGLO_GLOSS_5_0001]]")]
    [InlineData(true, "[[EGLO_GLOSS_1_")]
    public void TryRestore_RejectsUnexpectedMarkersWithOrWithoutMatches(bool match, string injected)
    {
        var protection = DialogueGlossaryTermProtector.Protect(match ? "Gold Saucer" : "Elsewhere", [new("Gold Saucer", "Disco de Ouro")]);

        var result = DialogueGlossaryTermProtector.TryRestore(protection.ProtectedText + " " + injected, protection);

        Assert.False(result.Succeeded);
        Assert.Equal("unexpected-marker", result.FailureReason);
    }

    /// <summary>Literal markers in the source are kept exactly once, independent of provider reordering.</summary>
    [Fact]
    public void TryRestore_PreservesOriginalMarkerWithoutAcceptingDuplicates()
    {
        const string literal = "[[EGLO_GLOSS_0_0000]]";
        var protection = DialogueGlossaryTermProtector.Protect(literal + " Gold Saucer", [new("Gold Saucer", "Disco de Ouro")]);
        var generated = Assert.Single(protection.Occurrences).Marker;

        Assert.NotEqual(literal, generated);
        var valid = DialogueGlossaryTermProtector.TryRestore(generated + " " + literal, protection);
        Assert.True(valid.Succeeded);
        Assert.Equal("Disco de Ouro " + literal, valid.RestoredText);
        Assert.False(DialogueGlossaryTermProtector.TryRestore(generated, protection).Succeeded);
        Assert.False(DialogueGlossaryTermProtector.TryRestore(generated + literal + literal, protection).Succeeded);
        Assert.Equal("duplicated-required-marker", DialogueGlossaryTermProtector.TryRestore(generated + generated + literal, protection).FailureReason);
    }

    /// <summary>
    ///     Ensures protection prefers the longest matching phrase and restores
    ///     each protected occurrence to the configured target text.
    /// </summary>
    [Fact]
    public void Protect_LongestMatchFirst_RestoresConfiguredTargets()
    {
        StructuredDialogueGlossaryEntry[] glossary =
        [
            new("Twin Adder", "Viper Order", null, null, null),
            new("The Order of the Twin Adder", "The Twin Serpent Order", null, null, null),
        ];

        var protection = DialogueGlossaryTermProtector.Protect(
            "The Order of the Twin Adder will brief every Twin Adder recruit.",
            glossary);

        protection.Occurrences.Should().HaveCount(2);
        protection.ProtectedText.Should().NotContain("The Order of the Twin Adder");
        protection.ProtectedText.Should().NotContain("Twin Adder recruit");

        var restoreResult = DialogueGlossaryTermProtector.TryRestore(
            protection.ProtectedText,
            protection);

        restoreResult.Succeeded.Should().BeTrue();
        restoreResult.RestoredText.Should().Be(
            "The Twin Serpent Order will brief every Viper Order recruit.");
    }

    /// <summary>
    ///     Ensures protection does not replace glossary terms embedded inside
    ///     larger unrelated words.
    /// </summary>
    [Fact]
    public void Protect_DoesNotReplaceInsideUnrelatedWords()
    {
        StructuredDialogueGlossaryEntry[] glossary =
        [
            new("Scions", "Scions [GLOSSARY-OK]", null, null, null),
        ];

        var protection = DialogueGlossaryTermProtector.Protect(
            "Scions and HyperScions remain distinct.",
            glossary);

        var restoreResult = DialogueGlossaryTermProtector.TryRestore(
            protection.ProtectedText,
            protection);

        restoreResult.Succeeded.Should().BeTrue();
        restoreResult.RestoredText.Should().Be(
            "Scions [GLOSSARY-OK] and HyperScions remain distinct.");
    }

    /// <summary>
    ///     Ensures restoration rejects provider output that removes a required
    ///     protected marker.
    /// </summary>
    [Fact]
    public void TryRestore_MissingMarker_FailsWithStableReason()
    {
        StructuredDialogueGlossaryEntry[] glossary =
        [
            new("Triple Triad", "Triple Triad [GLOSSARY-OK]", null, null, null),
        ];

        var protection = DialogueGlossaryTermProtector.Protect(
            "Triple Triad is popular here.",
            glossary);

        var restoreResult = DialogueGlossaryTermProtector.TryRestore(
            "This provider removed the marker entirely.",
            protection);

        restoreResult.Succeeded.Should().BeFalse();
        restoreResult.FailureReason.Should().Be("missing-required-marker");
    }
}
