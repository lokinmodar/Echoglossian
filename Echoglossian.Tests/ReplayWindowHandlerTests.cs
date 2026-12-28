// <copyright file="ReplayWindowHandlerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Generic;

using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.NativeUI.AddonHandlers.Quest;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks provider admission for the replay list and selected entry.</summary>
public sealed class ReplayWindowHandlerTests
{
    /// <summary>Reuses only the matching row, leaving adjacent categories for translation.</summary>
    [Fact]
    public void ReplayList_ReusesQuestTitleWithoutConsumingAdjacentLabels()
    {
        var pending = new Dictionary<string, string> { ["3:0"] = "Sidequests", ["3:1"] = "Just Deserts" };
        var translated = new SortedDictionary<string, string>();
        var quest = CreateQuest();

        ReplayWindowHandler.ReuseQuest(quest, "3:0", pending, translated);
        ReplayWindowHandler.ReuseQuest(quest, "3:1", pending, translated);

        Assert.Equal("Sidequests", Assert.Single(pending).Value);
        Assert.Equal("Justa recompensa", Assert.Single(translated).Value);
        Assert.Equal("3:1", Assert.Single(translated).Key);
    }

    /// <summary>Reuses canonical summaries and matching quest messages, never unrelated prose.</summary>
    [Theory]
    [InlineData("A new beginning", "Um novo começo")]
    [InlineData("Quest body", "Texto da missão")]
    [InlineData("Replay only", null)]
    public void ReplayDetail_RequiresExactQuestSource(string summary, string? expected)
    {
        var quest = CreateQuest();
        quest.SetTranslatedSummaryText("SEQ_1", "A new beginning", "Um novo começo");
        var pending = new Dictionary<string, string> { ["10:0"] = "Just Deserts", ["35:0"] = summary };
        var translated = new SortedDictionary<string, string>();

        ReplayWindowHandler.ReuseQuest(quest, "10:0", pending, translated);

        Assert.Equal("Justa recompensa", translated["10:0"]);
        if (expected == null)
        {
            Assert.Equal("Replay only", Assert.Single(pending).Value);
            Assert.False(translated.ContainsKey("35:0"));
        }
        else
        {
            Assert.Empty(pending);
            Assert.Equal(expected, translated["35:0"]);
        }

        Assert.Equal("Quest body", quest.OriginalQuestMessage);
        Assert.Equal("Texto da missão", quest.TranslatedQuestMessage);
    }

    /// <summary>Does not carry matching prose across a different selection.</summary>
    [Fact]
    public void ReplayDetail_RejectsPreviousSelectionEvenWhenSummaryMatches()
    {
        var pending = new Dictionary<string, string> { ["10:0"] = "Rock the Castrum", ["35:0"] = "Quest body" };
        var translated = new SortedDictionary<string, string>();
        ReplayWindowHandler.ReuseQuest(CreateQuest(), "10:0", pending, translated);
        Assert.Empty(translated);
        Assert.Equal(2, pending.Count);
    }

    /// <summary>Normalizes known line breaks and leaves unknown payloads and placeholders alone.</summary>
    [Fact]
    public void ReplayText_AdmitsReadableLinesOnly()
    {
        const string summary = "First\u0002\u0010\u0001\u0003Second";
        Assert.True(ReplayWindowHandler.IsReplayText(summary));
        Assert.Equal("First\nSecond", ReplayWindowHandler.Readable(summary));
        Assert.False(ReplayWindowHandler.IsReplayText("First\u0002\u0012\u0001\u0003Second"));
        Assert.False(ReplayWindowHandler.IsReplayText("??/??/????"));
        Assert.False(ReplayWindowHandler.IsReplayText("42"));
    }

    /// <summary>Builds a stored quest with a distinct title and description.</summary>
    private static QuestPlate CreateQuest() =>
        new("Just Deserts", "Quest body", "en", "Justa recompensa", "Texto da missão", "123", "pt", 1, null, null);
}
