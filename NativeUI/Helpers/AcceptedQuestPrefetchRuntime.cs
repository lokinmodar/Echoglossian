// <copyright file="AcceptedQuestPrefetchRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using FFXIVClientStructs.FFXIV.Application.Network.WorkDefinitions;

using Echoglossian.DBHelpers;
using Echoglossian.Persistence;

using QuestManager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager;

namespace Echoglossian;

public partial class Echoglossian
{
  private const int AcceptedQuestPrefetchQuestsPerTick = 2;

  private const string AcceptedQuestDialogueMetadataDerivationVersion = "v1";

  private const bool AcceptedQuestPrefetchEmitDalamudLog = true;

  private const bool AcceptedQuestPrefetchEmitCanonicalDiagnostic = false;

  private static readonly TimeSpan AcceptedQuestPrefetchTickInterval =
      TimeSpan.FromSeconds(2);

  private readonly List<uint> acceptedQuestPrefetchQueue = [];

  private readonly AcceptedQuestPrefetchRequestQueue
      acceptedQuestPrefetchRequestedQuestQueue = new();

  private readonly AsyncSerialActionPump acceptedQuestPrefetchActionPump =
      new();

  private readonly OwnedAsyncOperationSet acceptedQuestDialogueMetadataOperations =
      new();

  private CancellationTokenSource acceptedQuestDialogueMetadataGenerationCancellationSource =
      new();

  private string acceptedQuestPrefetchSignature = string.Empty;

  private DateTime acceptedQuestPrefetchLastTickUtc = DateTime.MinValue;

  private int acceptedQuestPrefetchQueueIndex;

  private bool acceptedQuestPrefetchNotificationActive;

  private int acceptedQuestPrefetchNotificationQuestCount;

  private int acceptedQuestPrefetchGeneration;

  private long acceptedQuestDialogueMetadataLastObservedAtUtcTicks;

