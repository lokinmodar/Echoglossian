// <copyright file="TooltipSemanticLineHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.Helpers;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers semantic line preservation for the dedicated Tooltip addon.
/// </summary>
public sealed class TooltipSemanticLineHelperTests
{
    /// <summary>
    ///     Ensures Tooltip translation can flatten semantic lines for provider
    ///     translation and rebuild them afterward without losing the original
    ///     line boundaries.
    /// </summary>
    [Fact]
    public void FlattenAndRebuildTranslatedTextNodes_PreservesSemanticLineBreaks()
    {
        var originalTextNodes = new SortedDictionary<string, string>(
            new Dictionary<string, string>
            {
                ["2:0"] = "Reduced Rates\nTeleportation fees are reduced.",
            },
            StringComparer.Ordinal);
        var flattened = TooltipSemanticLineHelper.FlattenTextNodesForTranslation(
            originalTextNodes);

        Assert.Equal("Reduced Rates", flattened["2:0#0"]);
        Assert.Equal(
            "Teleportation fees are reduced.",
            flattened["2:0#1"]);

        var translatedLines = new SortedDictionary<string, string>(
            new Dictionary<string, string>
            {
                ["2:0#0"] = "Tarifas reduzidas",
                ["2:0#1"] = "As taxas de teletransporte foram reduzidas.",
            },
            StringComparer.Ordinal);

        var rebuilt = TooltipSemanticLineHelper.TryRebuildTranslatedTextNodes(
            originalTextNodes,
            translatedLines,
            out var rebuiltTextNodes);

        Assert.True(rebuilt);
        Assert.Equal(
            "Tarifas reduzidas\nAs taxas de teletransporte foram reduzidas.",
            rebuiltTextNodes["2:0"]);
    }

    /// <summary>Verifies that only FATE labels go to the provider and the numbers remain live.</summary>
    [Fact]
    public void FateStatus_TranslatesLabelsAndKeepsTimerAndProgress()
    {
        const string initial = "Lv. 31 Revenant Things\nTime Remaining: 9:54\nProgress: 0%";
        const string later = "Lv. 31 Revenant Things\nTime Remaining: 8:03\nProgress: 42%";
        var source = new SortedDictionary<string, string> { ["2:0"] = initial };
        var lines = TooltipSemanticLineHelper.FlattenTextNodesForTranslation(source);

        Assert.Equal("Time Remaining", lines["2:0#1"]);
        Assert.Equal("Progress", lines["2:0#2"]);
        lines["2:0#0"] = "Nível 31 Coisas Revenantes";
        lines["2:0#1"] = "Tempo restante";
        lines["2:0#2"] = "Progresso";
        Assert.True(TooltipSemanticLineHelper.TryRebuildTranslatedTextNodes(source, lines, out var rebuilt));

        var stored = TooltipSemanticLineHelper.CanonicalizeFateStatus(rebuilt["2:0"]);
        Assert.Equal(
            TooltipSemanticLineHelper.CanonicalizeFateStatus(initial),
            TooltipSemanticLineHelper.CanonicalizeFateStatus(later));
        Assert.True(TooltipSemanticLineHelper.TryProjectFateStatus(later, stored, out var projected));
        Assert.Equal("Nível 31 Coisas Revenantes\nTempo restante: 8:03\nProgresso: 42%", projected);
    }

    /// <summary>Checks that numeric values outside the FATE status shape remain distinct.</summary>
    [Fact]
    public void FateStatus_DoesNotRewriteAnOrdinaryTooltip()
    {
        const string text = "Bentbranch Meadows\n(70)";
        Assert.Equal(text, TooltipSemanticLineHelper.CanonicalizeFateStatus(text));
    }

    /// <summary>Checks that the active FATE translation can be reused for a new timer tick only on the same marker.</summary>
    /// <param name="liveTitle">The currently visible marker title.</param>
    /// <param name="canReuse">Whether the previous presentation can still be reused.</param>
    [Theory]
    [InlineData("Revenant Things", true)]
    [InlineData("Coisas Revenantes", true)]
    [InlineData("Love Is in the Air", false)]
    public void FateStatus_ReusesAppliedTextOnlyForTheSameMarker(string liveTitle, bool canReuse)
    {
        var liveText = $"{liveTitle}\nTime Remaining: 9:53\nProgress: 33%";
        if (liveTitle == "Coisas Revenantes")
        {
            liveText = "Coisas Revenantes\nTempo restante: 9:53\nProgresso: 33%";
        }

        var resolved = TooltipSemanticLineHelper.TryReuseFateStatus(
            liveText,
            "Revenant Things\nTime Remaining: 9:54\nProgress: 0%",
            "Coisas Revenantes\nTempo restante: 9:54\nProgresso: 0%",
            out var original,
            out var translated);
        Assert.Equal(canReuse, resolved);
        if (canReuse)
        {
            Assert.Equal("Revenant Things\nTime Remaining: 9:53\nProgress: 33%", original);
            Assert.Equal("Coisas Revenantes\nTempo restante: 9:53\nProgresso: 33%", translated);
        }
    }

    /// <summary>
    ///     Ensures one resolved Tooltip translation that collapsed semantic
    ///     source lines is rejected so the runtime can queue a corrected
    ///     line-preserving translation.
    /// </summary>
    [Fact]
    public void HasCompatibleSemanticLineStructure_ReturnsFalse_WhenTranslationCollapsesSemanticLines()
    {
        Assert.False(
            TooltipSemanticLineHelper.HasCompatibleSemanticLineStructure(
                "Grit\nEnmity is increased.",
                "GritEnmity é aumentado."));
    }

    /// <summary>
    ///     Ensures ordinary single-line Tooltip text remains acceptable for
    ///     native apply and persistence.
    /// </summary>
    [Fact]
    public void HasCompatibleSemanticLineStructure_ReturnsTrue_ForSingleLineTooltipText()
    {
        Assert.True(
            TooltipSemanticLineHelper.HasCompatibleSemanticLineStructure(
                "Character",
                "Personagem"));
    }
}
