// <copyright file="DialogueTranslationSessionStoreTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;
using System.Threading;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers runtime-only short-lived dialogue session history behavior.
/// </summary>
public class DialogueTranslationSessionStoreTests
{
  /// <summary>
  ///     Ensures the store returns prior turns for the same session while
  ///     appending the current turn for future requests.
  /// </summary>
  [Fact]
  public void BuildContext_SameSession_ReturnsPriorTurnsOnly()
  {
    DialogueTranslationSessionStore.Clear();
    var firstObservedAtUtc = new DateTime(2026, 05, 12, 15, 0, 0, DateTimeKind.Utc);
    var secondObservedAtUtc = firstObservedAtUtc.AddSeconds(5);

    var firstContext = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Krile|engine:8|target:pt-BR",
        "Krile",
        "Pray return.",
        3,
        TimeSpan.FromSeconds(30),
        firstObservedAtUtc);
    var secondContext = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Krile|engine:8|target:pt-BR",
        "Krile",
        "We must press on.",
        3,
        TimeSpan.FromSeconds(30),
        secondObservedAtUtc);

    Assert.Empty(firstContext.PriorTurns);
    var priorTurn = Assert.Single(secondContext.PriorTurns);
    Assert.Equal("Krile", priorTurn.SpeakerName);
    Assert.Equal("Pray return.", priorTurn.SourceText);
  }

  /// <summary>
  ///     Ensures BattleTalk and Talk remain isolated even when the speaker key
  ///     is the same.
  /// </summary>
  [Fact]
  public void BuildContext_DifferentNamespaces_IsolatesHistory()
  {
    DialogueTranslationSessionStore.Clear();
    var observedAtUtc = new DateTime(2026, 05, 12, 15, 5, 0, DateTimeKind.Utc);

    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Y'shtola|engine:8|target:pt-BR",
        "Y'shtola",
        "First talk line.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc);
    var isolatedContext = DialogueTranslationSessionStore.BuildContext(
        "_BattleTalk",
        "Y'shtola|engine:8|target:pt-BR",
        "Y'shtola",
        "First battle line.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc.AddSeconds(1));

    Assert.Empty(isolatedContext.PriorTurns);
  }

  /// <summary>
  ///     Ensures expired sessions are pruned before later requests reuse them.
  /// </summary>
  [Fact]
  public void BuildContext_ExpiredSession_DropsOldHistory()
  {
    DialogueTranslationSessionStore.Clear();
    var firstObservedAtUtc = new DateTime(2026, 05, 12, 15, 10, 0, DateTimeKind.Utc);
    var expiredObservedAtUtc = firstObservedAtUtc.AddMinutes(1);

    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Alisaie|engine:8|target:pt-BR",
        "Alisaie",
        "Old line.",
        3,
        TimeSpan.FromSeconds(30),
        firstObservedAtUtc);
    var freshContext = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Alisaie|engine:8|target:pt-BR",
        "Alisaie",
        "Fresh line.",
        3,
        TimeSpan.FromSeconds(30),
        expiredObservedAtUtc);

    Assert.Empty(freshContext.PriorTurns);
  }

  /// <summary>
  ///     Ensures lowering the history limit trims stale retained turns before
  ///     the current request builds its prior-turn context.
  /// </summary>
  [Fact]
  public void BuildContext_LoweredHistoryLimit_TrimsPriorTurnsBeforeReturning()
  {
    DialogueTranslationSessionStore.Clear();
    var observedAtUtc = new DateTime(2026, 05, 12, 15, 12, 0, DateTimeKind.Utc);

    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "G'raha|engine:8|target:pt-BR",
        "G'raha",
        "First line.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc);
    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "G'raha|engine:8|target:pt-BR",
        "G'raha",
        "Second line.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc.AddSeconds(5));
    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "G'raha|engine:8|target:pt-BR",
        "G'raha",
        "Third line.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc.AddSeconds(10));

    var context = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "G'raha|engine:8|target:pt-BR",
        "G'raha",
        "Fourth line.",
        1,
        TimeSpan.FromSeconds(30),
        observedAtUtc.AddSeconds(15));

    var retainedPriorTurn = Assert.Single(context.PriorTurns);
    Assert.Equal("Third line.", retainedPriorTurn.SourceText);
  }

  /// <summary>Limits affect only the recent complete turns in both request formats and the cache key.</summary>
  [Theory]
  [InlineData(0, 0, "")]
  [InlineData(1, 0, "B")]
  [InlineData(2, 0, "AB")]
  [InlineData(3, 0, "ZAB")]
  [InlineData(3, 10, "")]
  [InlineData(3, 11, "B")]
  [InlineData(3, 22, "B")]
  [InlineData(3, 23, "AB")]
  public void BuildContext_FiltersBothPromptsAndCache(int turns, int budget, string expected)
  {
    DialogueTranslationSessionStore.Clear();
    var ttl = TimeSpan.FromSeconds(30);
    foreach (var line in new[] { "Z", "A", "B" })
    {
      DialogueTranslationSessionStore.BuildContext("Talk", "session", "K", line, 3, ttl);
    }

    // Each of these one-letter wire objects is 44 UTF-8 bytes. A pair needs its comma.
    var current = new string('x', 500);
    var hints = new DialogueInterlocutorHints("npc", "female", "You", null, null, null, null);
    var context = DialogueTranslationSessionStore.BuildContext(
        "Talk", "session", "K", current, turns, ttl, budget, CancellationToken.None,
        interlocutorHints: hints);
    var request = StructuredDialogueTranslationRequestBuilder.Build(
        current, "en", "pt-BR", TranslationSurfaceGroup.Dialogue, context);
    Assert.Equal(current, request.TextOriginal);
    Assert.Equal("female", request.Metadata.SpeakerGenderHint);
    Assert.Equal(expected, string.Concat(request.DialogueContext.Select(turn => turn.TextOriginal)));
    Assert.Equal("K", request.SpeakerOriginal);

    var textPrompt = DialogueContextPromptHelper.AppendDialogueContext(current, context, static s => s);
    foreach (var line in "ZAB")
    {
      Assert.Equal(expected.Contains(line), textPrompt.Contains($"K: {line}"));
    }

    var equivalent = context with
    {
      PriorTurns = expected.Select(c => new DialogueTranslationTurn("K", c.ToString(), default)).ToList(),
    };
    Assert.Equal(
        DialogueContextPromptHelper.BuildDialogueContextCacheKey(current, "en", "pt-BR", equivalent),
        DialogueContextPromptHelper.BuildDialogueContextCacheKey(current, "en", "pt-BR", context));
  }

  /// <summary>Japanese, accented and escaped text are budgeted exactly as they appear in the compact request.</summary>
  [Theory]
  [InlineData("猫", "旅")]
  [InlineData("Alphinaud", "Écoutez-moi !")]
  [InlineData("Müller", "Die \"Tür\".\nWeiter.")]
  public void BuildContext_MultilingualTurnFitsAtItsWireByteBudget(string speaker, string line)
  {
    var ttl = TimeSpan.FromSeconds(30);
    var turn = new DialogueTranslationTurn(speaker, line, default);
    var expected = new DialogueTranslationContext("Talk", "s", "K", [turn]);
    var request = StructuredDialogueTranslationRequestBuilder.Build(
        "Now", "en", "pt-BR", TranslationSurfaceGroup.Dialogue, expected);
    using var json = System.Text.Json.JsonDocument.Parse(StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(request));
    var serialized = json.RootElement.GetProperty("dialogue_context")[0].GetRawText();
    var minimum = (System.Text.Encoding.UTF8.GetByteCount(serialized) + 3) / 4;

    foreach (var limit in new[] { minimum - 1, minimum })
    {
      DialogueTranslationSessionStore.Clear();
      DialogueTranslationSessionStore.BuildContext("Talk", "s", speaker, line, 3, ttl);
      var context = DialogueTranslationSessionStore.BuildContext(
          "Talk", "s", "K", "Now", 3, ttl, limit, CancellationToken.None);
      Assert.Equal(limit == minimum ? 1 : 0, context.PriorTurns.Count);
    }
  }

  /// <summary>Escaped speaker and source bytes count and an oversized newest turn ends selection.</summary>
  [Fact]
  public void BuildContext_StopsAtOversizedMultilingualTurn()
  {
    DialogueTranslationSessionStore.Clear();
    var ttl = TimeSpan.FromSeconds(30);
    DialogueTranslationSessionStore.BuildContext("Talk", "session", "K", "A", 3, ttl);
    DialogueTranslationSessionStore.BuildContext("Talk", "session", "猫", "旅\\n\\\"光\\\"", 3, ttl);
    var context = DialogueTranslationSessionStore.BuildContext(
        "Talk", "session", "K", "Now", 3, ttl, 14, CancellationToken.None);
    Assert.Empty(context.PriorTurns);
  }

  /// <summary>A retired operation cannot add old content to a cleared session.</summary>
  [Fact]
  public void BuildContext_CancelledOperationCannotRepopulateSession()
  {
    DialogueTranslationSessionStore.Clear();
    Assert.Throws<OperationCanceledException>(() => DialogueTranslationSessionStore.BuildContext(
        "Talk", "old", "K", "stale", 3, TimeSpan.FromSeconds(30), 32, new CancellationToken(true)));
    Assert.Empty(DialogueTranslationSessionStore.GetSnapshots());
  }

  /// <summary>
  ///     Ensures snapshots expose retained runtime-only session metadata.
  /// </summary>
  [Fact]
  public void GetSnapshots_ShouldExposeRetainedSessionState()
  {
    DialogueTranslationSessionStore.Clear();
    var observedAtUtc = new DateTime(2026, 05, 12, 15, 15, 0, DateTimeKind.Utc);

    DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "Krile|engine:8|target:pt-BR",
        "Krile",
        "Stay with me.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc);

    var snapshot = Assert.Single(DialogueTranslationSessionStore.GetSnapshots());
    Assert.Equal("Talk", snapshot.SessionNamespace);
    Assert.Equal("Krile|engine:8|target:pt-BR", snapshot.SessionKey);
    Assert.Equal("Krile", snapshot.LastSpeakerName);
    Assert.Equal(1, snapshot.RetainedTurnCount);
    Assert.Equal(observedAtUtc, snapshot.LastObservedAtUtc);
  }

  /// <summary>
  ///     Ensures interlocutor hints apply only to the returned current request
  ///     and do not become part of retained prior-turn history.
  /// </summary>
  [Fact]
  public void BuildContext_WithInterlocutorHints_ShouldApplyThemOnlyToCurrentRequest()
  {
    DialogueTranslationSessionStore.Clear();
    var observedAtUtc = new DateTime(2026, 05, 12, 15, 20, 0, DateTimeKind.Utc);
    var hints = new DialogueInterlocutorHints(
        "npc",
        "female",
        "Alphinaud",
        "npc",
        "male",
        "quest-sheet",
        2);

    var hintedContext = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "krile-session",
        "Krile",
        "Stay close.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc,
        hints);
    var context = DialogueTranslationSessionStore.BuildContext(
        "Talk",
        "krile-session",
        "Krile",
        "We move now.",
        3,
        TimeSpan.FromSeconds(30),
        observedAtUtc.AddSeconds(1));

    Assert.Equal("female", hintedContext.SpeakerGenderHint);
    Assert.Equal("Alphinaud", hintedContext.AddresseeHint);
    Assert.Null(context.SpeakerGenderHint);
    Assert.Null(context.AddresseeHint);
    var priorTurn = Assert.Single(context.PriorTurns);
    Assert.Equal("Stay close.", priorTurn.SourceText);
  }
}
