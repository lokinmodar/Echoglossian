// <copyright file="ToDoListHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Handles the ToDoList quest addon runtime using only QuestManager,
///     canonical quest data, and persisted quest plates.
/// </summary>
internal sealed class ToDoListHandler : QuestAddonHandlerBase
{
  private const string EmptyObjective = "???";

  private const string ToDoListAddonName = "_ToDoList";

  private const string ToDoListHoverPrefix = "ToDoList-";

  private static readonly TimeSpan ToDoListRetryInterval =
      TimeSpan.FromSeconds(2);

  private readonly Dictionary<string, ToDoRuntimeEntry> toDoRuntimeEntries = [];
  private readonly Dictionary<string, string> toDoQuestDiagnosticStates = [];
  private readonly Dictionary<string, string> toDoNativeReplacements = [];

  private readonly QuestWaitingNotificationGate toDoListWaitingNotificationGate
      = new();

  private bool currentToDoListDataReady;
  private bool hasPendingToDoListTranslations;

  private JournalTranslationDisplayMode? lastAppliedDisplayMode;
  private string? lastVisibleToDoRequestedUpdateSignature;

  private DateTime nextToDoListRetryUtc = DateTime.MinValue;

  /// <summary>
  ///     Initializes a new instance of the <see cref="ToDoListHandler" /> class.
  /// </summary>
  /// <param name="dependencies">The shared quest-handler dependencies.</param>
  public ToDoListHandler(QuestAddonHandlerDependencies dependencies)
      : base(dependencies)
  {
    this.RegisterHandler(AddonEvent.PostRequestedUpdate, this.OnToDoListEvent);
    this.RegisterHandler(AddonEvent.PreRequestedUpdate, this.OnToDoListEvent);
    this.RegisterHandler(AddonEvent.PreDraw, this.OnToDoListPreDrawEvent);
    this.RegisterHandler(AddonEvent.PreHide, this.OnToDoListCleanupEvent);
    this.RegisterHandler(AddonEvent.PreFinalize, this.OnToDoListCleanupEvent);
  }

