// <copyright file="AcceptedQuestPrefetchRuntimeContractTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO;
using System.Reflection;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
/// Guards the accepted-quest prefetch runtime against running the full
/// canonical prefetch pipeline inline on the plugin tick.
/// </summary>
public sealed class AcceptedQuestPrefetchRuntimeContractTests
{
    /// <summary>
    /// Ensures the current description is requested once, before other distinct SEQ keys.
    /// </summary>
    [Fact]
    public void DispatchAcceptedQuestSequences_ColdQuest_RequestsEachRowOnceWithCurrentFirst()
    {
        var quest = CreateSequenceQuest(1);
        var stored = quest.ToQuestPlate("en", "pt-BR", 1, DateTime.UnixEpoch);
        var requests = new List<string>();

        Echoglossian.DispatchAcceptedQuestSequences(
            quest,
            stored,
            entry => requests.Add(entry.KeyText),
            (_, _) => Assert.Fail("A cold quest has no translation to reuse."));

        Assert.Equal(new[] { "SEQ_01", "SEQ_00", "SEQ_02" }, requests);
    }

    /// <summary>
    /// Ensures a valid description or keyed summary fills its missing counterpart with no request.
    /// </summary>
    /// <param name="hasMessage">Whether the description is the populated field.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DispatchAcceptedQuestSequences_PartialCurrentRow_ReusesOnlyMatchingField(bool hasMessage)
    {
        var quest = CreateSequenceQuest(1);
        var stored = quest.ToQuestPlate("en", "pt-BR", 1, DateTime.UnixEpoch);
        if (hasMessage)
        {
            stored.TranslatedQuestMessage = "Fale com Krile.";
        }
        else
        {
            stored.SetTranslatedSummaryText("SEQ_01", "Talk to Krile.", "Fale com Krile.");
        }

        stored.SetTranslatedSummaryText("SEQ_02", "Return home.", "Volte para casa.");
        var requests = new List<string>();
        var reused = new List<(string Key, string Text)>();

        Echoglossian.DispatchAcceptedQuestSequences(
            quest,
            stored,
            entry => requests.Add(entry.KeyText),
            (entry, text) => reused.Add((entry.KeyText, text)));

        Assert.Equal(("SEQ_01", "Fale com Krile."), Assert.Single(reused));
        Assert.Equal("SEQ_00", Assert.Single(requests));
    }

    /// <summary>
    /// Ensures another step with the same source text cannot supply the current description.
    /// </summary>
    [Fact]
    public void DispatchAcceptedQuestSequences_ProgressChanges_DoesNotReusePreviousIdenticalText()
    {
        var stored = CreateSequenceQuest(0).ToQuestPlate("en", "pt-BR", 1, DateTime.UnixEpoch);
        stored.SetTranslatedSummaryText("SEQ_00", "Talk to Krile.", "Fale com Krile.");
        stored.SetTranslatedSummaryText("SEQ_02", "Return home.", "Volte para casa.");
        stored.SynchronizeLegacyTextProjections();
        var requests = new List<string>();

        Echoglossian.DispatchAcceptedQuestSequences(
            CreateSequenceQuest(1),
            stored,
            entry => requests.Add(entry.KeyText),
            (_, _) => Assert.Fail("The previous step cannot repair the current step."));

        Assert.Equal("SEQ_01", Assert.Single(requests));
    }

    /// <summary>Creates a quest whose first two distinct SEQ keys have identical source text.</summary>
    /// <param name="sequence">The current quest step.</param>
    /// <returns>The canonical payload captured for that step.</returns>
    private static QuestCanonicalData CreateSequenceQuest(byte sequence)
    {
        var progress = new QuestProgressSnapshot(
            69966, sequence, "An adventure", "quest/044/AktKme112_04430", [],
            [
                new QuestProgressEntry(default, default, "SEQ_00", "Talk to Krile."),
                new QuestProgressEntry(default, default, "SEQ_01", "Talk to Krile."),
                new QuestProgressEntry(default, default, "SEQ_02", "Return home."),
            ],
            [], "source-hash");
        return QuestCanonicalData.Create(progress, "test-version");
    }

