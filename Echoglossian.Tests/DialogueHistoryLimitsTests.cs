// <copyright file="DialogueHistoryLimitsTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;
using Newtonsoft.Json;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks configuration compatibility for dialogue history.</summary>
public class DialogueHistoryLimitsTests
{
  /// <summary>Missing and invalid saved values resolve to supported bounds.</summary>
  [Theory]
  [InlineData("{}", 3, 0)]
  [InlineData("{'DialogueHistoryByEngine':null}", 3, 0)]
  [InlineData("{'DialogueHistoryByEngine':{'ENGINE':{}}}", 3, 0)]
  [InlineData("{'DialogueHistoryByEngine':{'ENGINE':{'MaxPriorTurns':-1,'EstimatedTokenBudget':5000}}}", 0, 4096)]
  [InlineData("{'DialogueHistoryByEngine':{'ENGINE':{'MaxPriorTurns':12,'EstimatedTokenBudget':-1}}}", 3, 0)]
  public void Load_NormalizesHistorySettings(string json, int expectedTurns, int expectedBudget)
  {
    var engine = (int)Echoglossian.TransEngines.DeepSeek;
    var config = JsonConvert.DeserializeObject<Config>(json.Replace("ENGINE", engine.ToString()))!;
    var limits = config.GetDialogueHistoryLimits(engine);

    Assert.Equal(expectedTurns, limits.MaxPriorTurns);
    Assert.Equal(expectedBudget, limits.EstimatedTokenBudget);
  }

  /// <summary>Edits preserve other engines and snapshots queued for serialization.</summary>
  [Fact]
  public void SaveSnapshot_RoundTripsIndependentEngineLimits()
  {
    var config = new Config();
    var primary = (int)Echoglossian.TransEngines.DeepSeek;
    var dialogue = (int)Echoglossian.TransEngines.ChatGPT;
    var small = new DialogueHistoryLimits { MaxPriorTurns = 1, EstimatedTokenBudget = 128 };
    var off = new DialogueHistoryLimits { MaxPriorTurns = 0, EstimatedTokenBudget = 64 };
    config.SetDialogueHistoryLimits(primary, small);
    config.SetDialogueHistoryLimits(dialogue, off);
    var snapshot = config.CreatePersistenceSnapshot();

    config.SetDialogueHistoryLimits(primary, DialogueHistoryLimits.Default);
    var saved = JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(snapshot))!;
    Assert.Equal(small, saved.GetDialogueHistoryLimits(primary));
    Assert.Equal(off, saved.GetDialogueHistoryLimits(dialogue));
    Assert.Equal(DialogueHistoryLimits.Default, config.GetDialogueHistoryLimits(primary));
    Assert.Equal(off, config.GetDialogueHistoryLimits(dialogue));
  }
}