  /// <summary>
  ///     Ticks the accepted-quest prefetch runtime so active quests can be
  ///     translated into the canonical quest table before quest addons need to
  ///     render them.
  /// </summary>
  private void TickAcceptedQuestPrefetch()
  {
    if (!this.ShouldProcessAcceptedQuests() ||
        DateTime.UtcNow - this.acceptedQuestPrefetchLastTickUtc <
        AcceptedQuestPrefetchTickInterval)
    {
      return;
    }

    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out _))
    {
      return;
    }

    this.acceptedQuestPrefetchLastTickUtc = DateTime.UtcNow;

    var hasAcceptedQuestIds = TryCollectAcceptedQuestIds(
        out var acceptedQuestIds);
    if (!hasAcceptedQuestIds)
    {
      this.acceptedQuestPrefetchQueue.Clear();
      this.acceptedQuestPrefetchQueueIndex = 0;
      this.acceptedQuestPrefetchSignature = string.Empty;
    }
    else
    {
      var acceptedQuestSignature = BuildAcceptedQuestSignature(acceptedQuestIds);
      if (!string.Equals(
              this.acceptedQuestPrefetchSignature,
              acceptedQuestSignature,
              StringComparison.Ordinal))
      {
        this.acceptedQuestPrefetchSignature = acceptedQuestSignature;
        this.acceptedQuestPrefetchQueue.Clear();
        this.acceptedQuestPrefetchQueue.AddRange(acceptedQuestIds);
        this.acceptedQuestPrefetchQueueIndex = 0;
        this.NotifyAcceptedQuestPrefetchStarted(
            this.acceptedQuestPrefetchQueue.Count);
      }
    }

    var processedQuestCount = 0;
    HashSet<uint> processedQuestIds = [];
    while (processedQuestCount < AcceptedQuestPrefetchQuestsPerTick &&
           this.TryDequeueAcceptedQuestPrefetchRequest(
               out var requestedQuestId,
               out var requestSources))
    {
      this.ScheduleAcceptedQuestPrefetch(
          requestedQuestId,
          requestSources);
      processedQuestIds.Add(requestedQuestId);
      processedQuestCount++;
    }

    while (processedQuestCount < AcceptedQuestPrefetchQuestsPerTick &&
           this.acceptedQuestPrefetchQueueIndex <
           this.acceptedQuestPrefetchQueue.Count)
    {
      var questId =
          this.acceptedQuestPrefetchQueue[this.acceptedQuestPrefetchQueueIndex++];
      if (!processedQuestIds.Add(questId))
      {
        continue;
      }

      this.ScheduleAcceptedQuestPrefetch(questId);
      processedQuestCount++;
    }

    if (this.acceptedQuestPrefetchRequestedQuestQueue.Count == 0 &&
        (!hasAcceptedQuestIds ||
         this.acceptedQuestPrefetchQueueIndex >=
         this.acceptedQuestPrefetchQueue.Count))
    {
      this.TryCompleteAcceptedQuestPrefetchNotification();
    }
  }

  /// <summary>
  ///     Requests a prioritized background prefetch for an accepted quest.
  ///     This only schedules work; translation and persistence remain owned by
  ///     the framework-update prefetch runtime.
  /// </summary>
  /// <param name="questId">The accepted quest identifier to prefetch.</param>
  /// <param name="source">The quest surface requesting the prefetch.</param>
  private void RequestAcceptedQuestPrefetch(
      uint questId,
      string? source = null)
  {
    if (!this.acceptedQuestPrefetchRequestedQuestQueue.Request(
            questId,
            source,
            out var requestSources))
    {
      this.LogAcceptedQuestPrefetchEvent(
          "request-skip-duplicate",
          questId,
          detail:
          $"source={requestSources}; Accepted-quest prefetch request already queued.");
      return;
    }

    this.LogAcceptedQuestPrefetchEvent(
        "request-queued",
        questId,
        detail:
        $"source={requestSources}; Quest addon requested prioritized accepted-quest prefetch.");
  }

  /// <summary>
  ///     Dequeues one deduplicated accepted-quest prefetch request.
  /// </summary>
  /// <param name="questId">The requested accepted quest identifier.</param>
  /// <param name="requestSources">
  ///     The normalized set of visible request sources currently associated
  ///     with this quest.
  /// </param>
  /// <returns>True when one request was available.</returns>
  private bool TryDequeueAcceptedQuestPrefetchRequest(
      out uint questId,
      out string requestSources)
  {
    questId = 0;
    requestSources = string.Empty;
    return this.acceptedQuestPrefetchRequestedQuestQueue.TryDequeue(
        out questId,
        out requestSources);
  }

  /// <summary>
  ///     Clears the accepted-quest prefetch runtime state.
  /// </summary>
  private void ClearAcceptedQuestPrefetchState()
  {
    var previousGenerationCancellationSource = Interlocked.Exchange(
        ref this.acceptedQuestDialogueMetadataGenerationCancellationSource,
        new CancellationTokenSource());
    previousGenerationCancellationSource.Cancel();
    previousGenerationCancellationSource.Dispose();
    Interlocked.Increment(ref this.acceptedQuestPrefetchGeneration);
    this.acceptedQuestPrefetchQueue.Clear();
    this.acceptedQuestPrefetchRequestedQuestQueue.Clear();
    this.acceptedQuestPrefetchQueueIndex = 0;
    this.acceptedQuestPrefetchSignature = string.Empty;
    this.acceptedQuestPrefetchLastTickUtc = DateTime.MinValue;
    this.acceptedQuestPrefetchNotificationActive = false;
    this.acceptedQuestPrefetchNotificationQuestCount = 0;
  }

  /// <summary>
  ///     Shows the accepted-quest prefetch start notification when a new
  ///     accepted-quest queue begins.
  /// </summary>
  /// <param name="questCount">The number of accepted quests being prefetched.</param>
  private void NotifyAcceptedQuestPrefetchStarted(int questCount)
  {
    if (questCount <= 0 ||
        !this.configuration.ShowQuestProgressNotifications ||
        !IsAcceptedQuestCanonicalPrefetchEnabled(this.configuration))
    {
      return;
    }

    this.acceptedQuestPrefetchNotificationActive = true;
    this.acceptedQuestPrefetchNotificationQuestCount = questCount;

    NotificationManager.AddNotification(new Notification
    {
      Title = Resources.Name,
      Content = string.Format(
          CultureInfo.CurrentCulture,
          Resources.AcceptedQuestPrefetchStartedNotification,
          questCount),
      Icon = FontAwesomeIcon.Book.ToNotificationIcon(),
      Type = NotificationType.Info,
    });
  }

  /// <summary>
  ///     Shows the accepted-quest prefetch completion notification once the
  ///     current queue has fully drained.
  /// </summary>
  private void TryCompleteAcceptedQuestPrefetchNotification()
  {
    if (!this.acceptedQuestPrefetchNotificationActive)
    {
      return;
    }

    if (!this.configuration.ShowQuestProgressNotifications)
    {
      this.acceptedQuestPrefetchNotificationActive = false;
      this.acceptedQuestPrefetchNotificationQuestCount = 0;
      return;
    }

    NotificationManager.AddNotification(new Notification
    {
      Title = Resources.Name,
      Content = string.Format(
          CultureInfo.CurrentCulture,
          Resources.AcceptedQuestPrefetchCompletedNotification,
          this.acceptedQuestPrefetchNotificationQuestCount),
      Icon = FontAwesomeIcon.Check.ToNotificationIcon(),
      Type = NotificationType.Success,
    });

    this.acceptedQuestPrefetchNotificationActive = false;
    this.acceptedQuestPrefetchNotificationQuestCount = 0;
  }

  /// <summary>
  ///     Gets whether accepted quests should be prefetched in the current
  ///     runtime state.
  /// </summary>
  /// <returns>True when the background prefetch should run.</returns>
  private bool ShouldProcessAcceptedQuests()
  {
    return FrameworkAccessGuard.IsClientReadyForPlayerScopedFrameworkAccess() &&
           (IsAcceptedQuestCanonicalPrefetchEnabled(this.configuration) ||
            IsAcceptedQuestDialogueMetadataGenerationEnabled(this.configuration));
  }

  /// <summary>
  ///     Gets whether canonical accepted-quest prefetch is enabled by the
  ///     current translation configuration.
  /// </summary>
  /// <param name="configuration">The active plugin configuration.</param>
  /// <returns><see langword="true" /> when canonical prefetch is enabled.</returns>
  private static bool IsAcceptedQuestCanonicalPrefetchEnabled(Config configuration)
  {
    return configuration.Translate &&
           (configuration.TranslateJournal ||
            configuration.TranslateJournalDetail ||
            configuration.TranslateJournalAccept ||
            configuration.TranslateJournalResult ||
            configuration.TranslateToDoList ||
            configuration.TranslateScenarioTree ||
            configuration.TranslateRecommendList ||
            configuration.TranslateAreaMap);
  }

  /// <summary>
  ///     Gets whether accepted-quest dialogue metadata generation is enabled
  ///     by a dialogue translation surface.
  /// </summary>
  /// <param name="configuration">The active plugin configuration.</param>
  /// <returns><see langword="true" /> when metadata generation is enabled.</returns>
  private static bool IsAcceptedQuestDialogueMetadataGenerationEnabled(Config configuration)
  {
    return configuration.Translate &&
           (configuration.TranslateTalk || configuration.TranslateBattleTalk);
  }

  /// <summary>
  ///     Captures lightweight accepted-quest state on the plugin tick and queues
  ///     sheet-backed work onto a serialized background worker.
  /// </summary>
  /// <param name="questId">The accepted quest identifier.</param>
  /// <param name="requestSources">
  ///     The visible quest surfaces that explicitly requested this prioritized
  ///     prefetch cycle.
  /// </param>
  private void ScheduleAcceptedQuestPrefetch(
      uint questId,
      string? requestSources = null)
  {
    if (!this.TryCaptureAcceptedQuestPrefetchWorkItem(
            questId,
            requestSources,
            out var workItem))
    {
      if (!string.IsNullOrWhiteSpace(requestSources))
      {
        _ = this.acceptedQuestPrefetchRequestedQuestQueue.Complete(questId);
      }

      return;
    }

    this.acceptedQuestPrefetchActionPump.Enqueue(
        () =>
        {
          Task completion;
          try
          {
            completion = this.ProcessAcceptedQuestPrefetchWorkItem(workItem);
          }
          catch
          {
            if (!string.IsNullOrWhiteSpace(requestSources))
            {
              _ = this.acceptedQuestPrefetchRequestedQuestQueue.Complete(questId);
            }

            return;
          }

          if (!string.IsNullOrWhiteSpace(requestSources))
          {
            _ = completion.ContinueWith(
                _ => this.acceptedQuestPrefetchRequestedQuestQueue.Complete(questId),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
          }
        });
  }

  /// <summary>
  ///     Captures a strictly increasing observation time before dialogue
  ///     metadata work crosses the background handoff.
  /// </summary>
  /// <returns>The immutable UTC observation time.</returns>
  private DateTime CaptureAcceptedQuestDialogueMetadataObservedAtUtc()
  {
    var utcNowTicks = DateTime.UtcNow.Ticks;
    while (true)
    {
      var previousTicks = Volatile.Read(
          ref this.acceptedQuestDialogueMetadataLastObservedAtUtcTicks);
      var observedAtUtcTicks = Math.Max(utcNowTicks, previousTicks + 1);
      if (Interlocked.CompareExchange(
              ref this.acceptedQuestDialogueMetadataLastObservedAtUtcTicks,
              observedAtUtcTicks,
              previousTicks) == previousTicks)
      {
        return new DateTime(observedAtUtcTicks, DateTimeKind.Utc);
      }
    }
  }

  /// <summary>
  ///     Starts owned background generation of persistent dialogue metadata for
  ///     one accepted-quest snapshot.
  /// </summary>
  /// <param name="workItem">The immutable metadata generation work item.</param>
  private void ScheduleAcceptedQuestDialogueMetadataGeneration(
      AcceptedQuestDialogueMetadataWorkItem workItem)
  {
    this.acceptedQuestDialogueMetadataOperations.Run(
        cancellationToken =>
            this.ProcessAcceptedQuestDialogueMetadataWorkItemAsync(
                workItem,
                cancellationToken),
        workItem.GenerationCancellationToken);
  }

  /// <summary>
  ///     Derives and persists dialogue metadata without blocking the framework
  ///     tick that captured the accepted quest.
  /// </summary>
  /// <param name="workItem">The immutable metadata generation work item.</param>
  /// <param name="cancellationToken">The token that cancels the owned operation.</param>
  /// <returns>A task representing the metadata generation operation.</returns>
  private async Task ProcessAcceptedQuestDialogueMetadataWorkItemAsync(
      AcceptedQuestDialogueMetadataWorkItem workItem,
      CancellationToken cancellationToken)
  {
    var dialogueEntries = QuestDialogueMetadataDerivation.ReadDialogueEntries(
        workItem.QuestProgressSnapshot,
        cancellationToken);
    var metadataEntries = QuestDialogueMetadataDerivation.BuildEntries(
        workItem.QuestProgressSnapshot,
        dialogueEntries,
        workItem.SourceLanguage.PersistenceCode,
        workItem.GameVersion,
        workItem.DerivationVersion,
        workItem.ObservedAtUtc,
        cancellationToken);
    if (workItem.Generation !=
        Volatile.Read(ref this.acceptedQuestPrefetchGeneration))
    {
      return;
    }

    cancellationToken.ThrowIfCancellationRequested();

    await this.UpsertQuestDialogueMetadataBatchAsync(
            metadataEntries,
            cancellationToken)
        .ConfigureAwait(false);
  }

  /// <summary>
  ///     Captures one immutable accepted-quest prefetch work item from the
  ///     current live quest state without traversing Lumina sheets.
  /// </summary>
  /// <param name="questId">The accepted quest identifier.</param>
  /// <param name="requestSources">
  ///     The visible quest surfaces that explicitly requested this prioritized
  ///     prefetch cycle.
  /// </param>
  /// <param name="workItem">
  ///     The captured background work item when native state capture succeeds.
  /// </param>
  /// <returns><see langword="true" /> when a complete work item was captured.</returns>
  private bool TryCaptureAcceptedQuestPrefetchWorkItem(
      uint questId,
      string? requestSources,
      out AcceptedQuestPrefetchWorkItem workItem)
  {
    var requestSourceLabel = string.IsNullOrWhiteSpace(requestSources)
        ? "accepted-quest-scan"
        : requestSources;
    this.LogAcceptedQuestPrefetchEvent(
        "quest-start",
        questId,
        detail:
        $"source={requestSourceLabel}; Accepted-quest prefetch tick queued this quest for background processing.");

    if (!TryCapturePrefetchOperationScope(
            ResolveCurrentPrefetchSourceLanguage,
            this.configuration,
            out var sourceLanguage,
            out var scope))
    {
      workItem = default;
      return false;
    }

    var runtimeQuestId = (ushort)(questId & 0xFFFF);
    var questProgressCapture = new QuestProgressCapture(
        questId,
        QuestManager.GetQuestSequence(runtimeQuestId),
        ClientStateInterface.ClientLanguage);
    var generateDialogueMetadata =
        IsAcceptedQuestDialogueMetadataGenerationEnabled(this.configuration);
    workItem = new AcceptedQuestPrefetchWorkItem(
        questProgressCapture,
        sourceLanguage,
        scope,
        GetGameVersion() ?? string.Empty,
        IsAcceptedQuestCanonicalPrefetchEnabled(this.configuration),
        generateDialogueMetadata,
        generateDialogueMetadata
            ? this.CaptureAcceptedQuestDialogueMetadataObservedAtUtc()
            : default,
        Volatile.Read(ref this.acceptedQuestPrefetchGeneration),
        this.acceptedQuestDialogueMetadataGenerationCancellationSource.Token);
    return true;
  }

  /// <summary>
  ///     Prefetches the canonical text for one captured accepted quest and
  ///     schedules any missing translations through the shared paced broker.
  /// </summary>
  /// <param name="workItem">The captured accepted-quest prefetch work item.</param>
  private Task ProcessAcceptedQuestPrefetchWorkItem(
      AcceptedQuestPrefetchWorkItem workItem)
  {
    if (workItem.Generation !=
        Volatile.Read(ref this.acceptedQuestPrefetchGeneration))
    {
      return Task.CompletedTask;
    }

    if (!QuestProgressResolver.TryResolveQuestProgress(
            workItem.QuestProgressCapture,
            workItem.GenerationCancellationToken,
            out var questProgressSnapshot))
    {
      this.LogAcceptedQuestPrefetchEvent(
          "resolve-failed",
          workItem.QuestProgressCapture.QuestId,
          detail: "QuestProgressResolver could not resolve live progress for this accepted quest.");
      return Task.CompletedTask;
    }

    if (workItem.Generation !=
        Volatile.Read(ref this.acceptedQuestPrefetchGeneration))
    {
      return Task.CompletedTask;
    }

    workItem.GenerationCancellationToken.ThrowIfCancellationRequested();
    if (workItem.GenerateDialogueMetadata)
    {
      this.ScheduleAcceptedQuestDialogueMetadataGeneration(
          new AcceptedQuestDialogueMetadataWorkItem(
              questProgressSnapshot,
              workItem.SourceLanguage,
              workItem.GameVersion,
              AcceptedQuestDialogueMetadataDerivationVersion,
              workItem.ObservedAtUtc,
              workItem.Generation,
              workItem.GenerationCancellationToken));
    }

    if (!workItem.RunCanonicalPrefetch)
    {
      return Task.CompletedTask;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        questProgressSnapshot,
        workItem.GameVersion);
    var currentQuestSequenceText = questCanonicalData.CurrentSequenceText;
    return this.ScheduleAcceptedQuestPrefetchQuestPlate(
        questCanonicalData,
        questProgressSnapshot,
        currentQuestSequenceText,
        workItem);
  }

  /// <summary>
  ///     Schedules the cache-first QuestPlate lookup and all later persistence
  ///     work without blocking the accepted-quest worker.
  /// </summary>
  /// <param name="questCanonicalData">The immutable canonical quest data.</param>
  /// <param name="questProgressSnapshot">The managed quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The captured current sequence text.</param>
  /// <param name="workItem">The captured operation scope and generation.</param>
  private Task ScheduleAcceptedQuestPrefetchQuestPlate(
      QuestCanonicalData questCanonicalData,
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      AcceptedQuestPrefetchWorkItem workItem)
  {
    var writer = this.questPlatePersistenceWriter;
    if (writer is null || workItem.GenerationCancellationToken.IsCancellationRequested)
    {
      return Task.CompletedTask;
    }

    var canonicalQuestPlate = this.CreateAcceptedQuestPrefetchPlate(
        questCanonicalData,
        workItem.Scope);
    var priority = PersistencePriority.Background;
    var admission = writer.TryFind(
        canonicalQuestPlate,
        workItem.Scope,
        priority,
        out var read);
    if (admission is PersistenceAdmissionStatus.RejectedCapacity or
        PersistenceAdmissionStatus.RejectedShutdown)
    {
      return Task.CompletedTask;
    }

    return read.ContinueWith(
        task => this.CompleteAcceptedQuestPrefetchQuestPlateAsync(
            writer,
            canonicalQuestPlate,
            questProgressSnapshot,
            currentQuestSequenceText,
            workItem,
            task),
        CancellationToken.None,
        TaskContinuationOptions.None,
        TaskScheduler.Default).Unwrap();
  }

  /// <summary>
  ///     Continues a completed cache-first lookup and only starts translation
  ///     after the canonical row is committed or read from the projection.
  /// </summary>
  private async Task CompleteAcceptedQuestPrefetchQuestPlateAsync(
      QuestPlatePersistenceWriter writer,
      QuestPlate canonicalQuestPlate,
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      AcceptedQuestPrefetchWorkItem workItem,
      Task<PersistenceReadResult<QuestPlate?>> read)
  {
    if (workItem.Generation != Volatile.Read(ref this.acceptedQuestPrefetchGeneration) ||
        workItem.GenerationCancellationToken.IsCancellationRequested)
    {
      return;
    }

    var readResult = await read.ConfigureAwait(false);
    if (readResult.Status is not PersistenceCompletionStatus.Succeeded or
        PersistenceCompletionStatus.Unchanged)
    {
      return;
    }

    var existingQuestPlate = readResult.Value;
    if (existingQuestPlate is null)
    {
      var admission = writer.TryPersist(
          canonicalQuestPlate,
          workItem.Scope,
          PersistencePriority.Background,
          out var write);
      if (admission is PersistenceAdmissionStatus.RejectedCapacity or
          PersistenceAdmissionStatus.RejectedShutdown)
      {
        return;
      }

      var writeResult = await write.ConfigureAwait(false);
      if (writeResult.Status is not PersistenceCompletionStatus.Succeeded or
          PersistenceCompletionStatus.Unchanged)
      {
        return;
      }

      existingQuestPlate = canonicalQuestPlate;
    }

    if (workItem.Generation != Volatile.Read(ref this.acceptedQuestPrefetchGeneration) ||
        workItem.GenerationCancellationToken.IsCancellationRequested)
    {
      return;
    }

    await this.StartAcceptedQuestPrefetchTranslations(
        questProgressSnapshot,
        currentQuestSequenceText,
        existingQuestPlate,
        workItem.SourceLanguage,
        workItem.Scope);
  }

  /// <summary>
  ///     Starts broker-owned translation requests from a committed QuestPlate
  ///     projection, with visible TODO objectives admitted before enrichment.
  /// </summary>
  private Task StartAcceptedQuestPrefetchTranslations(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      QuestPlate existingQuestPlate,
      SourceClientLanguage sourceLanguage,
      TranslationReuseScope scope)
  {
    List<Task> completions = [];

    this.LogAcceptedQuestPrefetchEvent(
        "resolved",
        questProgressSnapshot.QuestId,
        questProgressSnapshot.QuestName,
        $"sequence={questProgressSnapshot.QuestSequence}, sheet={questProgressSnapshot.QuestSheetName}, currentSeqLen={currentQuestSequenceText.Length}, summaries={questProgressSnapshot.QuestSeqTexts.Count}, objectives={questProgressSnapshot.QuestSteps.Count}, system={questProgressSnapshot.QuestSystemTexts.Count}");
    this.LogAcceptedQuestPrefetchEvent(
        "existing-row",
        questProgressSnapshot.QuestId,
        questProgressSnapshot.QuestName,
        $"translatedName={(!string.IsNullOrWhiteSpace(existingQuestPlate.TranslatedQuestName)).ToString()}, translatedMessage={(!string.IsNullOrWhiteSpace(existingQuestPlate.TranslatedQuestMessage)).ToString()}, translatedObjectives={existingQuestPlate.TranslatedObjectives.Count}, translatedSummaries={existingQuestPlate.TranslatedSummaries.Count}, translatedSystem={existingQuestPlate.TranslatedSystemRows.Count}");
    this.EmitAcceptedQuestPrefetchDiagnostic(
        QuestCanonicalData.Create(questProgressSnapshot, GetGameVersion()),
        existingQuestPlate);

    if (string.IsNullOrWhiteSpace(existingQuestPlate.TranslatedQuestName) &&
        !string.IsNullOrWhiteSpace(questProgressSnapshot.QuestName))
    {
      var translationService = TranslationService;
      var nameDispatch = this.DispatchAcceptedQuestPrefetchTranslationAsync(
          $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|Name|{questProgressSnapshot.QuestName}",
          sourceLanguage,
          scope,
          () => translationService.TranslateQuestTextAsync(
              questProgressSnapshot.QuestName,
              sourceLanguage,
              scope.TargetLanguageCode,
              scope.TranslationEngine,
              originContext: BuildAcceptedQuestOriginContext(questProgressSnapshot, "Name")),
          (translatedName, capturedScope, _) =>
          {
            if (string.IsNullOrWhiteSpace(translatedName))
            {
              return Task.CompletedTask;
            }

            var translatedPlate = existingQuestPlate.Clone();
            translatedPlate.TranslatedQuestName = translatedName;
            return this.ScheduleAcceptedQuestPrefetchPersistence(translatedPlate, capturedScope);
          });
      completions.Add(nameDispatch.Completion);
    }

    if (!string.IsNullOrWhiteSpace(existingQuestPlate.TranslatedQuestName))
    {
      this.LogAcceptedQuestPrefetchTranslationEvent(
          questProgressSnapshot,
          "Name",
          "skip-existing",
          sourceText: questProgressSnapshot.QuestName);
    }
    this.PrefetchAcceptedQuestObjectives(
        questProgressSnapshot,
        currentQuestSequenceText,
        existingQuestPlate,
        sourceLanguage,
        scope,
        completions);
    this.PrefetchAcceptedQuestCurrentMessage(
        questProgressSnapshot,
        currentQuestSequenceText,
        existingQuestPlate,
        sourceLanguage,
        scope,
        completions);
    this.PrefetchAcceptedQuestSummaries(
        questProgressSnapshot,
        currentQuestSequenceText,
        existingQuestPlate,
        sourceLanguage,
        scope,
        completions);
    this.PrefetchAcceptedQuestSystemRows(
        questProgressSnapshot,
        currentQuestSequenceText,
        existingQuestPlate,
        sourceLanguage,
        scope,
        completions);
    return Task.WhenAll(completions);
  }

  /// <summary>
  ///     Prefetches the current quest-body message for an accepted quest when it
  ///     is not yet persisted.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="existingQuestPlate">The existing persisted quest plate, if any.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private void PrefetchAcceptedQuestCurrentMessage(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      QuestPlate existingQuestPlate,
      SourceClientLanguage sourceLanguage,
      TranslationReuseScope scope,
      ICollection<Task> completions)
  {
    if (string.IsNullOrWhiteSpace(currentQuestSequenceText) ||
        !string.IsNullOrWhiteSpace(existingQuestPlate.TranslatedQuestMessage))
    {
      this.LogAcceptedQuestPrefetchTranslationEvent(
          questProgressSnapshot,
          "Message",
          string.IsNullOrWhiteSpace(currentQuestSequenceText)
              ? "skip-empty"
              : "skip-existing",
          sourceText: currentQuestSequenceText);
      return;
    }

    var translationService = TranslationService;
    var dispatchResult = this.DispatchAcceptedQuestPrefetchTranslationAsync(
        $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|Message|{currentQuestSequenceText}",
        sourceLanguage,
        scope,
        () => translationService.TranslateQuestTextAsync(
            currentQuestSequenceText,
            sourceLanguage,
            scope.TargetLanguageCode,
            scope.TranslationEngine,
            originContext: BuildAcceptedQuestOriginContext(
                questProgressSnapshot,
                "Message")),
        (translatedQuestMessage, capturedScope, fromCache) =>
        {
          this.LogAcceptedQuestPrefetchTranslationEvent(
              questProgressSnapshot,
              "Message",
              fromCache ? "cache-hit" : "resolved",
              sourceText: currentQuestSequenceText,
              translatedText: translatedQuestMessage);
          return this.ApplyAcceptedQuestMessageTranslation(
              questProgressSnapshot,
              currentQuestSequenceText,
              translatedQuestMessage,
              capturedScope);
        });
    completions.Add(dispatchResult.Completion);
    var dispatchResultValue = dispatchResult.Admission;
    if (dispatchResultValue is PrefetchTranslationDispatchResult.Queued or
        PrefetchTranslationDispatchResult.AlreadyPending)
    {
      this.LogAcceptedQuestPrefetchTranslationEvent(
          questProgressSnapshot,
          "Message",
          dispatchResultValue == PrefetchTranslationDispatchResult.Queued
              ? "queued"
              : "already-in-flight",
          sourceText: currentQuestSequenceText);
    }
  }

  /// <summary>
  ///     Prefetches all SEQ summary rows for an accepted quest.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="existingQuestPlate">The existing persisted quest plate, if any.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private void PrefetchAcceptedQuestSummaries(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      QuestPlate existingQuestPlate,
      SourceClientLanguage sourceLanguage,
      TranslationReuseScope scope,
      ICollection<Task> completions)
  {
    foreach (var questSequenceEntry in questProgressSnapshot.QuestSeqTexts)
    {
      if (string.IsNullOrWhiteSpace(questSequenceEntry.Text) ||
          TryGetTranslatedQuestPlateValue(
              existingQuestPlate.TranslatedSummaryRowsByKey,
              existingQuestPlate.TranslatedSummaries,
              questSequenceEntry.KeyText,
              questSequenceEntry.Text,
              out var translatedSummaryText) &&
          !string.IsNullOrWhiteSpace(translatedSummaryText))
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "Summary",
            string.IsNullOrWhiteSpace(questSequenceEntry.Text)
                ? "skip-empty"
                : "skip-existing",
            questSequenceEntry.KeyText,
            questSequenceEntry.Text);
        continue;
      }

      var translationService = TranslationService;
      var dispatchResult = this.DispatchAcceptedQuestPrefetchTranslationAsync(
          $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|Summary|{questSequenceEntry.KeyText}|{questSequenceEntry.Text}",
          sourceLanguage,
          scope,
          () => translationService.TranslateQuestTextAsync(
              questSequenceEntry.Text,
              sourceLanguage,
              scope.TargetLanguageCode,
              scope.TranslationEngine,
              originContext: BuildAcceptedQuestOriginContext(
                  questProgressSnapshot,
                  "Summary")),
          (translatedSummaryTextValue, capturedScope, fromCache) =>
          {
              this.LogAcceptedQuestPrefetchTranslationEvent(
                  questProgressSnapshot,
                  "Summary",
                  fromCache ? "cache-hit" : "resolved",
                  questSequenceEntry.KeyText,
                  questSequenceEntry.Text,
                  translatedSummaryTextValue);
              return this.ApplyAcceptedQuestSummaryTranslation(
                  questProgressSnapshot,
                  currentQuestSequenceText,
                  questSequenceEntry.KeyText,
                  questSequenceEntry.Text,
                  translatedSummaryTextValue,
                  capturedScope);
          });
      completions.Add(dispatchResult.Completion);
      var dispatchResultValue = dispatchResult.Admission;
      if (dispatchResultValue is PrefetchTranslationDispatchResult.Queued or
          PrefetchTranslationDispatchResult.AlreadyPending)
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "Summary",
            dispatchResultValue == PrefetchTranslationDispatchResult.Queued
                ? "queued"
                : "already-in-flight",
            questSequenceEntry.KeyText,
            questSequenceEntry.Text);
      }
    }
  }

  /// <summary>
  ///     Prefetches all TODO rows for an accepted quest.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="existingQuestPlate">The existing persisted quest plate, if any.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private void PrefetchAcceptedQuestObjectives(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      QuestPlate existingQuestPlate,
      SourceClientLanguage sourceLanguage,
      TranslationReuseScope scope,
      ICollection<Task> completions)
  {
    foreach (var questStep in questProgressSnapshot.QuestSteps)
    {
      if (string.IsNullOrWhiteSpace(questStep.Text) ||
          TryGetTranslatedQuestPlateValue(
              existingQuestPlate.TranslatedObjectiveRowsByKey,
              existingQuestPlate.TranslatedObjectives,
              questStep.KeyText,
              questStep.Text,
              out var translatedObjectiveText) &&
          !string.IsNullOrWhiteSpace(translatedObjectiveText))
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "Objective",
            string.IsNullOrWhiteSpace(questStep.Text)
                ? "skip-empty"
                : "skip-existing",
            questStep.KeyText,
            questStep.Text);
        continue;
      }

      var translationService = TranslationService;
      var dispatchResult = this.DispatchAcceptedQuestPrefetchTranslationAsync(
          $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|Objective|{questStep.KeyText}|{questStep.Text}",
          sourceLanguage,
          scope,
          () => translationService.TranslateQuestTextAsync(
              questStep.Text,
              sourceLanguage,
              scope.TargetLanguageCode,
              scope.TranslationEngine,
              originContext: BuildAcceptedQuestOriginContext(
                  questProgressSnapshot,
                  "Objective")),
          (translatedObjectiveTextValue, capturedScope, fromCache) =>
          {
              this.LogAcceptedQuestPrefetchTranslationEvent(
                  questProgressSnapshot,
                  "Objective",
                  fromCache ? "cache-hit" : "resolved",
                  questStep.KeyText,
                  questStep.Text,
                  translatedObjectiveTextValue);
              return this.ApplyAcceptedQuestObjectiveTranslation(
                  questProgressSnapshot,
                  currentQuestSequenceText,
                  questStep.KeyText,
                  questStep.Text,
                  translatedObjectiveTextValue,
                  capturedScope);
          });
      completions.Add(dispatchResult.Completion);
      var dispatchResultValue = dispatchResult.Admission;
      if (dispatchResultValue is PrefetchTranslationDispatchResult.Queued or
          PrefetchTranslationDispatchResult.AlreadyPending)
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "Objective",
            dispatchResultValue == PrefetchTranslationDispatchResult.Queued
                ? "queued"
                : "already-in-flight",
            questStep.KeyText,
            questStep.Text);
      }
    }
  }

  /// <summary>
  ///     Prefetches all SYSTEM rows for an accepted quest.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="existingQuestPlate">The existing persisted quest plate, if any.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private void PrefetchAcceptedQuestSystemRows(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      QuestPlate existingQuestPlate,
      SourceClientLanguage sourceLanguage,
      TranslationReuseScope scope,
      ICollection<Task> completions)
  {
    foreach (var questSystemText in questProgressSnapshot.QuestSystemTexts)
    {
      if (string.IsNullOrWhiteSpace(questSystemText.Text) ||
          TryGetTranslatedQuestPlateValue(
              existingQuestPlate.TranslatedSystemRowsByKey,
              existingQuestPlate.TranslatedSystemRows,
              questSystemText.KeyText,
              questSystemText.Text,
              out var translatedSystemRowText) &&
          !string.IsNullOrWhiteSpace(translatedSystemRowText))
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "System",
            string.IsNullOrWhiteSpace(questSystemText.Text)
                ? "skip-empty"
                : "skip-existing",
            questSystemText.KeyText,
            questSystemText.Text);
        continue;
      }

      var translationService = TranslationService;
      var dispatchResult = this.DispatchAcceptedQuestPrefetchTranslationAsync(
          $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|System|{questSystemText.KeyText}|{questSystemText.Text}",
          sourceLanguage,
          scope,
          () => translationService.TranslateQuestTextAsync(
              questSystemText.Text,
              sourceLanguage,
              scope.TargetLanguageCode,
              scope.TranslationEngine,
              originContext: BuildAcceptedQuestOriginContext(
                  questProgressSnapshot,
                  "System")),
          (translatedSystemTextValue, capturedScope, fromCache) =>
          {
              this.LogAcceptedQuestPrefetchTranslationEvent(
                  questProgressSnapshot,
                  "System",
                  fromCache ? "cache-hit" : "resolved",
                  questSystemText.KeyText,
                  questSystemText.Text,
                  translatedSystemTextValue);
              return this.ApplyAcceptedQuestSystemTranslation(
                  questProgressSnapshot,
                  currentQuestSequenceText,
                  questSystemText.KeyText,
                  questSystemText.Text,
                  translatedSystemTextValue,
                  capturedScope);
          });
      completions.Add(dispatchResult.Completion);
      var dispatchResultValue = dispatchResult.Admission;
      if (dispatchResultValue is PrefetchTranslationDispatchResult.Queued or
          PrefetchTranslationDispatchResult.AlreadyPending)
      {
        this.LogAcceptedQuestPrefetchTranslationEvent(
            questProgressSnapshot,
            "System",
            dispatchResultValue == PrefetchTranslationDispatchResult.Queued
                ? "queued"
                : "already-in-flight",
            questSystemText.KeyText,
            questSystemText.Text);
      }
    }
  }

  /// <summary>
  ///     Applies a prefetched current-message translation into the canonical
  ///     quest plate row.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="translatedQuestMessage">The translated quest message.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private Task ApplyAcceptedQuestMessageTranslation(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      string translatedQuestMessage,
      TranslationReuseScope scope)
  {
    if (string.IsNullOrWhiteSpace(currentQuestSequenceText) ||
        string.IsNullOrWhiteSpace(translatedQuestMessage))
    {
      return Task.CompletedTask;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        questProgressSnapshot,
        GetGameVersion());
    var questPlate = this.CreateAcceptedQuestPrefetchPlate(
        questCanonicalData,
        scope);
    questPlate.TranslatedQuestMessage = translatedQuestMessage;

    if (questCanonicalData.TryGetCurrentSequenceEntry(out var currentSequenceEntry))
    {
      questPlate.SetTranslatedSummaryText(
          currentSequenceEntry.KeyText,
          currentSequenceEntry.Text,
          translatedQuestMessage);
    }
    else
    {
      questPlate.SetTranslatedSummaryText(
          rowKey: null,
          sourceText: currentQuestSequenceText,
          translatedQuestMessage);
    }

    return this.ScheduleAcceptedQuestPrefetchPersistence(questPlate, scope);
  }

  /// <summary>
  ///     Applies a prefetched SEQ summary translation into the canonical quest
  ///     plate row.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="summaryRowKey">The canonical summary-row key.</param>
  /// <param name="originalSummaryText">The original summary text.</param>
  /// <param name="translatedSummaryText">The translated summary text.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private Task ApplyAcceptedQuestSummaryTranslation(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      string summaryRowKey,
      string originalSummaryText,
      string translatedSummaryText,
      TranslationReuseScope scope)
  {
    if (string.IsNullOrWhiteSpace(originalSummaryText) ||
        string.IsNullOrWhiteSpace(translatedSummaryText))
    {
      return Task.CompletedTask;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        questProgressSnapshot,
        GetGameVersion());
    var questPlate = this.CreateAcceptedQuestPrefetchPlate(
        questCanonicalData,
        scope);
    questPlate.SetTranslatedSummaryText(
        summaryRowKey,
        originalSummaryText,
        translatedSummaryText);

    if (string.Equals(
            originalSummaryText,
            currentQuestSequenceText,
            StringComparison.Ordinal))
    {
      questPlate.TranslatedQuestMessage = translatedSummaryText;
    }

    return this.ScheduleAcceptedQuestPrefetchPersistence(questPlate, scope);
  }

  /// <summary>
  ///     Applies a prefetched TODO translation into the canonical quest plate
  ///     row.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="objectiveRowKey">The canonical objective-row key.</param>
  /// <param name="originalObjectiveText">The original objective text.</param>
  /// <param name="translatedObjectiveText">The translated objective text.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private Task ApplyAcceptedQuestObjectiveTranslation(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      string objectiveRowKey,
      string originalObjectiveText,
      string translatedObjectiveText,
      TranslationReuseScope scope)
  {
    if (string.IsNullOrWhiteSpace(originalObjectiveText) ||
        string.IsNullOrWhiteSpace(translatedObjectiveText))
    {
      return Task.CompletedTask;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        questProgressSnapshot,
        GetGameVersion());
    var questPlate = this.CreateAcceptedQuestPrefetchPlate(
        questCanonicalData,
        scope);
    questPlate.SetTranslatedObjectiveText(
        objectiveRowKey,
        originalObjectiveText,
        translatedObjectiveText);
    return this.ScheduleAcceptedQuestPrefetchPersistence(questPlate, scope);
  }

  /// <summary>
  ///     Applies a prefetched SYSTEM-row translation into the canonical quest
  ///     plate row.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentQuestSequenceText">The current SEQ row text.</param>
  /// <param name="systemRowKey">The canonical SYSTEM-row key.</param>
  /// <param name="originalSystemText">The original SYSTEM-row text.</param>
  /// <param name="translatedSystemText">The translated SYSTEM-row text.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  private Task ApplyAcceptedQuestSystemTranslation(
      QuestProgressSnapshot questProgressSnapshot,
      string currentQuestSequenceText,
      string systemRowKey,
      string originalSystemText,
      string translatedSystemText,
      TranslationReuseScope scope)
  {
    if (string.IsNullOrWhiteSpace(originalSystemText) ||
        string.IsNullOrWhiteSpace(translatedSystemText))
    {
      return Task.CompletedTask;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        questProgressSnapshot,
        GetGameVersion());
    var questPlate = this.CreateAcceptedQuestPrefetchPlate(
        questCanonicalData,
        scope);
    questPlate.SetTranslatedSystemText(
        systemRowKey,
        originalSystemText,
        translatedSystemText);
    return this.ScheduleAcceptedQuestPrefetchPersistence(questPlate, scope);
  }

  /// <summary>
  ///     Creates the canonical accepted-quest quest plate snapshot used by the
  ///     background prefetch runtime.
  /// </summary>
  /// <param name="questCanonicalData">The canonical quest payload.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  /// <returns>The canonical quest plate snapshot.</returns>
  private QuestPlate CreateAcceptedQuestPrefetchPlate(
      QuestCanonicalData questCanonicalData,
      TranslationReuseScope scope)
  {
    return questCanonicalData.ToQuestPlate(
        scope.SourceLanguageCode,
        scope.TargetLanguageCode,
        scope.TranslationEngine!.Value,
        DateTime.Now);
  }

  /// <summary>
  ///     Admits a completed accepted-quest projection for coordinator-backed
  ///     persistence without synchronously touching the QuestPlate database.
  /// </summary>
  /// <param name="questPlate">The detached translated QuestPlate projection.</param>
  /// <param name="scope">The captured translation reuse scope.</param>
  private Task ScheduleAcceptedQuestPrefetchPersistence(
      QuestPlate questPlate,
      TranslationReuseScope scope)
  {
    var writer = this.questPlatePersistenceWriter;
    if (writer is null)
    {
      return Task.CompletedTask;
    }

    _ = writer.TryPersist(
        questPlate,
        scope,
        PersistencePriority.Background,
        out var completion);
    return completion;
  }

  /// <summary>
  ///     Adds the complete operation scope to one accepted-quest payload key.
  /// </summary>
  /// <param name="payloadIdentity">The existing payload identity.</param>
  /// <param name="scope">The immutable operation reuse scope.</param>
  /// <returns>The source-scoped broker key.</returns>
  private static string BuildAcceptedQuestScopedTranslationKey(
      string payloadIdentity,
      TranslationReuseScope scope)
  {
    return BuildTranslationReuseScopedKey(payloadIdentity, scope);
  }

  /// <summary>
  ///     Builds the diagnostic surface identity for one accepted-quest field.
  /// </summary>
  /// <param name="questProgressSnapshot">The accepted-quest progress snapshot.</param>
  /// <param name="fieldName">The translated field name.</param>
  /// <returns>The diagnostic surface identity.</returns>
  private static string BuildAcceptedQuestOriginContext(
      QuestProgressSnapshot questProgressSnapshot,
      string fieldName)
  {
    return $"AcceptedQuest/{questProgressSnapshot.QuestId}/{fieldName}";
  }

  /// <summary>
  ///     Dispatches one accepted-quest translation and retains its completion
  ///     through the broker callback and the resulting persistence terminal.
  /// </summary>
  /// <param name="payloadIdentity">The accepted-quest payload identity.</param>
  /// <param name="sourceLanguage">The operation-captured source contract.</param>
  /// <param name="scope">The operation-captured reuse scope.</param>
  /// <param name="resolver">The translation resolver.</param>
  /// <param name="onCompleted">The async persistence callback.</param>
  /// <returns>The broker admission and terminal completion.</returns>
  private (PrefetchTranslationDispatchResult Admission, Task Completion)
      DispatchAcceptedQuestPrefetchTranslationAsync(
          string payloadIdentity,
          SourceClientLanguage sourceLanguage,
          TranslationReuseScope scope,
          Func<Task<string>> resolver,
          Func<string, TranslationReuseScope, bool, Task> onCompleted)
  {
    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    if (!this.configuration.Translate ||
        !TranslationService.IsKnownCapturedSourceLanguage(sourceLanguage) ||
        !RuntimeLanguageHelper.LanguagesMatch(
            sourceLanguage.PersistenceCode,
            scope.SourceLanguageCode) ||
        string.IsNullOrWhiteSpace(scope.TargetLanguageCode) ||
        !scope.TranslationEngine.HasValue)
    {
      _ = completion.TrySetResult();
      return (PrefetchTranslationDispatchResult.Rejected, completion.Task);
    }

    var translationKey = BuildAcceptedQuestScopedTranslationKey(payloadIdentity, scope);
    if (this.TryGetQueuedTranslation(translationKey, out var cachedTranslation))
    {
      _ = this.CompleteAcceptedQuestPrefetchTranslationAsync(
          cachedTranslation,
          scope,
          fromCache: true,
          onCompleted,
          completion);
      return (PrefetchTranslationDispatchResult.Cached, completion.Task);
    }

    var admission = this.queuedTranslationBroker.TryQueueOrJoin(
        translationKey,
        resolver,
        translatedText => _ = this.CompleteAcceptedQuestPrefetchTranslationAsync(
            translatedText,
            scope,
            fromCache: false,
            onCompleted,
            completion),
        surfaceIdentity: "AcceptedQuestPrefetch",
        _ => _ = completion.TrySetResult(),
        retainExisting: false,
        tryRetainOnJoin: static () => true);
    return admission switch
    {
      QueuedTranslationAdmission.Accepted =>
          (PrefetchTranslationDispatchResult.Queued, completion.Task),
      QueuedTranslationAdmission.JoinedInFlight =>
          (PrefetchTranslationDispatchResult.AlreadyPending, completion.Task),
      _ => (PrefetchTranslationDispatchResult.Rejected, Task.CompletedTask),
    };
  }

  /// <summary>
  ///     Completes a broker subscriber only after its persistence callback has
  ///     reached a terminal state.
  /// </summary>
  private async Task CompleteAcceptedQuestPrefetchTranslationAsync(
      string translatedText,
      TranslationReuseScope scope,
      bool fromCache,
      Func<string, TranslationReuseScope, bool, Task> onCompleted,
      TaskCompletionSource completion)
  {
    try
    {
      await onCompleted(translatedText, scope, fromCache).ConfigureAwait(false);
      _ = completion.TrySetResult();
    }
    catch (Exception exception)
    {
      _ = completion.TrySetException(exception);
    }
  }

  /// <summary>
  ///     Dispatches accepted-quest work through the production scoped prefetch
  ///     orchestrator.
  /// </summary>
  /// <param name="payloadIdentity">The accepted-quest payload identity.</param>
  /// <param name="sourceLanguage">The operation-captured source contract.</param>
  /// <param name="scope">The operation-captured reuse scope.</param>
  /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
  /// <param name="queueTranslation">The shared broker queue operation.</param>
  /// <param name="resolver">The translation resolver.</param>
  /// <param name="onCompleted">The persistence callback.</param>
  /// <returns>The production dispatch result.</returns>
  internal static PrefetchTranslationDispatchResult
      DispatchAcceptedQuestPrefetchTranslation(
          string payloadIdentity,
          SourceClientLanguage sourceLanguage,
          TranslationReuseScope scope,
          TryGetPrefetchTranslationDelegate tryGetTranslation,
          QueuePrefetchTranslationDelegate queueTranslation,
          Func<string> resolver,
          Action<string, TranslationReuseScope, bool> onCompleted)
  {
    return DispatchScopedPrefetchTranslation(
        BuildAcceptedQuestScopedTranslationKey(payloadIdentity, scope),
        sourceLanguage,
        scope,
        tryGetTranslation,
        queueTranslation,
        resolver,
        onCompleted);
  }

  /// <summary>
  ///     Captures live scope and runs one production accepted-quest operation
  ///     from canonical persistence through name broker completion.
  /// </summary>
  /// <param name="questCanonicalData">The canonical quest payload.</param>
  /// <param name="sourceLanguageResolver">Resolves the live client source.</param>
  /// <param name="configuration">The live translation configuration.</param>
  /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
  /// <param name="queueTranslation">The shared broker queue operation.</param>
  /// <param name="translate">The production translation operation.</param>
  /// <param name="findRow">The production quest-row lookup.</param>
  /// <param name="findRowByName">The production quest-row name lookup.</param>
  /// <param name="persistCanonicalRow">The canonical-row persistence operation.</param>
  /// <param name="persistNameRow">The translated-name persistence operation.</param>
  /// <param name="sourceLanguage">The captured source contract.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="existingRow">The canonical row used by sibling work units.</param>
  /// <returns>The production dispatch result.</returns>
  internal static PrefetchTranslationDispatchResult
      RunAcceptedQuestPrefetchOperationEntry(
          QuestCanonicalData questCanonicalData,
          Func<SourceClientLanguage?> sourceLanguageResolver,
          Config configuration,
          TryGetPrefetchTranslationDelegate tryGetTranslation,
          QueuePrefetchTranslationDelegate queueTranslation,
          ResolvePrefetchTranslationDelegate translate,
          Func<QuestPlate, QuestPlate?> findRow,
          Func<QuestPlate, QuestPlate?> findRowByName,
          Action<QuestPlate> persistCanonicalRow,
          Action<QuestPlate, bool> persistNameRow,
          out SourceClientLanguage sourceLanguage,
          out TranslationReuseScope scope,
          out QuestPlate existingRow)
  {
    if (!TryCapturePrefetchOperationScope(
            sourceLanguageResolver,
            configuration,
            out sourceLanguage,
            out scope))
    {
      existingRow = null!;
      return PrefetchTranslationDispatchResult.Rejected;
    }

    return RunAcceptedQuestPrefetchOperationEntry(
        questCanonicalData,
        sourceLanguage,
        scope,
        tryGetTranslation,
        queueTranslation,
        translate,
        findRow,
        findRowByName,
        persistCanonicalRow,
        persistNameRow,
        out existingRow);
  }

  /// <summary>
  ///     Runs one captured accepted-quest operation from canonical persistence
  ///     through name broker completion.
  /// </summary>
  /// <param name="questCanonicalData">The canonical quest payload.</param>
  /// <param name="sourceLanguage">The operation-captured source contract.</param>
  /// <param name="scope">The operation-captured reuse scope.</param>
  /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
  /// <param name="queueTranslation">The shared broker queue operation.</param>
  /// <param name="translate">The production translation operation.</param>
  /// <param name="findRow">The production quest-row lookup.</param>
  /// <param name="findRowByName">The production quest-row name lookup.</param>
  /// <param name="persistCanonicalRow">The canonical-row persistence operation.</param>
  /// <param name="persistNameRow">The translated-name persistence operation.</param>
  /// <param name="existingRow">The canonical row used by sibling work units.</param>
  /// <returns>The production dispatch result.</returns>
  private static PrefetchTranslationDispatchResult
      RunAcceptedQuestPrefetchOperationEntry(
          QuestCanonicalData questCanonicalData,
          SourceClientLanguage sourceLanguage,
          TranslationReuseScope scope,
          TryGetPrefetchTranslationDelegate tryGetTranslation,
          QueuePrefetchTranslationDelegate queueTranslation,
          ResolvePrefetchTranslationDelegate translate,
          Func<QuestPlate, QuestPlate?> findRow,
          Func<QuestPlate, QuestPlate?> findRowByName,
          Action<QuestPlate> persistCanonicalRow,
          Action<QuestPlate, bool> persistNameRow,
          out QuestPlate existingRow)
  {
    if (!IsValidCapturedPrefetchScope(sourceLanguage, scope))
    {
      existingRow = null!;
      return PrefetchTranslationDispatchResult.Rejected;
    }

    var canonicalQuestPlate = questCanonicalData.ToQuestPlate(
        scope.SourceLanguageCode,
        scope.TargetLanguageCode,
        scope.TranslationEngine!.Value,
        DateTime.Now);
    persistCanonicalRow(canonicalQuestPlate);
    existingRow = findRow(canonicalQuestPlate) ??
                  findRowByName(canonicalQuestPlate) ??
                  canonicalQuestPlate;

    if (!string.IsNullOrWhiteSpace(existingRow.TranslatedQuestName))
    {
      return PrefetchTranslationDispatchResult.Rejected;
    }

    var questProgressSnapshot = questCanonicalData.QuestProgressSnapshot;
    return DispatchAcceptedQuestPrefetchTranslation(
        $"AcceptedQuestPrefetch|{questProgressSnapshot.CacheKey}|Name|{questProgressSnapshot.QuestName}",
        sourceLanguage,
        scope,
        tryGetTranslation,
        queueTranslation,
        () => translate(
            questProgressSnapshot.QuestName,
            sourceLanguage,
            scope.TargetLanguageCode,
            BuildAcceptedQuestOriginContext(
                questProgressSnapshot,
                "Name")),
        (translatedQuestName, capturedScope, fromCache) =>
        {
          if (string.IsNullOrWhiteSpace(translatedQuestName))
          {
            return;
          }

          var questPlate = questCanonicalData.ToQuestPlate(
              capturedScope.SourceLanguageCode,
              capturedScope.TargetLanguageCode,
              capturedScope.TranslationEngine!.Value,
              DateTime.Now);
          questPlate.TranslatedQuestName = translatedQuestName;
          persistNameRow(questPlate, fromCache);
        });
  }

  /// <summary>
  ///     Emits the current canonical accepted-quest payload and its projected
  ///     quest-plate shape into a purpose-named diagnostic file next to the DB.
  /// </summary>
  /// <param name="questCanonicalData">The canonical quest payload.</param>
  /// <param name="questPlate">The projected quest plate.</param>
  private void EmitAcceptedQuestPrefetchDiagnostic(
      QuestCanonicalData questCanonicalData,
      QuestPlate questPlate)
  {
    if (!AcceptedQuestPrefetchEmitCanonicalDiagnostic ||
        questCanonicalData == null ||
        questPlate == null)
    {
      return;
    }

    var builder = new StringBuilder();
    questPlate.UpdateFieldsAsText(prettyPrint: true);
    builder.AppendLine(questCanonicalData.ToString());
    builder.AppendLine();
    builder.AppendLine("ProjectedQuestPlate");
    builder.AppendLine(questPlate.ToString());

    DiagnosticFileEmitter.Emit(
        "accepted-quest-prefetch-canonical",
        $"{questCanonicalData.QuestProgressSnapshot.QuestId}:{questCanonicalData.QuestProgressSnapshot.QuestName}",
        builder.ToString());
  }

  /// <summary>
  ///     Tries to resolve the current SEQ entry for the supplied quest snapshot.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="currentSequenceEntry">The current SEQ entry, when found.</param>
  /// <returns>True when a current SEQ entry could be resolved.</returns>
  /// <summary>
  ///     Tries to resolve an existing translated row using canonical row-keyed
  ///     storage first and legacy text-keyed storage second.
  /// </summary>
  /// <param name="canonicalRows">The canonical translated dictionary.</param>
  /// <param name="legacyRows">The legacy translated dictionary.</param>
  /// <param name="rowKey">The canonical row key.</param>
  /// <param name="sourceText">The legacy source text key.</param>
  /// <param name="translatedText">The resolved translated text.</param>
  /// <returns>True when a translated value was found.</returns>
  private static bool TryGetTranslatedQuestPlateValue(
      IReadOnlyDictionary<string, string> canonicalRows,
      IReadOnlyDictionary<string, string> legacyRows,
      string rowKey,
      string sourceText,
      out string translatedText)
  {
    translatedText = string.Empty;

    if (!string.IsNullOrWhiteSpace(rowKey) &&
        canonicalRows.TryGetValue(rowKey, out translatedText) &&
        !string.IsNullOrWhiteSpace(translatedText))
    {
      return true;
    }

    if (!string.IsNullOrWhiteSpace(sourceText) &&
        legacyRows.TryGetValue(sourceText, out translatedText) &&
        !string.IsNullOrWhiteSpace(translatedText))
    {
      return true;
    }

    translatedText = string.Empty;
    return false;
  }

  /// <summary>
  /// Emits a concise accepted-quest prefetch activity event to the accepted
  /// quest diagnostic file and, when enabled, to the Dalamud log.
  /// </summary>
  /// <param name="phase">The lifecycle phase being logged.</param>
  /// <param name="questId">The quest id.</param>
  /// <param name="questName">The quest name when available.</param>
  /// <param name="detail">Additional structured detail.</param>
  private void LogAcceptedQuestPrefetchEvent(
      string phase,
      uint questId,
      string? questName = null,
      string? detail = null)
  {
    var questLabel = string.IsNullOrWhiteSpace(questName)
        ? questId.ToString(CultureInfo.InvariantCulture)
        : $"{questId}:{questName}";
    var content =
        $"phase={phase}{Environment.NewLine}quest={questLabel}{Environment.NewLine}detail={detail ?? string.Empty}";
    if (AcceptedQuestPrefetchEmitDalamudLog &&
        ShouldEmitAcceptedQuestPrefetchDalamudLog(phase) &&
        string.Equals(phase, "resolve-failed", StringComparison.Ordinal))
    {
      PluginRuntimeLog.Debug(
          "AcceptedQuestPrefetch",
          $"phase={phase} quest='{questLabel}' detail='{detail ?? string.Empty}'");
    }
    else if (AcceptedQuestPrefetchEmitDalamudLog &&
             ShouldEmitAcceptedQuestPrefetchDalamudLog(phase))
    {
      PluginRuntimeLog.Debug(
          "AcceptedQuestPrefetch",
          $"phase={phase} quest='{questLabel}' detail='{detail ?? string.Empty}'");
    }

    DiagnosticFileEmitter.Emit(
        "accepted-quest-prefetch-activity",
        questLabel,
        content);
  }

  /// <summary>
  /// Determines whether one accepted-quest prefetch phase should be mirrored
  /// to the main Dalamud log in addition to the diagnostic file.
  /// </summary>
  /// <param name="phase">The lifecycle phase being logged.</param>
  /// <returns><c>true</c> when the phase should appear in the Dalamud log.</returns>
  internal static bool ShouldEmitAcceptedQuestPrefetchDalamudLog(string phase)
  {
    return phase is "request-queued" or
        "request-skip-duplicate" or
        "resolved" or
        "resolve-failed" or
        "translation-queued" or
        "translation-already-in-flight" or
        "translation-cache-hit" or
        "translation-resolved" ||
        phase.EndsWith("-failed", StringComparison.Ordinal);
  }

  /// <summary>
  /// Emits a translation-stage accepted-quest prefetch event for one canonical
  /// quest field or row.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest snapshot.</param>
  /// <param name="category">The translation category.</param>
  /// <param name="phase">The translation phase.</param>
  /// <param name="rowKey">The optional row key.</param>
  /// <param name="sourceText">The source text.</param>
  /// <param name="translatedText">The translated text, when resolved.</param>
  private void LogAcceptedQuestPrefetchTranslationEvent(
      QuestProgressSnapshot questProgressSnapshot,
      string category,
      string phase,
      string? rowKey = null,
      string? sourceText = null,
      string? translatedText = null)
  {
    var detail =
        $"category={category}, rowKey={rowKey ?? string.Empty}, sourceLen={sourceText?.Length ?? 0}, translatedLen={translatedText?.Length ?? 0}, cacheKey={questProgressSnapshot.CacheKey}";
    this.LogAcceptedQuestPrefetchEvent(
        $"translation-{phase}",
        questProgressSnapshot.QuestId,
        questProgressSnapshot.QuestName,
        detail);
  }

  /// <summary>
  ///     Collects the currently accepted quest ids from the live quest manager.
  /// </summary>
  /// <param name="acceptedQuestIds">The accepted quest ids.</param>
  /// <returns>True when at least one accepted quest was collected.</returns>
  private static unsafe bool TryCollectAcceptedQuestIds(
      out List<uint> acceptedQuestIds)
  {
    acceptedQuestIds = [];
    var questManager = QuestManager.Instance();
    if (questManager == null)
    {
      return false;
    }

    HashSet<uint> seenQuestIds = [];
    foreach (ref QuestWork questWork in questManager->NormalQuests)
    {
      if (questWork.QuestId != 0 &&
          seenQuestIds.Add(questWork.QuestId))
      {
        acceptedQuestIds.Add(questWork.QuestId);
      }
    }

    foreach (ref DailyQuestWork dailyQuestWork in questManager->DailyQuests)
    {
      if (dailyQuestWork.QuestId != 0 &&
          seenQuestIds.Add(dailyQuestWork.QuestId))
      {
        acceptedQuestIds.Add(dailyQuestWork.QuestId);
      }
    }

    acceptedQuestIds.Sort();
    return acceptedQuestIds.Count > 0;
  }

  /// <summary>
  ///     Builds a stable signature for the currently accepted quests, including
  ///     their live sequence.
  /// </summary>
  /// <param name="acceptedQuestIds">The accepted quest ids.</param>
  /// <returns>The stable accepted-quest signature.</returns>
  private static string BuildAcceptedQuestSignature(
      IReadOnlyCollection<uint> acceptedQuestIds)
  {
    return BuildAcceptedQuestSignature(
        acceptedQuestIds,
        QuestManager.GetQuestSequence,
        TryResolveAcceptedQuestTodoSignature);
  }

  /// <summary>
  ///     Builds a stable accepted-quest signature from supplied live state
  ///     resolvers.
  /// </summary>
  /// <param name="acceptedQuestIds">The accepted quest ids.</param>
  /// <param name="questSequenceResolver">Resolves the live quest sequence.</param>
  /// <param name="todoSignatureResolver">Resolves live TODO progress state.</param>
  /// <returns>The stable accepted-quest signature.</returns>
  internal static string BuildAcceptedQuestSignature(
      IReadOnlyCollection<uint> acceptedQuestIds,
      Func<uint, byte> questSequenceResolver,
      Func<uint, string?> todoSignatureResolver)
  {
    if (acceptedQuestIds.Count == 0)
    {
      return string.Empty;
    }

    return string.Join(
        "|",
        acceptedQuestIds.Select(questId =>
        {
          var questSequence = questSequenceResolver(questId);
          var todoSignature = todoSignatureResolver(questId);
          return string.IsNullOrWhiteSpace(todoSignature)
              ? $"{questId}:{questSequence}"
              : $"{questId}:{questSequence}:{todoSignature}";
        }));
  }

  /// <summary>
  ///     Attempts to resolve live TODO state for an accepted quest.
  /// </summary>
  /// <param name="questId">The accepted quest id.</param>
  /// <returns>The live TODO signature, or null when unavailable.</returns>
  private static string? TryResolveAcceptedQuestTodoSignature(uint questId)
  {
    try
    {
      unsafe
      {
        return QuestTodoProgressResolver.TryResolveQuestTodoProgress(
            questId,
            out var snapshot)
            ? snapshot.CacheKey
            : null;
      }
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Debug(
          "[AcceptedQuestPrefetch] Could not resolve live TODO signature " +
          $"for quest '{questId}': {exception.Message}");
      return null;
    }
  }

  private readonly record struct AcceptedQuestPrefetchWorkItem(
      QuestProgressCapture QuestProgressCapture,
      SourceClientLanguage SourceLanguage,
      TranslationReuseScope Scope,
      string GameVersion,
      bool RunCanonicalPrefetch,
      bool GenerateDialogueMetadata,
      DateTime ObservedAtUtc,
      int Generation,
      CancellationToken GenerationCancellationToken);

  private readonly record struct AcceptedQuestDialogueMetadataWorkItem(
      QuestProgressSnapshot QuestProgressSnapshot,
      SourceClientLanguage SourceLanguage,
      string GameVersion,
      string DerivationVersion,
      DateTime ObservedAtUtc,
      int Generation,
      CancellationToken GenerationCancellationToken);
}