    /// <summary>
    /// Ensures dialogue metadata generation follows dialogue settings while
    /// canonical quest prefetch remains gated by quest-window settings.
    /// </summary>
    /// <param name="translate">Whether global translation is enabled.</param>
    /// <param name="translateTalk">Whether Talk translation is enabled.</param>
    /// <param name="translateBattleTalk">Whether BattleTalk translation is enabled.</param>
    /// <param name="translateJournal">Whether Journal translation is enabled.</param>
    /// <param name="expectedMetadata">Whether metadata generation should run.</param>
    /// <param name="expectedCanonical">Whether canonical prefetch should run.</param>
    [Theory]
    [InlineData(true, true, false, false, true, false)]
    [InlineData(true, false, true, false, true, false)]
    [InlineData(true, false, false, true, false, true)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, true, true, true, false, false)]
    public void AcceptedQuestScheduling_UsesIndependentConfigurationPolicies(
        bool translate,
        bool translateTalk,
        bool translateBattleTalk,
        bool translateJournal,
        bool expectedMetadata,
        bool expectedCanonical)
    {
        var configuration = new Config
        {
            Translate = translate,
            TranslateTalk = translateTalk,
            TranslateBattleTalk = translateBattleTalk,
            TranslateJournal = translateJournal,
        };
        const BindingFlags Flags = BindingFlags.Static | BindingFlags.NonPublic;
        var metadataPolicy = typeof(Echoglossian).GetMethod(
            "IsAcceptedQuestDialogueMetadataGenerationEnabled",
            Flags);
        var canonicalPolicy = typeof(Echoglossian).GetMethod(
            "IsAcceptedQuestCanonicalPrefetchEnabled",
            Flags);

        Assert.NotNull(metadataPolicy);
        Assert.NotNull(canonicalPolicy);
        Assert.Equal(expectedMetadata, metadataPolicy.Invoke(null, [configuration]));
        Assert.Equal(expectedCanonical, canonicalPolicy.Invoke(null, [configuration]));
    }

    /// <summary>
    /// Ensures the plugin tick schedules accepted-quest prefetch work instead
    /// of invoking the heavy prefetch routine inline.
    /// </summary>
    [Fact]
    public void TickAcceptedQuestPrefetch_QueuesBackgroundWorkInsteadOfCallingPrefetchInline()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");

        Assert.Contains(
            "this.ScheduleAcceptedQuestPrefetch(",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "this.PrefetchAcceptedQuest(",
            source,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures framework-thread work-item capture copies only the live quest id
    /// and sequence instead of materializing Lumina quest snapshots inline.
    /// </summary>
    [Fact]
    public void TryCaptureAcceptedQuestPrefetchWorkItem_CapturesSequenceWithoutLuminaTraversal()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var methodBody = ExtractMethodBody(
            source,
            "private bool TryCaptureAcceptedQuestPrefetchWorkItem(");

        Assert.Contains("QuestManager.GetQuestSequence(", methodBody, StringComparison.Ordinal);
        Assert.Contains("new QuestProgressCapture(", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "QuestProgressResolver.TryResolveQuestProgress(",
            methodBody,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures generation invalidation that occurs during managed sheet
    /// resolution prevents either downstream prefetch path from starting.
    /// </summary>
    [Fact]
    public void ProcessAcceptedQuestPrefetchWorkItem_RechecksGenerationAfterSheetResolution()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var methodBody = ExtractMethodBody(
            source,
            "private Task ProcessAcceptedQuestPrefetchWorkItem(");
        var resolutionIndex = methodBody.IndexOf(
            "QuestProgressResolver.TryResolveQuestProgress(",
            StringComparison.Ordinal);
        var generationCheckIndex = methodBody.IndexOf(
            "workItem.Generation !=\n        Volatile.Read(ref this.acceptedQuestPrefetchGeneration)",
            resolutionIndex + 1,
            StringComparison.Ordinal);

        Assert.True(resolutionIndex >= 0, "Could not find managed quest resolution.");
        Assert.True(
            generationCheckIndex > resolutionIndex,
            "Generation must be rechecked after managed quest resolution.");
    }

    /// <summary>
    /// Ensures the accepted-quest worker uses the committed async QuestPlate
    /// projection rather than invoking the legacy synchronous database delegates.
    /// </summary>
    [Fact]
    public void ProcessAcceptedQuestPrefetchWorkItem_UsesCacheFirstQuestPlateScheduling()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var methodBody = ExtractMethodBody(
            source,
            "private Task ProcessAcceptedQuestPrefetchWorkItem(");

        Assert.Contains("this.ScheduleAcceptedQuestPrefetchQuestPlate", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain("this.FindQuestPlate", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain("this.InsertQuestPlate", methodBody, StringComparison.Ordinal);
        Assert.DoesNotContain("this.UpdateQuestPlate", methodBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures priority requests remain deduplicated until their async
    /// cache-first operation reaches a terminal state, while rejected capture
    /// releases the request immediately.
    /// </summary>
    [Fact]
    public void ScheduleAcceptedQuestPrefetch_CompletesPriorityRequestsAtTerminalState()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var methodBody = ExtractMethodBody(
            source,
            "private void ScheduleAcceptedQuestPrefetch(");

        var captureFailure = methodBody.IndexOf(
            "if (!this.TryCaptureAcceptedQuestPrefetchWorkItem(",
            StringComparison.Ordinal);
        var continuation = methodBody.IndexOf(
            "completion.ContinueWith(",
            StringComparison.Ordinal);

        Assert.True(captureFailure >= 0);
        Assert.True(
            methodBody.IndexOf(
                "this.acceptedQuestPrefetchRequestedQuestQueue.Complete(questId);",
                captureFailure,
                StringComparison.Ordinal) > captureFailure);
        Assert.True(continuation > captureFailure);
    }

    /// <summary>
    /// Ensures the priority request completion includes joined broker callbacks
    /// and the persistence work they schedule.
    /// </summary>
    [Fact]
    public void AcceptedQuestPrefetchTranslation_RetainsPriorityOwnershipThroughBrokerAndPersistence()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var dispatchBody = ExtractMethodBody(
            source,
            "private (PrefetchTranslationDispatchResult Admission, Task Completion)\n      DispatchAcceptedQuestPrefetchTranslationAsync(");
        var persistenceBody = ExtractMethodBody(
            source,
            "private Task ScheduleAcceptedQuestPrefetchPersistence(");

        Assert.Contains("TryQueueOrJoin(", dispatchBody, StringComparison.Ordinal);
        Assert.Contains("CompleteAcceptedQuestPrefetchTranslationAsync(", dispatchBody, StringComparison.Ordinal);
        Assert.Contains("return completion;", persistenceBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures visible TODO objective work is admitted before summary and
    /// system enrichment for the same accepted quest.
    /// </summary>
    [Fact]
    public void ProcessAcceptedQuestPrefetchWorkItem_PrioritizesObjectivesBeforeSummaryAndSystemRows()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");
        var methodBody = ExtractMethodBody(
            source,
            "private Task StartAcceptedQuestPrefetchTranslations(");

        var objectives = methodBody.IndexOf("this.PrefetchAcceptedQuestObjectives(", StringComparison.Ordinal);
        var summaries = methodBody.IndexOf("this.PrefetchAcceptedQuestSummaries(", StringComparison.Ordinal);
        var system = methodBody.IndexOf("this.PrefetchAcceptedQuestSystemRows(", StringComparison.Ordinal);

        Assert.True(objectives >= 0 && objectives < summaries && summaries < system);
        Assert.Contains("Task.WhenAll(completions)", methodBody, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures accepted-quest capture starts dialogue metadata generation in a
    /// separately owned operation instead of performing sheet or database work
    /// on the framework tick.
    /// </summary>
    [Fact]
    public void ScheduleAcceptedQuestPrefetch_StartsOwnedDialogueMetadataGeneration()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");

        Assert.Contains(
            "private readonly OwnedAsyncOperationSet acceptedQuestDialogueMetadataOperations",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "this.acceptedQuestDialogueMetadataOperations.Run(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "QuestDialogueMetadataDerivation.ReadDialogueEntries(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "QuestDialogueMetadataDerivation.BuildEntries(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "this.UpsertQuestDialogueMetadataBatchAsync(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "workItem.Generation !=\n        Volatile.Read(ref this.acceptedQuestPrefetchGeneration)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "this.CaptureAcceptedQuestDialogueMetadataObservedAtUtc()",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "workItem.ObservedAtUtc,\n        cancellationToken);",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "workItem.DerivationVersion,\n        DateTime.UtcNow);",
            source,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures clearing accepted-quest state cancels metadata work captured by
    /// the prior generation before it can reach the database upsert boundary.
    /// </summary>
    [Fact]
    public void ClearAcceptedQuestPrefetchState_CancelsPriorGenerationMetadataWrites()
    {
        var source = ReadContractSource(
            "NativeUI",
            "Helpers",
            "AcceptedQuestPrefetchRuntime.cs");

        Assert.Contains(
            "private CancellationTokenSource acceptedQuestDialogueMetadataGenerationCancellationSource",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "Interlocked.Exchange(\n        ref this.acceptedQuestDialogueMetadataGenerationCancellationSource,\n        new CancellationTokenSource())",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "previousGenerationCancellationSource.Cancel();",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "workItem.GenerationCancellationToken);",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "cancellationToken.ThrowIfCancellationRequested();\n\n    await this.UpsertQuestDialogueMetadataBatchAsync(",
            source,
            StringComparison.Ordinal);
    }

    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }

    /// <summary>
    /// Reads contract source text with normalized line endings so multi-line
    /// assertions remain checkout-format agnostic.
    /// </summary>
    /// <param name="relativePathSegments">The repository-relative path segments.</param>
    /// <returns>The normalized source text.</returns>
    private static string ReadContractSource(params string[] relativePathSegments)
    {
        var path = FindRepositoryRoot().FullName;
        foreach (var relativePathSegment in relativePathSegments)
        {
            path = Path.Combine(path, relativePathSegment);
        }

        return NormalizeLineEndings(File.ReadAllText(path));
    }

    /// <summary>
    /// Normalizes mixed checkout line endings to line-feed-only text for
    /// substring contract assertions.
    /// </summary>
    /// <param name="source">The source text to normalize.</param>
    /// <returns>The normalized source text.</returns>
    private static string NormalizeLineEndings(string source)
    {
        return source
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal);
    }

    private static string ExtractMethodBody(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Could not find method signature '{signature}'.");
        var end = source.IndexOf("\n  /// <summary>", start + signature.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Could not find the end of method '{signature}'.");
        return source[start..end];
    }
}