  /// <summary>
  ///     Gets whether the ToDoList family should use hover tooltips.
  /// </summary>
  private bool ToDoListUsesHoverTooltips =>
      QuestAddonModeHelpers.UsesHoverTooltips(
          this.Config.ToDoListTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether the ToDoList family should write translated text into the
  ///     native addon.
  /// </summary>
  private bool ToDoListWritesNativeTranslation =>
      QuestAddonModeHelpers.WritesNativeTranslation(
          this.Config.ToDoListTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether the ToDoList family hover tooltips should show the
  ///     original text.
  /// </summary>
  private bool ToDoListHoverShowsOriginal =>
      QuestAddonModeHelpers.ShowsOriginalTooltips(
          this.Config.ToDoListTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether translated ToDoList text should be normalized before
  ///     being written into the native UI.
  /// </summary>
  private bool ToDoListShouldRemoveDiacritics =>
      QuestAddonModeHelpers.ShouldRemoveDiacritics(
          this.Config.ToDoListTranslationDisplayMode,
          this.Config.RemoveDiacriticsWhenUsingReplacementQuest,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Refreshes the ToDoList runtime from canonical quest data and the DB.
  /// </summary>
  private unsafe void RefreshToDoList()
  {
    if (!TryGetVisibleToDoList(out var todoList))
    {
      return;
    }

    if (!this.Config.TranslateToDoList ||
        this.DisableTranslationAccordingToState())
    {
      this.RestoreToDoListOriginals(todoList);
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
      this.currentToDoListDataReady = false;
      this.lastAppliedDisplayMode = null;
      this.lastVisibleToDoRequestedUpdateSignature = null;
      return;
    }

    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage))
    {
      return;
    }

    var visibleQuests = this.CollectVisibleToDoQuests(todoList);
    var visibleSignature =
        this.BuildVisibleToDoRequestedUpdateSignature(visibleQuests);
    var runtimeEntries = new Dictionary<string, ToDoRuntimeEntry>(
        StringComparer.Ordinal);
    HashSet<string> blockingQuestLabels = new(StringComparer.Ordinal);

    foreach (var visibleQuest in visibleQuests)
    {
      if (!this.TryResolveVisibleQuestEntries(
              visibleQuest,
              sourceLanguage,
              out var resolvedEntries,
              out var blockingQuestLabel))
      {
        blockingQuestLabels.Add(blockingQuestLabel);
      }

      foreach (var resolvedEntry in resolvedEntries)
      {
        runtimeEntries[resolvedEntry.Key] = resolvedEntry;
      }
    }

    foreach (var previousEntry in this.toDoRuntimeEntries.Values)
    {
      if ((!runtimeEntries.TryGetValue(previousEntry.Key, out var incomingEntry) ||
           !string.Equals(incomingEntry.OriginalText, previousEntry.OriginalText, StringComparison.Ordinal)) &&
          this.toDoNativeReplacements.ContainsKey(previousEntry.Key))
      {
        this.RestoreToDoRowIfOwned(todoList, previousEntry);
      }
    }

    this.toDoRuntimeEntries.Clear();
    foreach (var (entryKey, entryValue) in runtimeEntries)
    {
      this.toDoRuntimeEntries[entryKey] = entryValue;
    }

    var availability = ToDoListRuntimeAvailability.FromCounts(
        runtimeEntries.Count,
        blockingQuestLabels.Count);
    this.currentToDoListDataReady = availability.HasRenderableEntries;
    this.hasPendingToDoListTranslations =
        availability.HasPendingTranslations;
    this.lastVisibleToDoRequestedUpdateSignature =
        runtimeEntries.Count > 0
            ? visibleSignature
            : null;

    if (!availability.HasRenderableEntries)
    {
      this.nextToDoListRetryUtc = availability.HasPendingTranslations
          ? DateTime.UtcNow + ToDoListRetryInterval
          : DateTime.MinValue;
      this.RestoreToDoListOriginals(todoList);
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
      this.lastAppliedDisplayMode = null;
      if (availability.HasPendingTranslations)
      {
        this.NotifyToDoListWaitingForQuestData(blockingQuestLabels);
      }
      else
      {
        this.ClearToDoListWaitingState();
      }

      return;
    }

    if (availability.HasPendingTranslations)
    {
      this.nextToDoListRetryUtc = DateTime.UtcNow + ToDoListRetryInterval;
      this.NotifyToDoListWaitingForQuestData(blockingQuestLabels);
    }
    else
    {
      this.nextToDoListRetryUtc = DateTime.MinValue;
      this.ClearToDoListWaitingState();
    }

    this.ApplyToDoListPresentation(todoList);
  }

  /// <summary>
  ///     Tries to resolve the live ToDoList addon when it is visible.
  /// </summary>
  /// <param name="todoList">The live addon pointer.</param>
  /// <returns>True when the visible addon was resolved.</returns>
  private static unsafe bool TryGetVisibleToDoList(out AtkUnitBase* todoList)
  {
    todoList = AtkStage.Instance()->RaptureAtkUnitManager->GetAddonByName(
        ToDoListAddonName);
    return todoList != null && todoList->IsVisible;
  }

  /// <summary>
  ///     Collects the currently visible quest rows and objective rows from the
  ///     ToDoList addon.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <returns>The visible quest rows grouped with their objective rows.</returns>
  private unsafe List<ToDoVisibleQuest> CollectVisibleToDoQuests(
      AtkUnitBase* todoList)
  {
    List<ToDoItem> questNameRows = [];
    List<ToDoItem> objectiveRows = [];
    List<ToDoItem> levelQuestObjectiveRows = [];

    for (var i = 0; i < todoList->UldManager.NodeListCount; i++)
    {
      var outerNode = todoList->UldManager.NodeList[i];
      if (outerNode == null || !outerNode->IsVisible())
      {
        continue;
      }

      if (outerNode->Type == NodeType.Collision ||
          outerNode->Type == NodeType.Res)
      {
        continue;
      }

      var nodeId = outerNode->NodeId;
      if (IsDutyOrFateRow(nodeId))
      {
        continue;
      }

      var componentNode = outerNode->GetAsAtkComponentNode();
      if (componentNode == null || componentNode->Component == null)
      {
        continue;
      }

      for (var j = 0; j < componentNode->Component->UldManager.NodeListCount; j++)
      {
        var childNode = componentNode->Component->UldManager.NodeList[j];
        if (childNode == null ||
            !childNode->IsVisible() ||
            childNode->Type != NodeType.Text)
        {
          continue;
        }

        var childNodeId = childNode->NodeId;
        var originalStepText = ReadToDoText(childNode->GetAsAtkTextNode());
        if (string.IsNullOrWhiteSpace(originalStepText))
        {
          continue;
        }

        if (IsValidTimeFormat(originalStepText))
        {
          continue;
        }

        if (nodeId == 4 && childNodeId == 8)
        {
          continue;
        }

        var todoItem = new ToDoItem(
            originalStepText,
            i,
            j,
            nodeId);

        if (nodeId > 60000 ||
            (nodeId == 4 && childNodeId == 3) ||
            (nodeId == 6 && childNodeId == 2))
        {
          questNameRows.Add(todoItem);
        }
        else if (nodeId == 4 || nodeId == 5)
        {
          levelQuestObjectiveRows.Add(todoItem);
        }
        else
        {
          objectiveRows.Add(todoItem);
        }
      }
    }

    objectiveRows.Reverse();

    List<ToDoVisibleQuest> visibleQuests = [];
    var objectiveIndex = 0;
    foreach (var questNameRow in questNameRows)
    {
      List<ToDoItem> questObjectives = [];
      if (objectiveIndex < objectiveRows.Count)
      {
        var currentObjective = objectiveRows[objectiveIndex];
        questObjectives.Add(currentObjective);
        questObjectives = this.GetQuestObjectives(
            currentObjective.NodeId,
            objectiveIndex,
            objectiveRows,
            questObjectives);
      }

      objectiveIndex += questObjectives.Count;
      if (questNameRow.NodeId == 4)
      {
        questObjectives.AddRange(levelQuestObjectiveRows);
      }

      visibleQuests.Add(
          new ToDoVisibleQuest(
              questNameRow,
              questObjectives));
    }

    return visibleQuests;
  }

  /// <summary>Identifies the Duty and FATE components excluded from quest indexing.</summary>
  /// <param name="nodeId">The live outer component ID.</param>
  /// <returns>True when the component is owned by the Duty or FATE section.</returns>
  internal static bool IsDutyOrFateRow(uint nodeId)
  {
    // 73,001 and 63,101 are the FATE title and detail components.
    // 21,001 is still a quest objective, for quest title 70,010.
    return nodeId is 7 or 8 or 9 or 11 or 12 or 63101 or 73001
        or (>= 22001 and <= 22010);
  }

  /// <summary>
  ///     Gets the contiguous objective block that belongs to a quest row.
  /// </summary>
  /// <param name="currentObjectiveNode">The current node identifier.</param>
  /// <param name="objectiveIndex">The current objective index.</param>
  /// <param name="objectiveRows">The full objective list.</param>
  /// <param name="questObjectives">The objectives collected for this quest.</param>
  /// <returns>The collected quest objectives.</returns>
  private List<ToDoItem> GetQuestObjectives(
      uint currentObjectiveNode,
      int objectiveIndex,
      List<ToDoItem> objectiveRows,
      List<ToDoItem> questObjectives)
  {
    var currentIndex = objectiveIndex + 1;
    if (currentIndex >= objectiveRows.Count)
    {
      return questObjectives;
    }

    var objective = objectiveRows[currentIndex];
    if (Math.Abs((long)currentObjectiveNode - objective.NodeId) > 1)
    {
      return questObjectives;
    }

    questObjectives.Add(objective);
    return this.GetQuestObjectives(
        objective.NodeId,
        currentIndex,
        objectiveRows,
        questObjectives);
  }

  /// <summary>
  ///     Resolves the visible quest row and its objective rows entirely from
  ///     canonical quest data and persisted quest plates.
  /// </summary>
  /// <param name="visibleQuest">The visible quest row and grouped objectives.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="runtimeEntries">The resolved runtime entries.</param>
  /// <param name="blockingQuestLabel">
  ///     The quest label to use if this visible quest blocks activation.
  /// </param>
  /// <returns>
  ///     <c>true</c> when every required translated payload is already stored
  ///     in the DB.
  /// </returns>
  private bool TryResolveVisibleQuestEntries(
      ToDoVisibleQuest visibleQuest,
      SourceClientLanguage sourceLanguage,
      out List<ToDoRuntimeEntry> runtimeEntries,
      out string blockingQuestLabel)
  {
    runtimeEntries = [];

    var originalQuestText = this.ResolveOriginalToDoText(visibleQuest.QuestRow);
    blockingQuestLabel = originalQuestText;
    var diagnosticKey = this.BuildToDoQuestDiagnosticKey(
        visibleQuest.QuestRow,
        originalQuestText);
    var objectiveRows = visibleQuest.Objectives
        .Select(
            objectiveRow => (
                ObjectiveRow: objectiveRow,
                OriginalText: this.ResolveOriginalToDoText(objectiveRow)))
        .ToArray();

    if (!QuestTodoProgressResolver.TryResolveQuestTodoProgress(
            originalQuestText,
            out var todoProgressSnapshot))
    {
      var resolvedFallbackQuestTitle =
          this.TryResolveToDoListFallbackQuestTitle(
              visibleQuest,
              sourceLanguage,
              out var fallbackTranslatedQuestTitle);
      var trackableObjectiveCount = objectiveRows.Count(
          objectiveRow => this.ShouldTrackObjectiveRow(objectiveRow.OriginalText));
      var shouldRequestAcceptedQuestPrefetch =
          ShouldRequestAcceptedQuestPrefetchWhenTodoProgressUnavailable(
              resolvedFallbackQuestTitle);
      var shouldKeepRetryingWithoutTodoProgress =
          ShouldKeepRetryingWithoutTodoProgress(
              resolvedFallbackQuestTitle,
              trackableObjectiveCount);
      if (shouldRequestAcceptedQuestPrefetch &&
          QuestLuminaResolver.TryResolveQuestId(
              originalQuestText,
              out var pendingQuestIdText) &&
          QuestProgressResolver.TryResolveAcceptedQuestId(
              pendingQuestIdText,
              out var acceptedQuestId))
      {
        this.LogToDoQuestDiagnosticState(
            diagnosticKey,
            string.Create(
                CultureInfo.InvariantCulture,
                $"pending-prefetch|{acceptedQuestId}"),
            "request-prefetch questId={QuestId} title='{QuestTitle}' reason='todo-progress-unavailable'",
            acceptedQuestId,
            this.SummarizeDiagnosticText(originalQuestText));
        this.RequestAcceptedQuestPrefetch(acceptedQuestId);
      }
      else if (shouldRequestAcceptedQuestPrefetch)
      {
        this.LogToDoQuestDiagnosticState(
            diagnosticKey,
            "pending-noacceptedquest|todo-progress-unavailable",
            "resolve-pending title='{QuestTitle}' reason='todo-progress-unavailable'",
            this.SummarizeDiagnosticText(originalQuestText));
      }

      if (resolvedFallbackQuestTitle)
      {
        this.LogToDoQuestDiagnosticState(
            diagnosticKey,
            string.Create(
                CultureInfo.InvariantCulture,
                $"fallback|{trackableObjectiveCount}|{shouldRequestAcceptedQuestPrefetch}|{shouldKeepRetryingWithoutTodoProgress}"),
            "resolve-fallback title='{QuestTitle}' translatedReady=true trackableObjectiveCount={ObjectiveCount} requestPrefetch={RequestPrefetch} retryLocal={RetryLocal}",
            this.SummarizeDiagnosticText(originalQuestText),
            trackableObjectiveCount,
            shouldRequestAcceptedQuestPrefetch,
            shouldKeepRetryingWithoutTodoProgress);
      }

      runtimeEntries.Add(
          this.CreateQuestRuntimeEntry(
              visibleQuest.QuestRow,
              progressKey: string.Empty,
              originalQuestText,
              resolvedFallbackQuestTitle
                  ? fallbackTranslatedQuestTitle
                  : originalQuestText,
              translatedPayloadReady: resolvedFallbackQuestTitle));

      foreach (var objectiveRow in objectiveRows)
      {
        runtimeEntries.Add(
            this.CreateObjectiveRuntimeEntry(
                objectiveRow.ObjectiveRow,
                progressKey: string.Empty,
                objectiveRow.OriginalText,
                objectiveRow.OriginalText,
                translatedPayloadReady: false));
      }

      return !shouldKeepRetryingWithoutTodoProgress;
    }

    var questCanonicalData = QuestCanonicalData.Create(
        todoProgressSnapshot.QuestProgress,
        GetGameVersion());
    var questPlate = questCanonicalData.ToQuestPlate(
        sourceLanguage.PersistenceCode,
        RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(this.Config.Lang),
        this.Config.ChosenTransEngine,
        DateTime.Now);
    var foundQuestPlate = this.FindQuestPlateCacheFirst(
        questPlate,
        sourceLanguage);
    if (foundQuestPlate == null ||
        string.IsNullOrWhiteSpace(foundQuestPlate.TranslatedQuestName))
    {
      this.LogToDoQuestDiagnosticState(
          diagnosticKey,
          string.Create(
              CultureInfo.InvariantCulture,
              $"pending-quest-translation|{todoProgressSnapshot.QuestProgress.QuestId}|{todoProgressSnapshot.CacheKey}"),
          "resolve-pending questId={QuestId} cacheKey='{CacheKey}' title='{QuestTitle}' reason='quest-translation-missing'",
          todoProgressSnapshot.QuestProgress.QuestId,
          todoProgressSnapshot.CacheKey,
          this.SummarizeDiagnosticText(originalQuestText));
      this.RequestAcceptedQuestPrefetch(
          todoProgressSnapshot.QuestProgress.QuestId);
      runtimeEntries.Add(
          this.CreateQuestRuntimeEntry(
              visibleQuest.QuestRow,
              todoProgressSnapshot.CacheKey,
              originalQuestText,
              originalQuestText,
              translatedPayloadReady: false));

      foreach (var objectiveRow in visibleQuest.Objectives)
      {
        var originalObjectiveText = this.ResolveOriginalToDoText(objectiveRow);
        runtimeEntries.Add(
            this.CreateObjectiveRuntimeEntry(
                objectiveRow,
                todoProgressSnapshot.CacheKey,
                originalObjectiveText,
                originalObjectiveText,
                translatedPayloadReady: false));
      }

      return false;
    }

    runtimeEntries.Add(
        this.CreateQuestRuntimeEntry(
            visibleQuest.QuestRow,
            todoProgressSnapshot.CacheKey,
            originalQuestText,
            foundQuestPlate.TranslatedQuestName,
            translatedPayloadReady: true));

    for (var objectiveIndex = 0;
         objectiveIndex < visibleQuest.Objectives.Count;
         objectiveIndex++)
    {
      var objectiveRow = objectiveRows[objectiveIndex].ObjectiveRow;
      var originalObjectiveText = objectiveRows[objectiveIndex].OriginalText;
      if (!this.ShouldTrackObjectiveRow(originalObjectiveText))
      {
        runtimeEntries.Add(
            this.CreateObjectiveRuntimeEntry(
                objectiveRow,
                todoProgressSnapshot.CacheKey,
                originalObjectiveText,
                originalObjectiveText,
                translatedPayloadReady: false));
        continue;
      }

      if (!this.TryResolveTranslatedObjectiveText(
              foundQuestPlate,
              questCanonicalData,
              todoProgressSnapshot,
              originalObjectiveText,
              objectiveIndex,
              visibleQuest.Objectives.Count,
              out var translatedObjectiveText))
      {
        this.LogToDoQuestDiagnosticState(
            diagnosticKey,
            string.Create(
                CultureInfo.InvariantCulture,
                $"pending-objective-translation|{todoProgressSnapshot.QuestProgress.QuestId}|{todoProgressSnapshot.CacheKey}|{objectiveIndex}|{originalObjectiveText}"),
            "resolve-pending questId={QuestId} cacheKey='{CacheKey}' title='{QuestTitle}' objectiveIndex={ObjectiveIndex} objective='{ObjectiveText}' reason='objective-translation-missing'",
            todoProgressSnapshot.QuestProgress.QuestId,
            todoProgressSnapshot.CacheKey,
            this.SummarizeDiagnosticText(originalQuestText),
            objectiveIndex,
            this.SummarizeDiagnosticText(originalObjectiveText));
        this.RequestAcceptedQuestPrefetch(
            todoProgressSnapshot.QuestProgress.QuestId);
        runtimeEntries.Add(
            this.CreateObjectiveRuntimeEntry(
                objectiveRow,
                todoProgressSnapshot.CacheKey,
                originalObjectiveText,
                originalObjectiveText,
                translatedPayloadReady: false));
        return false;
      }

      runtimeEntries.Add(
          this.CreateObjectiveRuntimeEntry(
              objectiveRow,
              todoProgressSnapshot.CacheKey,
              originalObjectiveText,
              translatedObjectiveText,
              translatedPayloadReady: true));
    }

    this.LogToDoQuestDiagnosticState(
        diagnosticKey,
        string.Create(
            CultureInfo.InvariantCulture,
            $"resolved|{todoProgressSnapshot.QuestProgress.QuestId}|{todoProgressSnapshot.CacheKey}|{visibleQuest.Objectives.Count}"),
        "resolve questId={QuestId} cacheKey='{CacheKey}' title='{QuestTitle}' objectiveCount={ObjectiveCount}",
        todoProgressSnapshot.QuestProgress.QuestId,
        todoProgressSnapshot.CacheKey,
        this.SummarizeDiagnosticText(originalQuestText),
        visibleQuest.Objectives.Count);
    return true;
  }

  /// <summary>
  ///     Attempts to reuse one persisted quest-title translation by matching
  ///     the visible ToDoList quest text against existing QuestPlate rows when
  ///     live todo progress is not available yet.
  /// </summary>
  /// <param name="visibleQuest">The visible quest row and grouped objectives.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="translatedQuestTitle">The reused translated quest title.</param>
  /// <returns><c>true</c> when a persisted translated quest title exists.</returns>
  private bool TryResolveToDoListFallbackQuestTitle(
      ToDoVisibleQuest visibleQuest,
      SourceClientLanguage sourceLanguage,
      out string translatedQuestTitle)
  {
    translatedQuestTitle = string.Empty;

    var originalQuestText = this.ResolveOriginalToDoText(visibleQuest.QuestRow);
    var fallbackQuestPlate = this.CreateQuestPlate(
        sourceLanguage,
        originalQuestText,
        string.Empty);
    var foundFallbackQuestPlate = this.FindQuestPlateCacheFirst(
        fallbackQuestPlate,
        sourceLanguage);
    if (foundFallbackQuestPlate == null ||
        string.IsNullOrWhiteSpace(foundFallbackQuestPlate.TranslatedQuestName))
    {
      return false;
    }

    translatedQuestTitle = foundFallbackQuestPlate.TranslatedQuestName;
    return true;
  }

  /// <summary>
  ///     Gets whether missing live TODO progress should still queue accepted
  ///     quest prefetch work.
  /// </summary>
  /// <param name="hasFallbackTranslatedTitle">
  ///     Whether a persisted translated title already exists.
  /// </param>
  /// <returns>
  ///     <c>true</c> when accepted-quest prefetch can still add missing DB
  ///     data for the current visible quest.
  /// </returns>
  internal static bool ShouldRequestAcceptedQuestPrefetchWhenTodoProgressUnavailable(
      bool hasFallbackTranslatedTitle)
  {
    return !hasFallbackTranslatedTitle;
  }

  /// <summary>
  ///     Gets whether the ToDoList should keep locally retrying a visible
  ///     quest while the live TODO progress snapshot is still unavailable.
  /// </summary>
  /// <param name="hasFallbackTranslatedTitle">
  ///     Whether a persisted translated title already exists.
  /// </param>
  /// <param name="trackableObjectiveCount">
  ///     The number of visible objective rows that still depend on live TODO
  ///     progress to map into canonical translated rows.
  /// </param>
  /// <returns>
  ///     <c>true</c> when local retries should continue.
  /// </returns>
  internal static bool ShouldKeepRetryingWithoutTodoProgress(
      bool hasFallbackTranslatedTitle,
      int trackableObjectiveCount)
  {
    return !hasFallbackTranslatedTitle || trackableObjectiveCount > 0;
  }

  /// <summary>
  ///     Gets whether one ToDoList quest diagnostic state changed enough to
  ///     warrant a fresh debug log line.
  /// </summary>
  /// <param name="previousState">The last emitted diagnostic state.</param>
  /// <param name="nextState">The candidate diagnostic state.</param>
  /// <returns>
  ///     <c>true</c> when the diagnostic state changed.
  /// </returns>
  internal static bool ShouldEmitToDoQuestDiagnosticState(
      string? previousState,
      string nextState)
  {
    return !string.Equals(
        previousState,
        nextState,
        StringComparison.Ordinal);
  }

  /// <summary>
  ///     Emits one ToDoList quest debug line only when the per-quest
  ///     diagnostic state changed since the last emission.
  /// </summary>
  /// <param name="diagnosticKey">The stable visible-quest diagnostic key.</param>
  /// <param name="nextState">The candidate diagnostic state.</param>
  /// <param name="messageTemplate">The structured log template.</param>
  /// <param name="propertyValues">The structured property values.</param>
  private void LogToDoQuestDiagnosticState(
      string diagnosticKey,
      string nextState,
      string messageTemplate,
      params object[] propertyValues)
  {
    this.toDoQuestDiagnosticStates.TryGetValue(
        diagnosticKey,
        out var previousState);
    if (!ShouldEmitToDoQuestDiagnosticState(
            previousState,
            nextState))
    {
      return;
    }

    this.toDoQuestDiagnosticStates[diagnosticKey] = nextState;
    PluginRuntimeLog.Debug(
        ToDoListAddonName,
        messageTemplate,
        propertyValues);
  }

  /// <summary>
  ///     Builds one stable diagnostic key for a visible ToDoList quest row.
  /// </summary>
  /// <param name="questRow">The visible quest row.</param>
  /// <param name="originalQuestText">The resolved original quest text.</param>
  /// <returns>The stable diagnostic key.</returns>
  private string BuildToDoQuestDiagnosticKey(
      ToDoItem questRow,
      string originalQuestText)
  {
    return string.Create(
        CultureInfo.InvariantCulture,
        $"{questRow.IndexI}|{questRow.IndexJ}|{questRow.NodeId}|{originalQuestText}");
  }

  /// <summary>
  ///     Tries to resolve the translated text for one visible ToDoList
  ///     objective row, preferring canonical text matches and then falling
  ///     back to the live objective-progress window.
  /// </summary>
  /// <param name="questPlate">The persisted quest plate.</param>
  /// <param name="questCanonicalData">The canonical quest data.</param>
  /// <param name="todoProgressSnapshot">The live todo progress snapshot.</param>
  /// <param name="originalObjectiveText">The visible source objective text.</param>
  /// <param name="objectiveIndex">The objective index within the visible quest block.</param>
  /// <param name="visibleObjectiveCount">The number of visible objective rows.</param>
  /// <param name="translatedObjectiveText">The resolved translated objective text.</param>
  /// <returns><c>true</c> when a translated objective row was resolved.</returns>
  private bool TryResolveTranslatedObjectiveText(
      QuestPlate questPlate,
      QuestCanonicalData questCanonicalData,
      QuestTodoProgressSnapshot todoProgressSnapshot,
      string originalObjectiveText,
      int objectiveIndex,
      int visibleObjectiveCount,
      out string translatedObjectiveText)
  {
    translatedObjectiveText = string.Empty;
    HashSet<string> triedRowKeys = new(StringComparer.Ordinal);

    foreach (var objectiveEntry in questCanonicalData
                 .EnumerateObjectiveEntriesByVisibleText(originalObjectiveText))
    {
      if (string.IsNullOrWhiteSpace(objectiveEntry.KeyText) ||
          !triedRowKeys.Add(objectiveEntry.KeyText))
      {
        continue;
      }

      if (!questPlate.TryGetTranslatedObjectiveText(
              objectiveEntry.KeyText,
              objectiveEntry.Text,
              out translatedObjectiveText) ||
          string.IsNullOrWhiteSpace(translatedObjectiveText))
      {
        continue;
      }

      return true;
    }

    var activeObjectiveEntries = questCanonicalData.GetActiveObjectiveEntries(
        todoProgressSnapshot.ObjectiveProgress,
        todoProgressSnapshot.ObjectiveCount);
    if (activeObjectiveEntries.Count == 0)
    {
      return false;
    }

    if (visibleObjectiveCount == activeObjectiveEntries.Count &&
        objectiveIndex >= 0 &&
        objectiveIndex < activeObjectiveEntries.Count)
    {
      var activeObjectiveEntry = activeObjectiveEntries[objectiveIndex];
      if (!string.IsNullOrWhiteSpace(activeObjectiveEntry.KeyText) &&
          questPlate.TryGetTranslatedObjectiveText(
              activeObjectiveEntry.KeyText,
              activeObjectiveEntry.Text,
              out translatedObjectiveText) &&
          !string.IsNullOrWhiteSpace(translatedObjectiveText))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>
  ///     Creates the runtime payload for one visible quest-name row.
  /// </summary>
  /// <param name="questRow">The visible quest row.</param>
  /// <param name="progressKey">The stable quest progress key.</param>
  /// <param name="originalText">The resolved original quest text.</param>
  /// <param name="translatedText">The translated quest text.</param>
  /// <returns>The runtime entry.</returns>
  private ToDoRuntimeEntry CreateQuestRuntimeEntry(
      ToDoItem questRow,
      string progressKey,
      string originalText,
      string translatedText,
      bool translatedPayloadReady)
  {
    return new ToDoRuntimeEntry(
        this.BuildToDoRuntimeEntryKey(
            progressKey,
            questRow.IndexI,
            questRow.IndexJ,
            questRow.NodeId),
        progressKey,
        questRow.IndexI,
        questRow.IndexJ,
        questRow.NodeId,
        originalText,
        translatedText,
        translatedPayloadReady);
  }

  /// <summary>
  ///     Creates the runtime payload for one visible objective row.
  /// </summary>
  /// <param name="objectiveRow">The visible objective row.</param>
  /// <param name="progressKey">The stable quest progress key.</param>
  /// <param name="originalText">The resolved original objective text.</param>
  /// <param name="translatedText">The translated objective text.</param>
  /// <returns>The runtime entry.</returns>
  private ToDoRuntimeEntry CreateObjectiveRuntimeEntry(
      ToDoItem objectiveRow,
      string progressKey,
      string originalText,
      string translatedText,
      bool translatedPayloadReady)
  {
    return new ToDoRuntimeEntry(
        this.BuildToDoRuntimeEntryKey(
            progressKey,
            objectiveRow.IndexI,
            objectiveRow.IndexJ,
            objectiveRow.NodeId),
        progressKey,
        objectiveRow.IndexI,
        objectiveRow.IndexJ,
        objectiveRow.NodeId,
        originalText,
        translatedText,
        translatedPayloadReady);
  }

  /// <summary>
  ///     Builds the stable runtime key for a ToDoList row.
  /// </summary>
  /// <param name="progressKey">The quest progress key.</param>
  /// <param name="indexI">The outer row index.</param>
  /// <param name="indexJ">The inner row index.</param>
  /// <param name="nodeId">The backing node id.</param>
  /// <returns>The stable runtime key.</returns>
  private string BuildToDoRuntimeEntryKey(
      string progressKey,
      int indexI,
      int indexJ,
      uint nodeId)
  {
    var effectiveProgressKey = string.IsNullOrWhiteSpace(progressKey)
        ? "pending"
        : progressKey;
    return $"{ToDoListHoverPrefix}{effectiveProgressKey}-{indexI}-{indexJ}-{nodeId}";
  }

  /// <summary>
  ///     Resolves the original visible text for a ToDoList row, even if the
  ///     addon currently shows translated text from a previously applied mode.
  /// </summary>
  /// <param name="todoItem">The visible ToDoList row.</param>
  /// <returns>The original source text for that row.</returns>
  private string ResolveOriginalToDoText(ToDoItem todoItem)
  {
    var previousEntry = this.toDoRuntimeEntries.Values.FirstOrDefault(entry =>
        entry.IndexI == todoItem.IndexI &&
        entry.IndexJ == todoItem.IndexJ &&
        entry.NodeId == todoItem.NodeId);
    if (previousEntry != null &&
        !string.IsNullOrWhiteSpace(previousEntry.OriginalText))
    {
      return QuestAddonOriginalTextHelper.ResolveOriginalVisibleText(
          todoItem.Text,
          previousEntry.OriginalText,
          this.GetToDoTranslatedDisplayText(previousEntry.TranslatedText));
    }

    return todoItem.Text;
  }

  /// <summary>
  ///     Gets whether a visible objective row should be backed by canonical
  ///     TODO data.
  /// </summary>
  /// <param name="objectiveText">The visible objective text.</param>
  /// <returns><c>true</c> when the row should map to canonical TODO data.</returns>
  private bool ShouldTrackObjectiveRow(string objectiveText)
  {
    return !string.IsNullOrWhiteSpace(objectiveText) &&
           !string.Equals(objectiveText, EmptyObjective, StringComparison.Ordinal) &&
           !IsValidTimeFormat(objectiveText);
  }

  /// <summary>
  ///     Builds one stable requested-update signature from the currently
  ///     visible translatable ToDoList rows so timer-only repaints can reuse
  ///     the existing translated snapshot.
  /// </summary>
  /// <param name="visibleQuests">The currently visible quest rows.</param>
  /// <returns>The stable requested-update signature.</returns>
  private string BuildVisibleToDoRequestedUpdateSignature(
      IReadOnlyList<ToDoVisibleQuest> visibleQuests)
  {
    List<string> parts = [];
    foreach (var visibleQuest in visibleQuests)
    {
      parts.Add(this.BuildVisibleToDoRequestedUpdateSignaturePart(
          visibleQuest.QuestRow));
      foreach (var objectiveRow in visibleQuest.Objectives)
      {
        parts.Add(this.BuildVisibleToDoRequestedUpdateSignaturePart(
            objectiveRow));
      }
    }

    return string.Join("\n", parts);
  }

  /// <summary>
  ///     Builds one stable requested-update signature part for a visible
  ///     ToDoList row.
  /// </summary>
  /// <param name="todoItem">The visible row.</param>
  /// <returns>The stable requested-update signature part.</returns>
  private string BuildVisibleToDoRequestedUpdateSignaturePart(ToDoItem todoItem)
  {
    return string.Create(
        CultureInfo.InvariantCulture,
        $"{todoItem.IndexI}|{todoItem.IndexJ}|{todoItem.NodeId}|{this.ResolveOriginalToDoText(todoItem)}");
  }

  /// <summary>
  ///     Attempts to reuse the current translated ToDoList snapshot when a
  ///     requested-update repaint changed only non-translatable nodes.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <returns>
  ///     <c>true</c> when the current presentation was safely reused.
  /// </returns>
  private unsafe bool TryReuseCurrentToDoPresentation(AtkUnitBase* todoList)
  {
    if (todoList == null ||
        this.lastAppliedDisplayMode != this.Config.ToDoListTranslationDisplayMode ||
        string.IsNullOrWhiteSpace(this.lastVisibleToDoRequestedUpdateSignature) ||
        this.toDoRuntimeEntries.Count == 0)
    {
      return false;
    }

    var visibleQuests = this.CollectVisibleToDoQuests(todoList);
    var currentSignature =
        this.BuildVisibleToDoRequestedUpdateSignature(visibleQuests);
    if (!string.Equals(
            currentSignature,
            this.lastVisibleToDoRequestedUpdateSignature,
            StringComparison.Ordinal))
    {
      return false;
    }

    this.ApplyToDoListPresentation(todoList);
    return true;
  }

  /// <summary>
  ///     Applies the current ToDoList presentation mode using only the local
  ///     runtime entries resolved from the DB.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  private unsafe void ApplyToDoListPresentation(AtkUnitBase* todoList)
  {
    if (!this.currentToDoListDataReady)
    {
      this.RestoreToDoListOriginals(todoList);
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
      this.lastAppliedDisplayMode = null;
      return;
    }

    foreach (var runtimeEntry in this.toDoRuntimeEntries.Values)
    {
      if (!TryGetLiveToDoTextNode(
              todoList,
              runtimeEntry.IndexI,
              runtimeEntry.IndexJ,
              runtimeEntry.NodeId,
              out var textNode))
      {
        continue;
      }

      if (!runtimeEntry.TranslatedPayloadReady)
      {
        this.RestoreToDoRowIfOwned(todoList, runtimeEntry);
        continue;
      }

      if (this.ToDoListWritesNativeTranslation)
      {
        var displayText = this.GetToDoTranslatedDisplayText(runtimeEntry.TranslatedText);
        var currentText = ReadToDoText(textNode);
        if (!string.Equals(currentText, displayText, StringComparison.Ordinal) &&
            string.Equals(currentText, runtimeEntry.OriginalText, StringComparison.Ordinal))
        {
          textNode->SetText(displayText);
          this.toDoNativeReplacements[runtimeEntry.Key] = displayText;
        }
      }
    }

    if (!this.ToDoListWritesNativeTranslation)
    {
      this.RestoreToDoListOriginals(todoList);
    }

    if (this.ToDoListUsesHoverTooltips)
    {
      this.RefreshToDoListHoverTargets(todoList);
    }
    else
    {
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
    }

    this.lastAppliedDisplayMode = this.Config.ToDoListTranslationDisplayMode;
  }

  /// <summary>
  ///     Restores the original ToDoList text for all rows currently tracked in
  ///     the local runtime state.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  private unsafe void RestoreToDoListOriginals(AtkUnitBase* todoList)
  {
    foreach (var runtimeEntry in this.toDoRuntimeEntries.Values)
    {
      this.RestoreToDoRowIfOwned(todoList, runtimeEntry);
    }

    this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
  }

  /// <summary>Restores a tracked quest row while it still shows the plugin's replacement.</summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <param name="runtimeEntry">The resolved quest row.</param>
  private unsafe void RestoreToDoRowIfOwned(AtkUnitBase* todoList, ToDoRuntimeEntry runtimeEntry)
  {
    if (this.toDoNativeReplacements.Remove(runtimeEntry.Key, out var replacement) &&
        TryGetLiveToDoTextNode(
            todoList, runtimeEntry.IndexI, runtimeEntry.IndexJ, runtimeEntry.NodeId, out var textNode) &&
        string.Equals(ReadToDoText(textNode), replacement, StringComparison.Ordinal))
    {
      textNode->SetText(runtimeEntry.OriginalText);
    }
  }

  /// <summary>Reads the live row text used for capture and mutation ownership checks.</summary>
  /// <param name="textNode">The live text node.</param>
  /// <returns>The visible text, or an empty string for an empty node.</returns>
  private static unsafe string ReadToDoText(AtkTextNode* textNode)
  {
    return textNode == null || textNode->NodeText.IsEmpty
        ? string.Empty
        : MemoryHelper.ReadSeStringAsString(out _, (nint)textNode->NodeText.StringPtr.Value) ?? string.Empty;
  }

  /// <summary>
  ///     Normalizes translated ToDoList text before it is written into the
  ///     native UI.
  /// </summary>
  /// <param name="translatedText">The translated text.</param>
  /// <returns>The translated text as it should be displayed natively.</returns>
  private string GetToDoTranslatedDisplayText(string translatedText)
  {
    if (!this.ToDoListShouldRemoveDiacritics)
    {
      return translatedText;
    }

    return this.NormalizeQuestText(translatedText ?? string.Empty);
  }

  /// <summary>
  ///     Refreshes hover targets for the currently visible ToDoList rows.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  private unsafe void RefreshToDoListHoverTargets(AtkUnitBase* todoList)
  {
    if (!this.currentToDoListDataReady || !this.ToDoListUsesHoverTooltips)
    {
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
      return;
    }

    foreach (var runtimeEntry in this.toDoRuntimeEntries.Values)
    {
      this.RegisterToDoTooltip(todoList, runtimeEntry);
    }
  }

  /// <summary>
  ///     Registers the hover tooltip for one resolved ToDoList runtime row.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <param name="runtimeEntry">The runtime entry to register.</param>
  private unsafe void RegisterToDoTooltip(
      AtkUnitBase* todoList,
      ToDoRuntimeEntry runtimeEntry)
  {
    if (!this.ToDoListUsesHoverTooltips)
    {
      return;
    }

    if (!runtimeEntry.TranslatedPayloadReady)
    {
      this.RemoveHoverTooltipsByPrefix(runtimeEntry.Key);
      return;
    }

    if (this.TryGetToDoHoverBounds(
            todoList,
            runtimeEntry.IndexI,
            runtimeEntry.IndexJ,
            runtimeEntry.NodeId,
            out var topLeft,
            out var bottomRight))
    {
      this.RegisterTranslatedHoverTooltip(
          runtimeEntry.Key,
          topLeft,
          bottomRight,
          runtimeEntry.OriginalText,
          runtimeEntry.TranslatedText,
          runtimeEntry.TranslatedPayloadReady,
          this.ToDoListHoverShowsOriginal,
          forceEnabled: true);
      return;
    }

    if (!TryGetLiveToDoTextNode(
            todoList,
            runtimeEntry.IndexI,
            runtimeEntry.IndexJ,
            runtimeEntry.NodeId,
            out var textNode))
    {
      return;
    }

    this.RegisterTranslatedHoverTooltip(
        runtimeEntry.Key,
        textNode,
        runtimeEntry.OriginalText,
        runtimeEntry.TranslatedText,
        runtimeEntry.TranslatedPayloadReady,
        this.ToDoListHoverShowsOriginal,
        forceEnabled: true,
        denseHitbox: true);
  }

  /// <summary>
  ///     Tries to resolve the live ToDoList text node for one tracked row.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <param name="indexI">The outer row index.</param>
  /// <param name="indexJ">The inner text-node index.</param>
  /// <param name="expectedRowNodeId">The originally captured outer component ID.</param>
  /// <param name="textNode">The resolved text node.</param>
  /// <returns><c>true</c> when the live text node was resolved.</returns>
  private static unsafe bool TryGetLiveToDoTextNode(
      AtkUnitBase* todoList,
      int indexI,
      int indexJ,
      uint expectedRowNodeId,
      out AtkTextNode* textNode)
  {
    textNode = null;

    if (todoList == null ||
        indexI < 0 ||
        indexI >= todoList->UldManager.NodeListCount)
    {
      return false;
    }

    var rowNode = todoList->UldManager.NodeList[indexI];
    if (rowNode == null ||
        rowNode->NodeId != expectedRowNodeId ||
        IsDutyOrFateRow(rowNode->NodeId) ||
        !rowNode->IsVisible())
    {
      return false;
    }

    var rowComponentNode = rowNode->GetAsAtkComponentNode();
    if (rowComponentNode == null ||
        rowComponentNode->Component == null ||
        indexJ < 0 ||
        indexJ >= rowComponentNode->Component->UldManager.NodeListCount)
    {
      return false;
    }

    var childNode = rowComponentNode->Component->UldManager.NodeList[indexJ];
    if (childNode == null ||
        !childNode->IsVisible() ||
        childNode->Type != NodeType.Text)
    {
      return false;
    }

    textNode = childNode->GetAsAtkTextNode();
    return textNode != null;
  }

  /// <summary>
  ///     Tries to resolve a practical hover rectangle for a ToDoList row by
  ///     combining the full row node bounds with the inner text node bounds.
  /// </summary>
  /// <param name="todoList">The live ToDoList addon.</param>
  /// <param name="indexI">The outer row index.</param>
  /// <param name="indexJ">The inner text-node index.</param>
  /// <param name="expectedRowNodeId">The originally captured outer component ID.</param>
  /// <param name="topLeft">The resolved top-left screen coordinate.</param>
  /// <param name="bottomRight">The resolved bottom-right screen coordinate.</param>
  /// <returns>True when usable hover bounds were resolved.</returns>
  private unsafe bool TryGetToDoHoverBounds(
      AtkUnitBase* todoList,
      int indexI,
      int indexJ,
      uint expectedRowNodeId,
      out Vector2 topLeft,
      out Vector2 bottomRight)
  {
    topLeft = default;
    bottomRight = default;

    if (!TryGetLiveToDoTextNode(
            todoList,
            indexI,
            indexJ,
            expectedRowNodeId,
            out var textNode))
    {
      return false;
    }

    var rowNode = todoList->UldManager.NodeList[indexI];
    var left = Math.Min(rowNode->ScreenX, textNode->ScreenX);
    var top = Math.Min(rowNode->ScreenY, textNode->ScreenY);
    var right = Math.Max(
        rowNode->ScreenX + Math.Max(1f, rowNode->Width),
        textNode->ScreenX + Math.Max(1f, textNode->GetWidth()));
    var bottom = Math.Max(
        rowNode->ScreenY + Math.Max(1f, rowNode->Height),
        textNode->ScreenY + Math.Max(1f, textNode->GetHeight()));

    topLeft = new Vector2(
        Math.Max(0f, left - 16f),
        Math.Max(0f, top - 10f));
    bottomRight = new Vector2(
        right + 16f,
        bottom + 12f);
    return true;
  }

  /// <summary>
  ///     Emits a notification while the ToDoList is waiting for all visible
  ///     quest data to exist in the DB.
  /// </summary>
  /// <param name="blockingQuestLabels">The visible quest labels still waiting.</param>
  private void NotifyToDoListWaitingForQuestData(
      IReadOnlyCollection<string> blockingQuestLabels)
  {
    if (!this.Config.ShowQuestProgressNotifications)
    {
      return;
    }

    if (!this.toDoListWaitingNotificationGate.TryBeginWaiting(
            blockingQuestLabels.Count))
    {
      return;
    }

    NotificationManager.AddNotification(new Notification
    {
      Title = Resources.Name,
      Content = string.Format(
          CultureInfo.CurrentCulture,
          Resources.ToDoListAwaitingQuestDataNotification,
          blockingQuestLabels.Count),
      Icon = FontAwesomeIcon.Book.ToNotificationIcon(),
      Type = NotificationType.Info,
    });
  }

  /// <summary>
  ///     Clears the debounced ToDoList waiting-notification state.
  /// </summary>
  private void ClearToDoListWaitingState()
  {
    this.toDoListWaitingNotificationGate.Clear();
  }

  /// <summary>
  ///     Handles ToDoList update events.
  /// </summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private unsafe void OnToDoListEvent(AddonEvent type, AddonArgs args)
  {
    if (TryGetVisibleToDoList(out var todoList) &&
        this.TryReuseCurrentToDoPresentation(todoList))
    {
      return;
    }

    this.RefreshToDoList();
  }

  /// <summary>
  ///     Handles ToDoList draw events so the addon can retry activation after
  ///     the background prefetch finishes and react immediately to mode
  ///     switches.
  /// </summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private unsafe void OnToDoListPreDrawEvent(AddonEvent type, AddonArgs args)
  {
    if (!TryGetVisibleToDoList(out var todoList))
    {
      return;
    }

    if (!this.Config.TranslateToDoList ||
        this.DisableTranslationAccordingToState())
    {
      this.RestoreToDoListOriginals(todoList);
      this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
      this.currentToDoListDataReady = false;
      this.lastAppliedDisplayMode = null;
      this.lastVisibleToDoRequestedUpdateSignature = null;
      return;
    }

    if (!this.currentToDoListDataReady ||
        this.hasPendingToDoListTranslations)
    {
      if (DateTime.UtcNow >= this.nextToDoListRetryUtc)
      {
        this.RefreshToDoList();
      }

      if (!this.currentToDoListDataReady)
      {
        return;
      }
    }

    if (this.lastAppliedDisplayMode != this.Config.ToDoListTranslationDisplayMode)
    {
      this.ApplyToDoListPresentation(todoList);
      return;
    }

    if (this.ToDoListUsesHoverTooltips)
    {
      this.RefreshToDoListHoverTargets(todoList);
    }
  }

  /// <summary>
  ///     Clears the ToDoList runtime state when the addon closes.
  /// </summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private void OnToDoListCleanupEvent(AddonEvent type, AddonArgs args)
  {
    this.toDoRuntimeEntries.Clear();
    this.toDoQuestDiagnosticStates.Clear();
    this.toDoNativeReplacements.Clear();
    this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
    this.currentToDoListDataReady = false;
    this.hasPendingToDoListTranslations = false;
    this.lastAppliedDisplayMode = null;
    this.lastVisibleToDoRequestedUpdateSignature = null;
    this.nextToDoListRetryUtc = DateTime.MinValue;
    this.ClearToDoListWaitingState();
  }

  /// <inheritdoc />
  public override unsafe void OnPluginUnload()
  {
    if (TryGetVisibleToDoList(out var todoList))
    {
      this.RestoreToDoListOriginals(todoList);
    }

    this.toDoRuntimeEntries.Clear();
    this.toDoQuestDiagnosticStates.Clear();
    this.toDoNativeReplacements.Clear();
    this.RemoveHoverTooltipsByPrefix(ToDoListHoverPrefix);
    this.currentToDoListDataReady = false;
    this.hasPendingToDoListTranslations = false;
    this.lastAppliedDisplayMode = null;
    this.lastVisibleToDoRequestedUpdateSignature = null;
    this.nextToDoListRetryUtc = DateTime.MinValue;
    this.ClearToDoListWaitingState();
  }

  /// <summary>
  ///     Represents one visible ToDoList quest row and the objective rows
  ///     grouped under it.
  /// </summary>
  /// <param name="QuestRow">The visible quest row.</param>
  /// <param name="Objectives">The grouped objective rows.</param>
  private sealed record ToDoVisibleQuest(
      ToDoItem QuestRow,
      IReadOnlyList<ToDoItem> Objectives);

  /// <summary>
  ///     Represents one resolved ToDoList runtime row.
  /// </summary>
  /// <param name="Key">The stable runtime key.</param>
  /// <param name="ProgressKey">The stable quest progress key.</param>
  /// <param name="IndexI">The outer row index.</param>
  /// <param name="IndexJ">The inner row index.</param>
  /// <param name="NodeId">The backing node id.</param>
  /// <param name="OriginalText">The original source text.</param>
  /// <param name="TranslatedText">The translated text from the DB.</param>
  /// <param name="TranslatedPayloadReady">
  ///     Whether the runtime row already has translated payload that can be
  ///     applied natively or shown through plugin hover tooltips.
  /// </param>
  private sealed record ToDoRuntimeEntry(
      string Key,
      string ProgressKey,
      int IndexI,
      int IndexJ,
      uint NodeId,
      string OriginalText,
      string TranslatedText,
      bool TranslatedPayloadReady);
}
