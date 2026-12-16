// <copyright file="ScenarioTreeHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;

using AgentScenarioTree = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentScenarioTree;
using QuestManager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager;
using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Handles the ScenarioTree quest addon runtime using only QuestManager,
///     canonical quest data, and persisted quest plates.
/// </summary>
internal sealed class ScenarioTreeHandler : QuestAddonHandlerBase
{
  private const string ScenarioTreeAddonName = "ScenarioTree";

  private const string ScenarioTreeHoverPrefix = "ScenarioTree-";

  private const int MainScenarioValueIndex = 7;

  private const int JobScenarioValueIndex = 2;

  private const uint ScenarioTreeQuestTitleNodeId = 6;

  private const uint MainScenarioButtonNodeId = 13;

  private const int ScenarioTreeTextNodeValueIndexOffset = 1000;

  // Some HUD rebuilds reset only the button widths, without refreshing the addon values.
  private const int TitleCheckIntervalMs = 250;
  private const int RetryIntervalMs = 2000;
  private const int HoverRenewalIntervalMs = 10000;

  private readonly Dictionary<int, ScenarioTreeRuntimeEntry>
      scenarioTreeRuntimeEntries = [];
  private readonly Dictionary<int, NativeTextMutation> scenarioTreeValueMutations = [];
  private readonly Dictionary<nint, NativeTextMutation> scenarioTreeNodeMutations = [];
  private ScenarioTreeRuntimeEntry? appliedMainTitle;
  private NativeTextWidthReflow? mainScenarioLayout;
  private (string Text, byte Font, byte Size, byte Spacing, TextFlags Flags)? mainScenarioMeasurement;
  private ushort measuredTitleWidth;
  private (ClientLanguage Source, int Target, int Engine, bool MatchEngine)? scenarioTreeScope;
  private nint scenarioTreeOwner;
  private bool checkTitleAfterUpdate;
  private bool lastRemoveDiacritics;
  private long nextScenarioTreeCheck;
  private long nextHoverRenewal;
  private (float X, float Y, float ScaleX, float ScaleY, ushort Width, ushort Height)? hoverBounds;

  private nint scenarioTreeMutationOwner;

  private readonly QuestWaitingNotificationGate
      scenarioTreeWaitingNotificationGate = new();

  private bool currentScenarioTreeDataReady;

  private JournalTranslationDisplayMode? lastAppliedDisplayMode;

  /// <summary>
  ///     Initializes a new instance of the <see cref="ScenarioTreeHandler" />
  ///     class.
  /// </summary>
  /// <param name="dependencies">The shared quest-handler dependencies.</param>
  public ScenarioTreeHandler(QuestAddonHandlerDependencies dependencies)
      : base(dependencies)
  {
    this.RegisterHandler(AddonEvent.PreRefresh, this.OnScenarioTreeEvent);
    this.RegisterHandler(
        AddonEvent.PreRequestedUpdate,
        this.OnScenarioTreeEvent);
    this.RegisterHandler(
        AddonEvent.PreDraw,
        this.OnScenarioTreePreDrawEvent);
    this.RegisterHandler(
        AddonEvent.PreHide,
        this.OnScenarioTreeCleanupEvent);
    this.RegisterHandler(
        AddonEvent.PreFinalize,
        this.OnScenarioTreeCleanupEvent);
  }

  /// <inheritdoc />
  public override unsafe void OnPluginUnload()
  {
    if (this.scenarioTreeMutationOwner != nint.Zero)
    {
      var addon = GameGuiInterface.GetAddonByName<AtkUnitBase>(ScenarioTreeAddonName);
      this.RestoreScenarioTreeOriginals(addon);
    }

    this.ResetScenarioTreeState();
  }

  /// <summary>Discards presentation state after restoring the owned native text.</summary>
  private void ResetScenarioTreeState()
  {
    this.scenarioTreeRuntimeEntries.Clear();
    this.scenarioTreeValueMutations.Clear();
    this.scenarioTreeNodeMutations.Clear();
    this.appliedMainTitle = null;
    this.mainScenarioLayout = null;
    this.mainScenarioMeasurement = null;
    this.scenarioTreeScope = null;
    this.scenarioTreeOwner = 0;
    this.ClearScenarioTreeHover();
    this.checkTitleAfterUpdate = false;
    this.scenarioTreeMutationOwner = nint.Zero;
    this.currentScenarioTreeDataReady = false;
    this.lastAppliedDisplayMode = null;
    this.nextScenarioTreeCheck = 0;
    this.ClearScenarioTreeWaitingState();
  }

  /// <summary>
  ///     Gets whether the ScenarioTree family should use hover tooltips.
  /// </summary>
  private bool ScenarioTreeUsesHoverTooltips =>
      QuestAddonModeHelpers.UsesHoverTooltips(
          this.Config.ScenarioTreeTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether the ScenarioTree family should write translated text into
  ///     the native addon.
  /// </summary>
  private bool ScenarioTreeWritesNativeTranslation =>
      QuestAddonModeHelpers.WritesNativeTranslation(
          this.Config.ScenarioTreeTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether the ScenarioTree family hover tooltips should show the
  ///     original text.
  /// </summary>
  private bool ScenarioTreeHoverShowsOriginal =>
      QuestAddonModeHelpers.ShowsOriginalTooltips(
          this.Config.ScenarioTreeTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether translated ScenarioTree text should be normalized before
  ///     being written into the native UI.
  /// </summary>
  private bool ScenarioTreeShouldRemoveDiacritics =>
      QuestAddonModeHelpers.ShouldRemoveDiacritics(
          this.Config.ScenarioTreeTranslationDisplayMode,
          this.Config.RemoveDiacriticsWhenUsingReplacementQuest,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Determines whether translated ScenarioTree slot text is ready for
  ///     native application or tooltip rendering.
  /// </summary>
  /// <param name="translatedQuestText">The translated ScenarioTree text.</param>
  /// <returns><c>true</c> when the translated text exists.</returns>
  internal static bool IsTranslatedPayloadReady(string? translatedQuestText)
  {
    return !string.IsNullOrWhiteSpace(translatedQuestText);
  }

  /// <summary>Checks configuration and lifecycle before touching quest state or reading the HUD.</summary>
  /// <param name="addon">The live addon from the draw event.</param>
  /// <param name="language">The current client language.</param>
  /// <param name="now">Monotonic milliseconds.</param>
  /// <returns>True when a live capture or presentation check is due.</returns>
  internal unsafe bool ShouldRefreshScenarioTree(AtkUnitBase* addon, ClientLanguage language, long now)
  {
    if (addon == null || !addon->IsVisible)
    {
      return false;
    }

    if (this.scenarioTreeOwner != 0 && this.scenarioTreeOwner != (nint)addon)
    {
      // The old instance is gone. Never dereference its nodes during cleanup.
      this.ResetScenarioTreeState();
    }

    if (!this.Config.TranslateScenarioTree || this.DisableTranslationAccordingToState())
    {
      if (this.scenarioTreeOwner != 0)
      {
        this.RestoreScenarioTreeOriginals(addon);
        this.ResetScenarioTreeState();
      }

      return false;
    }

    var scope = (language, this.Config.Lang, this.Config.ChosenTransEngine, this.Config.TranslateAlreadyTranslatedTexts);
    var mode = TranslationDisplayModeHelper.GetEffectiveDisplayMode(
        this.Config.ScenarioTreeTranslationDisplayMode, this.Config.OverlayOnlyLanguage);
    var removeDiacritics = this.ScenarioTreeShouldRemoveDiacritics;
    if (this.scenarioTreeScope != scope)
    {
      this.RestoreScenarioTreeOriginals(addon);
      this.ClearScenarioTreeHover();
      this.scenarioTreeRuntimeEntries.Clear();
      this.scenarioTreeScope = scope;
      this.currentScenarioTreeDataReady = false;
    }
    else if (this.lastAppliedDisplayMode != mode || this.lastRemoveDiacritics != removeDiacritics)
    {
      this.currentScenarioTreeDataReady = false;
    }
    else if (now < this.nextScenarioTreeCheck)
    {
      if (!this.checkTitleAfterUpdate || !this.currentScenarioTreeDataReady)
      {
        return false;
      }

      // The two update events can fire together, including when only a timer changed.
      // Check just the live label. Leave the next geometry check on its original deadline.
      this.checkTitleAfterUpdate = false;
      if (!this.ScenarioTreeWritesNativeTranslation ||
          !this.scenarioTreeRuntimeEntries.TryGetValue(MainScenarioValueIndex, out var main) ||
          main.TextNodeKey == 0)
      {
        return false;
      }

      var title = GetMainScenarioTitle(addon->GetComponentByNodeId(MainScenarioButtonNodeId));
      if (title == null || ((nint)title == main.TextNodeKey && title->NodeText.AsSpan().SequenceEqual(main.DisplayBytes)))
      {
        return false;
      }
    }

    this.scenarioTreeOwner = (nint)addon;
    this.checkTitleAfterUpdate = false;
    this.lastAppliedDisplayMode = mode;
    this.lastRemoveDiacritics = removeDiacritics;
    this.nextScenarioTreeCheck = now + RetryIntervalMs;
    return true;
  }

  /// <summary>Resolves changed quest slots after native assignment and repairs any reset presentation.</summary>
  /// <param name="addon">The current lifecycle event's addon.</param>
  /// <param name="data">The agent's current slots, if available.</param>
  /// <param name="sourceLanguage">The client language captured for this draw.</param>
  /// <param name="now">Monotonic milliseconds.</param>
  internal unsafe void RefreshScenarioTree(
      AtkUnitBase* addon,
      AgentScenarioTree.AgentScenarioTreeData* data,
      SourceClientLanguage sourceLanguage,
      long now)
  {
    var mainId = data == null ? 0 : ResolveMainScenarioQuestRowId(data);
    var jobId = data == null ? 0 : ResolveJobScenarioQuestRowId(data);
    var button = addon->GetComponentByNodeId(MainScenarioButtonNodeId);
    var title = GetMainScenarioTitle(button);
    if (title != null && !title->IsVisible())
    {
      title = null;
    }

    if (jobId != 0 && !TryGetScenarioTreeString(addon, JobScenarioValueIndex, out _))
    {
      jobId = 0;
    }

    if (this.currentScenarioTreeDataReady &&
        this.scenarioTreeRuntimeEntries.Count == (jobId == 0 ? 1 : 2) &&
        this.MatchesScenarioSlot(addon, MainScenarioValueIndex, mainId, (nint)title) &&
        (jobId == 0 || this.MatchesScenarioSlot(addon, JobScenarioValueIndex, jobId, 0)))
    {
      this.nextScenarioTreeCheck = now + TitleCheckIntervalMs;
      this.ApplyScenarioTreePresentation(addon, button, title, now);
      return;
    }

    var visibleEntries = this.CollectVisibleScenarioTreeEntries(addon, title, mainId, jobId);
    if (visibleEntries.Count == 0)
    {
      this.RestoreScenarioTreeOriginals(addon);
      this.scenarioTreeRuntimeEntries.Clear();
      this.ClearScenarioTreeHover();
      this.currentScenarioTreeDataReady = false;
      this.ClearScenarioTreeWaitingState();
      return;
    }

    Dictionary<int, ScenarioTreeRuntimeEntry> runtimeEntries = new();
    HashSet<string> blockingQuestLabels = new(StringComparer.Ordinal);

    foreach (var visibleEntry in visibleEntries)
    {
      if (!this.TryResolveVisibleScenarioTreeEntry(
              visibleEntry,
              sourceLanguage,
              out var runtimeEntry,
              out var blockingQuestLabel))
      {
        blockingQuestLabels.Add(blockingQuestLabel);
      }

      runtimeEntries[runtimeEntry.ValueIndex] = runtimeEntry;
    }

    this.scenarioTreeRuntimeEntries.Clear();
    foreach (var (valueIndex, runtimeEntry) in runtimeEntries)
    {
      this.scenarioTreeRuntimeEntries[valueIndex] = runtimeEntry;
    }

    if (blockingQuestLabels.Count != 0)
    {
      this.currentScenarioTreeDataReady = false;
      this.RestoreScenarioTreeOriginals(addon);
      this.ClearScenarioTreeHover();
      this.NotifyScenarioTreeWaitingForQuestData(blockingQuestLabels);
      return;
    }

    this.currentScenarioTreeDataReady = true;
    this.nextScenarioTreeCheck = now + TitleCheckIntervalMs;
    this.ClearScenarioTreeWaitingState();
    this.ClearScenarioTreeHover();
    this.ApplyScenarioTreePresentation(addon, button, title, now);
  }

  /// <summary>
  ///     Resolves the title owned by the main scenario button, independently of its displayed text.
  /// </summary>
  /// <param name="button">The live main scenario button.</param>
  /// <returns>The current title, or null while the button is unavailable.</returns>
  private static unsafe AtkTextNode* GetMainScenarioTitle(AtkComponentBase* button)
  {
    var node = button == null ? null : button->GetNodeById(ScenarioTreeQuestTitleNodeId);
    return node != null && node->Type == NodeType.Text ? (AtkTextNode*)node : null;
  }

  /// <summary>
  ///     Collects the currently visible ScenarioTree quest slots.
  /// </summary>
  /// <param name="addon">The live ScenarioTree addon.</param>
  /// <param name="title">The current main scenario button label, if visible.</param>
  /// <param name="mainId">The active main quest.</param>
  /// <param name="jobId">The active job quest.</param>
  /// <returns>The visible quest slots.</returns>
  private unsafe List<ScenarioTreeVisibleEntry> CollectVisibleScenarioTreeEntries(
      AtkUnitBase* addon,
      AtkTextNode* title,
      uint mainId,
      uint jobId)
  {
    List<ScenarioTreeVisibleEntry> atkValueEntries = [];
    this.AddScenarioTreeSlot(addon, MainScenarioValueIndex, mainId, atkValueEntries);
    this.AddScenarioTreeSlot(addon, JobScenarioValueIndex, jobId, atkValueEntries);
    if (title != null)
    {
      // Slot 7 and button 13/6 are two views of the same quest. The button can contain
      // a translated, ellipsized copy after a zone change. Keep the slot's full source.
      if (atkValueEntries.Count != 0 && atkValueEntries[0].ValueIndex == MainScenarioValueIndex)
      {
        atkValueEntries[0] = atkValueEntries[0] with { TextNodeKey = (nint)title };
      }
      else if (this.appliedMainTitle is { } applied && (mainId == 0 || applied.QuestRowId == mainId) &&
               MatchesTitle(title, applied.DisplayBytes))
      {
        atkValueEntries.Add(new ScenarioTreeVisibleEntry(MainScenarioValueIndex, mainId, applied.OriginalText, (nint)title));
      }
      else if (TryReadScenarioTreeVisibleTitleText(title, out var source))
      {
        atkValueEntries.Add(new ScenarioTreeVisibleEntry(MainScenarioValueIndex, mainId, source, (nint)title));
      }

      return atkValueEntries;
    }

    var titleTextNodeEntries = this.CollectScenarioTreeTitleTextNodeEntries(
        addon,
        atkValueEntries);
    if (titleTextNodeEntries.Count == 0)
    {
      return atkValueEntries;
    }

    HashSet<string> titleTexts = new(StringComparer.Ordinal);
    foreach (var titleTextNodeEntry in titleTextNodeEntries)
    {
      titleTexts.Add(titleTextNodeEntry.OriginalText);
    }

    foreach (var atkValueEntry in atkValueEntries)
    {
      if (!titleTexts.Contains(atkValueEntry.OriginalText))
      {
        titleTextNodeEntries.Add(atkValueEntry);
      }
    }

    return titleTextNodeEntries;
  }

  /// <summary>Checks the live source without decoding it or resolving quest progress again.</summary>
  /// <param name="addon">The live HUD.</param>
  /// <param name="index">The value slot.</param>
  /// <param name="questId">The agent's quest ID.</param>
  /// <param name="node">The current text node or zero for a value-only row.</param>
  /// <returns>True for a previously resolved title in the same live slot.</returns>
  private unsafe bool MatchesScenarioSlot(AtkUnitBase* addon, int index, uint questId, nint node)
  {
    if (!this.scenarioTreeRuntimeEntries.TryGetValue(index, out var entry) ||
        entry.QuestRowId != questId || entry.TextNodeKey != node || !entry.IsTitle)
    {
      return false;
    }

    if (!TryGetScenarioTreeString(addon, index, out var bytes))
    {
      return node != 0 && (MatchesTitle((AtkTextNode*)node, entry.SourceBytes) ||
                           MatchesTitle((AtkTextNode*)node, entry.DisplayBytes));
    }

    return bytes.SequenceEqual(entry.SourceBytes) ||
           (this.scenarioTreeValueMutations.ContainsKey(index) && bytes.SequenceEqual(entry.DisplayBytes));
  }

  /// <summary>Captures a changed quest slot from its agent ID and game-provided source.</summary>
  /// <param name="addon">The live HUD.</param>
  /// <param name="index">The value slot.</param>
  /// <param name="questId">The agent's quest ID.</param>
  /// <param name="entries">The active quest slots.</param>
  private unsafe void AddScenarioTreeSlot(
      AtkUnitBase* addon, int index, uint questId, List<ScenarioTreeVisibleEntry> entries)
  {
    if (questId == 0 || addon->AtkValues == null || (uint)index >= addon->AtkValuesCount ||
        !TryGetScenarioTreeText(addon->AtkValues, index, out var text))
    {
      return;
    }

    var original = this.ResolveOriginalScenarioTreeText(index, text);
    if (!string.IsNullOrWhiteSpace(original))
    {
      entries.Add(new ScenarioTreeVisibleEntry(index, questId, original, 0));
    }
  }

  /// <summary>
  ///     Collects ScenarioTree title nodes observed by addon probing.
  /// </summary>
  /// <param name="addon">The live ScenarioTree addon.</param>
  /// <param name="atkValueEntries">The AtkValue-backed rows, if any.</param>
  /// <returns>The visible text-node-backed quest title rows.</returns>
  private unsafe List<ScenarioTreeVisibleEntry>
      CollectScenarioTreeTitleTextNodeEntries(
          AtkUnitBase* addon,
          IReadOnlyCollection<ScenarioTreeVisibleEntry> atkValueEntries)
  {
    List<ScenarioTreeVisibleEntry> visibleEntries = [];
    var nextValueIndex = ScenarioTreeTextNodeValueIndexOffset;

    foreach (var textNodeAddress in ResolveScenarioTreeVisibleTitleTextNodes(addon))
    {
      var textNode = (AtkTextNode*)textNodeAddress;
      if (!TryReadScenarioTreeVisibleTitleText(textNode, out var visibleText))
      {
        continue;
      }

      var valueIndex = nextValueIndex++;
      var originalText = this.ResolveOriginalScenarioTreeText(
          valueIndex,
          visibleText,
          textNodeKey: textNodeAddress);
      if (string.IsNullOrWhiteSpace(originalText))
      {
        continue;
      }

      var matchingAtkValueEntry = atkValueEntries.FirstOrDefault(
          entry => string.Equals(
              entry.OriginalText,
              originalText,
              StringComparison.Ordinal));
      visibleEntries.Add(
          new ScenarioTreeVisibleEntry(
              valueIndex,
              matchingAtkValueEntry?.QuestRowId ?? 0,
              originalText,
              textNodeAddress));
    }

    return visibleEntries;
  }

  /// <summary>
  ///     Tries to resolve one visible ScenarioTree quest slot entirely from
  ///     canonical quest data and persisted quest plates.
  /// </summary>
  /// <param name="visibleEntry">The visible quest slot.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="runtimeEntry">The resolved runtime entry.</param>
  /// <param name="blockingQuestLabel">
  ///     The quest label to use if this visible quest blocks activation.
  /// </param>
  /// <returns>
  ///     <c>true</c> when the required translated payload is already stored in
  ///     the DB.
  /// </returns>
  private bool TryResolveVisibleScenarioTreeEntry(
      ScenarioTreeVisibleEntry visibleEntry,
      SourceClientLanguage sourceLanguage,
      out ScenarioTreeRuntimeEntry runtimeEntry,
      out string blockingQuestLabel)
  {
    blockingQuestLabel = visibleEntry.OriginalText;
    this.scenarioTreeRuntimeEntries.TryGetValue(visibleEntry.ValueIndex, out var previous);
    var sameSource = previous != null && previous.QuestRowId == visibleEntry.QuestRowId &&
                     previous.OriginalText == visibleEntry.OriginalText;
    if (sameSource && previous!.IsTitle && IsTranslatedPayloadReady(previous.TranslatedText))
    {
      // A HUD rebuild or a mode change can move the same title to a new node.
      runtimeEntry = this.CreateScenarioTreeRuntimeEntry(visibleEntry, previous.TranslatedText, isTitle: true);
      return true;
    }

    var translatedText = string.Empty;
    var isTitle = true;
    var questId = visibleEntry.QuestRowId;
    if (questId != 0 && this.scenarioTreeScope is { } scope &&
        QuestProgressResolver.TryGetCachedQuestProgress(
            new QuestProgressCapture(questId, QuestManager.GetQuestSequence(questId), scope.Source),
            out var progress))
    {
      isTitle = visibleEntry.OriginalText == progress.QuestName;
      var plate = this.FindScenarioTreeQuestPlate(progress, sourceLanguage);
      if (plate != null && !this.TryResolveScenarioTreeTranslatedText(visibleEntry, progress, plate, out translatedText))
      {
        translatedText = string.Empty;
      }
    }
    else
    {
      // The HUD can appear before ToDoList or prefetch has loaded the quest sheet.
      // The existing name reader also uses the shared cache and asynchronous writer.
      this.TryResolveScenarioTreeFallbackTranslation(visibleEntry, sourceLanguage, out translatedText);
    }

    runtimeEntry = this.CreateScenarioTreeRuntimeEntry(visibleEntry, translatedText, isTitle);
    if (IsTranslatedPayloadReady(translatedText))
    {
      return true;
    }

    // Poll the shared lookup on cooldown, but request prefetch only once per missing source.
    if (questId != 0 && (!sameSource || IsTranslatedPayloadReady(previous!.TranslatedText)))
    {
      this.RequestAcceptedQuestPrefetch(questId);
    }

    return false;
  }

  /// <summary>Uses the ToDoList cache identity without rebuilding the quest's canonical rows.</summary>
  /// <param name="progress">The live quest, sequence and source content.</param>
  /// <param name="sourceLanguage">The language captured for this refresh.</param>
  /// <returns>The committed quest projection when available.</returns>
  internal QuestPlate? FindScenarioTreeQuestPlate(QuestProgressSnapshot progress, SourceClientLanguage sourceLanguage)
  {
    var lookup = this.CreateQuestPlate(
        sourceLanguage,
        progress.QuestName,
        QuestCanonicalData.ResolveCurrentSequenceText(progress),
        progress.QuestId.ToString(CultureInfo.InvariantCulture));
    lookup.SourceContentHash = progress.ContentHash;
    lookup.QuestTextSheetName = progress.QuestSheetName;
    return this.FindQuestPlateCacheFirst(lookup, sourceLanguage);
  }

  /// <summary>
  ///     Resolves ScenarioTree text from the broker cache or from a legacy
  ///     visible-text row when canonical quest data is not ready yet.
  /// </summary>
  /// <param name="visibleEntry">The visible ScenarioTree slot.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="translatedText">The resolved translated text.</param>
  /// <returns><c>true</c> when translated text is available.</returns>
  private bool TryResolveScenarioTreeFallbackTranslation(
      ScenarioTreeVisibleEntry visibleEntry,
      SourceClientLanguage sourceLanguage,
      out string translatedText)
  {
    translatedText = string.Empty;

    var fallbackQuestPlate = this.CreateQuestPlate(
        sourceLanguage,
        visibleEntry.OriginalText,
        string.Empty,
        visibleEntry.QuestRowId == 0 ? null : visibleEntry.QuestRowId.ToString(CultureInfo.InvariantCulture));
    // Without an agent ID the full reader falls back to name in the worker. The legacy
    // name reader would first build the complete Lumina name index on the HUD thread.
    var foundFallbackQuestPlate = visibleEntry.QuestRowId == 0
        ? this.FindQuestPlateCacheFirst(fallbackQuestPlate, sourceLanguage)
        : this.FindQuestPlateByName(fallbackQuestPlate);
    if (foundFallbackQuestPlate != null &&
        (string.IsNullOrWhiteSpace(fallbackQuestPlate.QuestId) ||
         string.IsNullOrWhiteSpace(foundFallbackQuestPlate.QuestId) ||
         foundFallbackQuestPlate.QuestId == fallbackQuestPlate.QuestId) &&
        foundFallbackQuestPlate.QuestName == visibleEntry.OriginalText &&
        IsTranslatedPayloadReady(foundFallbackQuestPlate.TranslatedQuestName))
    {
      translatedText =
          foundFallbackQuestPlate.TranslatedQuestName ?? string.Empty;
      return true;
    }

    return false;
  }

  /// <summary>
  ///     Tries to resolve the native ScenarioTree agent data.
  /// </summary>
  /// <param name="scenarioTreeData">The agent data, if any.</param>
  /// <returns>True when the agent data is available.</returns>
  private static unsafe bool TryGetScenarioTreeAgentData(
      out AgentScenarioTree.AgentScenarioTreeData* scenarioTreeData)
  {
    scenarioTreeData = null;

    var scenarioTreeAgent = AgentScenarioTree.Instance();
    if (scenarioTreeAgent == null || scenarioTreeAgent->Data == null)
    {
      return false;
    }

    scenarioTreeData = scenarioTreeAgent->Data;
    return true;
  }

  /// <summary>
  ///     Resolves the current main-scenario quest row id from the native
  ///     ScenarioTree agent state.
  /// </summary>
  /// <param name="scenarioTreeData">The live agent data.</param>
  /// <returns>The current main-scenario quest row id, or 0.</returns>
  private static unsafe uint ResolveMainScenarioQuestRowId(
      AgentScenarioTree.AgentScenarioTreeData* scenarioTreeData)
  {
    var mainScenarioQuestIds = scenarioTreeData->MainScenarioQuestIds;
    var selectedQuestIndex = Math.Min((int)scenarioTreeData->MSQPathIndex, 2);
    var selectedQuestId = mainScenarioQuestIds[selectedQuestIndex];
    if (selectedQuestId == 0)
    {
      for (var i = 0; i < 3; i++)
      {
        if (mainScenarioQuestIds[i] != 0)
        {
          selectedQuestId = mainScenarioQuestIds[i];
          break;
        }
      }
    }

    if (selectedQuestId == 0)
    {
      selectedQuestId = mainScenarioQuestIds[3];
    }

    return selectedQuestId == 0
        ? 0
        : selectedQuestId | 0x10000U;
  }

  /// <summary>
  ///     Resolves the current job-scenario quest row id from the native
  ///     ScenarioTree agent state.
  /// </summary>
  /// <param name="scenarioTreeData">The live agent data.</param>
  /// <returns>The current job-scenario quest row id, or 0.</returns>
  private static unsafe uint ResolveJobScenarioQuestRowId(
      AgentScenarioTree.AgentScenarioTreeData* scenarioTreeData)
  {
    var jobQuestIds = scenarioTreeData->JobQuestIds;
    var selectedQuestIndex = Math.Min((int)scenarioTreeData->JobQuestIndex, 1);
    var selectedQuestId = jobQuestIds[selectedQuestIndex];
    if (selectedQuestId == 0)
    {
      for (var i = 0; i < 2; i++)
      {
        if (jobQuestIds[i] != 0)
        {
          selectedQuestId = jobQuestIds[i];
          break;
        }
      }
    }

    return selectedQuestId == 0
        ? 0
        : selectedQuestId | 0x10000U;
  }

  /// <summary>
  ///     Tries to resolve the translated ScenarioTree text for one visible slot
  ///     from the canonical quest payload already persisted in the DB.
  /// </summary>
  /// <param name="visibleEntry">The visible ScenarioTree slot.</param>
  /// <param name="progress">The quest snapshot used for the cache lookup.</param>
  /// <param name="questPlate">The translated quest plate.</param>
  /// <param name="translatedText">The resolved translated text.</param>
  /// <returns>True when the translated text was found in the DB.</returns>
  private bool TryResolveScenarioTreeTranslatedText(
      ScenarioTreeVisibleEntry visibleEntry,
      QuestProgressSnapshot progress,
      QuestPlate questPlate,
      out string translatedText)
  {
    translatedText = string.Empty;

    if (string.Equals(
            visibleEntry.OriginalText,
            progress.QuestName,
            StringComparison.Ordinal))
    {
      translatedText = questPlate.TranslatedQuestName ?? string.Empty;
      return !string.IsNullOrWhiteSpace(translatedText);
    }

    if (string.Equals(
            visibleEntry.OriginalText,
            QuestCanonicalData.ResolveCurrentSequenceText(progress),
            StringComparison.Ordinal))
    {
      translatedText = questPlate.TranslatedQuestMessage ?? string.Empty;
      return !string.IsNullOrWhiteSpace(translatedText);
    }

    foreach (var objectiveRow in progress.QuestSteps)
    {
      if (!string.Equals(
              objectiveRow.Text,
              visibleEntry.OriginalText,
              StringComparison.Ordinal))
      {
        continue;
      }

      if (questPlate.TryGetTranslatedObjectiveText(
              objectiveRow.KeyText,
              objectiveRow.Text,
              out translatedText) &&
          !string.IsNullOrWhiteSpace(translatedText))
      {
        return true;
      }
    }

    foreach (var summaryRow in progress.QuestSeqTexts)
    {
      if (!string.Equals(
              summaryRow.Text,
              visibleEntry.OriginalText,
              StringComparison.Ordinal))
      {
        continue;
      }

      if (questPlate.TryGetTranslatedSummaryText(
              summaryRow.KeyText,
              summaryRow.Text,
              out translatedText) &&
          !string.IsNullOrWhiteSpace(translatedText))
      {
        return true;
      }
    }

    foreach (var systemRow in progress.QuestSystemTexts)
    {
      if (!string.Equals(
              systemRow.Text,
              visibleEntry.OriginalText,
              StringComparison.Ordinal))
      {
        continue;
      }

      if (questPlate.TryGetTranslatedSystemText(
              systemRow.KeyText,
              systemRow.Text,
              out translatedText) &&
          !string.IsNullOrWhiteSpace(translatedText))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>Prepares the active slot once so a repaint can compare native UTF-8 buffers directly.</summary>
  /// <param name="entry">The current binding.</param>
  /// <param name="translatedText">The complete translation, or empty while pending.</param>
  /// <param name="isTitle">Whether the row is independent of objective progression.</param>
  /// <returns>The display and hover payload for this slot.</returns>
  private ScenarioTreeRuntimeEntry CreateScenarioTreeRuntimeEntry(
      ScenarioTreeVisibleEntry entry, string translatedText, bool isTitle)
  {
    var displayText = this.ScenarioTreeShouldRemoveDiacritics && IsTranslatedPayloadReady(translatedText)
        ? this.NormalizeQuestText(translatedText)
        : translatedText;
    return new ScenarioTreeRuntimeEntry(
        $"{ScenarioTreeHoverPrefix}{entry.QuestRowId}-{entry.ValueIndex}",
        entry.ValueIndex,
        entry.QuestRowId,
        entry.OriginalText,
        translatedText,
        entry.TextNodeKey,
        isTitle,
        displayText,
        Encoding.UTF8.GetBytes(entry.OriginalText),
        Encoding.UTF8.GetBytes(displayText));
  }

  /// <summary>
  ///     Resolves the original visible text for a ScenarioTree slot, even if
  ///     the addon currently shows translated text from a previously applied
  ///     mode.
  /// </summary>
  /// <param name="valueIndex">The addon value index.</param>
  /// <param name="visibleText">The current visible text.</param>
  /// <param name="textNodeKey">The backing visible text-node key, if any.</param>
  /// <returns>The original source text for that slot.</returns>
  private string ResolveOriginalScenarioTreeText(
      int valueIndex,
      string visibleText,
      nint textNodeKey = 0)
  {
    var mutation = textNodeKey != nint.Zero
        ? this.scenarioTreeNodeMutations.GetValueOrDefault(textNodeKey)
        : this.scenarioTreeValueMutations.GetValueOrDefault(valueIndex);
    return string.Equals(visibleText, mutation.AppliedText?.Trim(), StringComparison.Ordinal)
        ? mutation.OriginalText.Trim()
        : visibleText;
  }

  /// <summary>Applies a validated binding and renews hover only when its rectangle or lifetime changes.</summary>
  /// <param name="addon">The current addon.</param>
  /// <param name="button">The current main button.</param>
  /// <param name="title">The current visible title.</param>
  /// <param name="now">Monotonic milliseconds.</param>
  private unsafe void ApplyScenarioTreePresentation(
      AtkUnitBase* addon, AtkComponentBase* button, AtkTextNode* title, long now)
  {
    if (title != null &&
        this.scenarioTreeRuntimeEntries.TryGetValue(MainScenarioValueIndex, out var main) &&
        main.TextNodeKey == (nint)title &&
        !MatchesTitle(title, main.DisplayBytes) && !MatchesTitle(title, main.SourceBytes) &&
        !(this.appliedMainTitle is { } previous && previous.OriginalText == main.OriginalText &&
          MatchesTitle(title, previous.DisplayBytes)))
    {
      // During a zone or quest transition the value and the button can change on different frames.
      this.RestoreScenarioTreeOriginals(addon);
      this.ClearScenarioTreeHover();
      return;
    }

    if (this.ScenarioTreeWritesNativeTranslation)
    {
      foreach (var entry in this.scenarioTreeRuntimeEntries.Values)
      {
        if (entry.TextNodeKey != 0)
        {
          this.ApplyScenarioTreeTextNodePresentation(addon, button, title, entry);
        }
        else
        {
          this.ApplyScenarioTreeValue(addon, entry);
        }
      }
    }
    else
    {
      this.RestoreScenarioTreeOriginals(addon);
    }

    if (!this.ScenarioTreeUsesHoverTooltips)
    {
      return;
    }

    var anchor = title != null ? (AtkResNode*)title : addon->RootNode;
    if (anchor != null)
    {
      var bounds = (anchor->ScreenX, anchor->ScreenY, anchor->ScaleX, anchor->ScaleY, anchor->Width, anchor->Height);
      if (bounds == this.hoverBounds && now < this.nextHoverRenewal)
      {
        return;
      }

      this.hoverBounds = bounds;
    }

    this.nextHoverRenewal = now + HoverRenewalIntervalMs;
    this.RefreshScenarioTreeHoverTargets(addon);
  }

  /// <summary>Matches a full label or the prefix retained by the native ellipsis formatter.</summary>
  /// <param name="title">The live main scenario title.</param>
  /// <param name="expected">The complete UTF-8 text for this binding.</param>
  /// <returns>True when the label is a rendering of the expected text.</returns>
  private static unsafe bool MatchesTitle(AtkTextNode* title, ReadOnlySpan<byte> expected)
  {
    var visible = title->NodeText.AsSpan();
    return visible.SequenceEqual(expected) ||
           ((title->TextFlags & TextFlags.Ellipsis) != 0 && visible.Length > 3 &&
            (visible.EndsWith("..."u8) || visible.EndsWith("…"u8)) && expected.StartsWith(visible[..^3]));
  }

  /// <summary>Writes a legacy value only while it still holds the source for this binding.</summary>
  /// <param name="addon">The current HUD.</param>
  /// <param name="entry">The value-backed quest.</param>
  private unsafe void ApplyScenarioTreeValue(AtkUnitBase* addon, ScenarioTreeRuntimeEntry entry)
  {
    var index = entry.ValueIndex;
    if (!IsTranslatedPayloadReady(entry.DisplayText) ||
        !TryGetScenarioTreeString(addon, index, out var bytes) ||
        bytes.SequenceEqual(entry.DisplayBytes) || !bytes.SequenceEqual(entry.SourceBytes))
    {
      return;
    }

    this.scenarioTreeMutationOwner = (nint)addon;
    this.scenarioTreeValueMutations[index] = new NativeTextMutation(entry.OriginalText, entry.DisplayText);
    if (index == MainScenarioValueIndex)
    {
      // Native assignment can copy the value to a new button before the next draw.
      this.appliedMainTitle = entry;
    }

    addon->AtkValues[index].SetManagedString(entry.DisplayText);
  }

  /// <summary>Restores only still-owned text in the live addon instance.</summary>
  /// <param name="addon">The current addon, including during hide or finalize.</param>
  private unsafe void RestoreScenarioTreeOriginals(AtkUnitBase* addon)
  {
    if (addon == null || (nint)addon != this.scenarioTreeMutationOwner)
    {
      return;
    }

    if (addon->AtkValues != null)
    {
      foreach (var (index, mutation) in this.scenarioTreeValueMutations)
      {
        if ((uint)index < addon->AtkValuesCount &&
            TryGetScenarioTreeText(addon->AtkValues, index, out var liveText) &&
            mutation.Owns(liveText))
        {
          addon->AtkValues[index].SetManagedString(mutation.OriginalText);
        }
      }
    }

    var button = addon->GetComponentByNodeId(MainScenarioButtonNodeId);
    var title = GetMainScenarioTitle(button);
    if (button != null && this.mainScenarioLayout != null)
    {
      this.UpdateMainScenarioLayout(button, title, null);
    }

    if (title != null)
    {
      // The game may have rebuilt button 13/6 or truncated our replacement since the last draw.
      // For a different label address require the original value in slot 7 as well.
      if (this.appliedMainTitle is { } applied && MatchesTitle(title, applied.DisplayBytes) &&
          (TryGetScenarioTreeString(addon, MainScenarioValueIndex, out var source)
              ? source.SequenceEqual(applied.SourceBytes)
              : applied.TextNodeKey == (nint)title))
      {
        title->SetText(applied.OriginalText);
      }
      else if (this.scenarioTreeNodeMutations.Remove((nint)title, out var owned) &&
               owned.Owns(title->NodeText.ToString()))
      {
        title->SetText(owned.OriginalText);
      }
    }

    if (this.scenarioTreeNodeMutations.Count != 0)
    {
      foreach (var nodeAddress in AddonTextNodeResolvers.ResolveReadableTextNodes(addon, includeHidden: true))
      {
        if (this.scenarioTreeNodeMutations.TryGetValue(nodeAddress, out var mutation))
        {
          var node = (AtkTextNode*)nodeAddress;
          if (node->AtkResNode.NodeId != ScenarioTreeQuestTitleNodeId)
          {
            continue;
          }

          if (mutation.Owns(node->NodeText.ToString()))
          {
            node->SetText(mutation.OriginalText);
          }
        }
      }
    }

    this.scenarioTreeValueMutations.Clear();
    this.scenarioTreeNodeMutations.Clear();
    this.appliedMainTitle = null;
    this.mainScenarioLayout = null;
    this.mainScenarioMeasurement = null;
    this.scenarioTreeMutationOwner = nint.Zero;
  }

  /// <summary>Repairs the main button independently of whether its title needs rewriting.</summary>
  /// <param name="addon">The current HUD.</param>
  /// <param name="button">The live main button.</param>
  /// <param name="title">The live main title.</param>
  /// <param name="entry">A freshly captured or revalidated text binding.</param>
  private unsafe void ApplyScenarioTreeTextNodePresentation(
      AtkUnitBase* addon, AtkComponentBase* button, AtkTextNode* title, ScenarioTreeRuntimeEntry entry)
  {
    var textNode = (AtkTextNode*)entry.TextNodeKey;
    if (!IsTranslatedPayloadReady(entry.DisplayText))
    {
      return;
    }

    if (textNode == title)
    {
      this.UpdateMainScenarioLayout(button, title, entry.DisplayText);
      if (this.mainScenarioLayout != null)
      {
        this.scenarioTreeMutationOwner = (nint)addon;
      }
    }

    if (textNode->NodeText.AsSpan().SequenceEqual(entry.DisplayBytes))
    {
      return;
    }

    this.scenarioTreeMutationOwner = (nint)addon;
    if (entry.ValueIndex == MainScenarioValueIndex)
    {
      this.appliedMainTitle = entry;
    }
    else
    {
      this.scenarioTreeNodeMutations[entry.TextNodeKey] = new NativeTextMutation(entry.OriginalText, entry.DisplayText);
    }

    textNode->SetText(entry.DisplayText);
  }

  /// <summary>Fits the current button or releases its owned widths without accessing a replaced component.</summary>
  /// <param name="button">The current main scenario button.</param>
  /// <param name="title">The live quest title.</param>
  /// <param name="text">The full translated text, or null on cleanup.</param>
  internal unsafe void UpdateMainScenarioLayout(AtkComponentBase* button, AtkTextNode* title, string? text)
  {
    var titleSlot = button->GetResNodeById(5);
    var background = button->GetNodeById(7);
    var collision = button->GetCollisionNodeById(8);
    if (background != null && background->Type != NodeType.Image)
    {
      background = null;
    }

    // The component root in ScenarioTree.uld is collision 8. Include it only once.
    ReadOnlySpan<nint> nodes = [(nint)button->OwnerNode, (nint)titleSlot, (nint)background, (nint)collision];
    if (text == null)
    {
      this.mainScenarioLayout?.TryReapply(title, nodes, reuse: false);
      this.mainScenarioLayout = null;
      this.mainScenarioMeasurement = null;
      return;
    }

    if (title == null || button->OwnerNode == null || titleSlot == null || background == null || collision == null)
    {
      return;
    }

    var measurement = (text, title->AlignmentFontType, title->FontSize, title->CharSpacing, title->TextFlags);
    if (this.mainScenarioLayout != null && this.mainScenarioLayout.TryReapply(
            title, nodes, this.mainScenarioMeasurement == measurement))
    {
      return;
    }

    if (this.mainScenarioMeasurement != measurement || this.measuredTitleWidth == 0)
    {
      this.measuredTitleWidth = NativeTextNodeLayoutHelper.MeasureReplacementCandidateWidth(title, text);
      this.mainScenarioMeasurement = measurement;
    }

    this.mainScenarioLayout = NativeTextWidthReflow.TryGrow(title, this.measuredTitleWidth, titleSlot->Width, nodes);
  }

  /// <summary>Removes only a previously registered set of hover targets.</summary>
  private void ClearScenarioTreeHover()
  {
    if (this.nextHoverRenewal != 0)
    {
      this.RemoveHoverTooltipsByPrefix(ScenarioTreeHoverPrefix);
      this.nextHoverRenewal = 0;
      this.hoverBounds = null;
    }
  }

  /// <summary>
  ///     Refreshes hover targets for the currently visible ScenarioTree slots.
  /// </summary>
  /// <param name="addon">The live ScenarioTree addon.</param>
  private unsafe void RefreshScenarioTreeHoverTargets(AtkUnitBase* addon)
  {
    var hasNode = false;
    foreach (var entry in this.scenarioTreeRuntimeEntries.Values)
    {
      if (entry.TextNodeKey == 0)
      {
        continue;
      }

      hasNode = true;
      this.RegisterTranslatedHoverTooltip(
          entry.Key,
          (AtkTextNode*)entry.TextNodeKey,
          entry.OriginalText,
          entry.TranslatedText,
          translatedPayloadReady: true,
          swapEnabled: this.ScenarioTreeHoverShowsOriginal,
          forceEnabled: true,
          denseHitbox: true);
    }

    if (hasNode)
    {
      return;
    }

    var orderedEntries = this.scenarioTreeRuntimeEntries.Values.OrderBy(entry => entry.ValueIndex).ToList();
    var originalText = string.Join(
        $"{Environment.NewLine}{Environment.NewLine}",
        orderedEntries
            .Select(entry => entry.OriginalText)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.Ordinal));
    var translatedText = string.Join(
        $"{Environment.NewLine}{Environment.NewLine}",
        orderedEntries
            .Select(entry => entry.TranslatedText)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.Ordinal));
    if (string.IsNullOrWhiteSpace(originalText) ||
        string.IsNullOrWhiteSpace(translatedText))
    {
      this.RemoveHoverTooltipsByPrefix(ScenarioTreeHoverPrefix);
      return;
    }

    this.RegisterTranslatedHoverTooltip(
        $"{ScenarioTreeHoverPrefix}{(nint)addon:X}",
        addon,
        originalText,
        translatedText,
        translatedPayloadReady: true,
        swapEnabled: this.ScenarioTreeHoverShowsOriginal,
        forceEnabled: true,
        denseHitbox: true);
  }

  /// <summary>
  ///     Emits a notification while the ScenarioTree is waiting for all visible
  ///     quest data to exist in the DB.
  /// </summary>
  /// <param name="blockingQuestLabels">The visible quest labels still waiting.</param>
  private void NotifyScenarioTreeWaitingForQuestData(
      IReadOnlyCollection<string> blockingQuestLabels)
  {
    if (!this.Config.ShowQuestProgressNotifications)
    {
      return;
    }

    if (!this.scenarioTreeWaitingNotificationGate.TryBeginWaiting(
            blockingQuestLabels.Count))
    {
      return;
    }

    NotificationManager.AddNotification(new Notification
    {
      Title = Resources.Name,
      Content = string.Format(
          CultureInfo.CurrentCulture,
          Resources.ScenarioTreeAwaitingQuestDataNotification,
          blockingQuestLabels.Count),
      Icon = FontAwesomeIcon.Book.ToNotificationIcon(),
      Type = NotificationType.Info,
    });
  }

  /// <summary>
  ///     Clears the debounced ScenarioTree waiting-notification state.
  /// </summary>
  private void ClearScenarioTreeWaitingState()
  {
    this.scenarioTreeWaitingNotificationGate.Clear();
  }

  /// <summary>
  ///     Handles ScenarioTree refresh and requested-update events.
  /// </summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private unsafe void OnScenarioTreeEvent(AddonEvent type, AddonArgs args)
  {
    // Both events can describe one redraw. Inspect the rendered title only after native assignment.
    this.checkTitleAfterUpdate = true;
    if (!this.currentScenarioTreeDataReady || this.scenarioTreeValueMutations.Count == 0 ||
        !this.Config.TranslateScenarioTree || !this.ScenarioTreeWritesNativeTranslation ||
        this.DisableTranslationAccordingToState())
    {
      return;
    }

    // Value-only rows are consumed before draw. Never replay text into a different owner or source.
    var addon = (AtkUnitBase*)args.Addon.Address;
    if (addon != null && addon->IsVisible && (nint)addon == this.scenarioTreeMutationOwner)
    {
      foreach (var entry in this.scenarioTreeRuntimeEntries.Values)
      {
        if (entry.TextNodeKey == 0)
        {
          this.ApplyScenarioTreeValue(addon, entry);
        }
      }
    }
  }

  /// <summary>Checks the live HUD after native assignment, on mode changes and at bounded retry deadlines.</summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private unsafe void OnScenarioTreePreDrawEvent(AddonEvent type, AddonArgs args)
  {
    var addon = (AtkUnitBase*)args.Addon.Address;
    var now = Environment.TickCount64;
    var language = ClientStateInterface.ClientLanguage;
    if (!this.ShouldRefreshScenarioTree(addon, language, now) ||
        !RuntimeLanguageHelper.TryResolveSourceLanguage(language, out var sourceLanguage))
    {
      return;
    }

    TryGetScenarioTreeAgentData(out var data);
    this.RefreshScenarioTree(addon, data, sourceLanguage, now);
  }

  /// <summary>
  ///     Clears the ScenarioTree runtime state when the addon closes.
  /// </summary>
  /// <param name="type">The lifecycle event.</param>
  /// <param name="args">The lifecycle arguments.</param>
  private unsafe void OnScenarioTreeCleanupEvent(AddonEvent type, AddonArgs args)
  {
    if (!string.Equals(
            args.AddonName,
            ScenarioTreeAddonName,
            StringComparison.Ordinal))
    {
      return;
    }

    var addon = (AtkUnitBase*)args.Addon.Address;
    if ((nint)addon == this.scenarioTreeOwner || this.scenarioTreeOwner == nint.Zero)
    {
      this.RestoreScenarioTreeOriginals(addon);
      this.ResetScenarioTreeState();
    }
  }

  /// <summary>
  ///     Resolves the visible ScenarioTree quest title text nodes observed by
  ///     addon probing.
  /// </summary>
  /// <param name="addon">The live ScenarioTree addon.</param>
  /// <returns>The visible quest-title text node addresses.</returns>
  private static unsafe List<nint> ResolveScenarioTreeVisibleTitleTextNodes(
      AtkUnitBase* addon)
  {
    List<nint> titleTextNodes = [];
    foreach (var textNodeAddress in AddonTextNodeResolvers.ResolveReadableTextNodes(addon))
    {
      var textNode = (AtkTextNode*)textNodeAddress;
      if (TryReadScenarioTreeVisibleTitleText(textNode, out _))
      {
        titleTextNodes.Add(textNodeAddress);
      }
    }

    return titleTextNodes;
  }

  /// <summary>
  ///     Reads a ScenarioTree quest title from the probed visible text node.
  /// </summary>
  /// <param name="textNode">The candidate text node.</param>
  /// <param name="visibleText">The readable visible title text.</param>
  /// <returns><c>true</c> when the node contains a quest title.</returns>
  private static unsafe bool TryReadScenarioTreeVisibleTitleText(
      AtkTextNode* textNode,
      out string visibleText)
  {
    visibleText = string.Empty;
    if (textNode == null ||
        !textNode->IsVisible() ||
        textNode->AtkResNode.NodeId != ScenarioTreeQuestTitleNodeId)
    {
      return false;
    }

    visibleText = ReadScenarioTreeTextNodeText(textNode).Trim();
    return IsScenarioTreeQuestTitleCandidate(visibleText);
  }

  /// <summary>
  ///     Determines whether visible ScenarioTree text should be treated as a
  ///     quest title.
  /// </summary>
  /// <param name="visibleText">The text read from the native node.</param>
  /// <returns><c>true</c> when the text is suitable for translation.</returns>
  private static bool IsScenarioTreeQuestTitleCandidate(string visibleText)
  {
    if (string.IsNullOrWhiteSpace(visibleText))
    {
      return false;
    }

    return !visibleText.StartsWith("X:", StringComparison.OrdinalIgnoreCase) &&
           !string.Equals(
               visibleText,
               "Current Main Scenario Quest",
               StringComparison.Ordinal) &&
           !visibleText.Contains(
               "Confirm Destination",
               StringComparison.Ordinal);
  }

  /// <summary>
  ///     Reads the best plain-text representation from a ScenarioTree text
  ///     node.
  /// </summary>
  /// <param name="textNode">The ScenarioTree text node.</param>
  /// <returns>The readable text, or an empty string.</returns>
  private static unsafe string ReadScenarioTreeTextNodeText(AtkTextNode* textNode)
  {
    if (textNode == null)
    {
      return string.Empty;
    }

    var currentText = textNode->NodeText.ToString();
    if (!string.IsNullOrWhiteSpace(currentText))
    {
      return currentText;
    }

    try
    {
      var originalText = textNode->OriginalTextPointer
          .AsReadOnlySeStringSpan()
          .ExtractText();
      if (!string.IsNullOrWhiteSpace(originalText))
      {
        return originalText;
      }
    }
    catch
    {
      // Keep falling through to the legacy buffer read below.
    }

    try
    {
      return MemoryHelper.ReadSeStringAsString(
          out _,
          (nint)textNode->NodeText.StringPtr.Value);
    }
    catch
    {
      return string.Empty;
    }
  }

  /// <summary>Exposes the current slot only for the duration of the callback.</summary>
  /// <param name="addon">The live addon.</param>
  /// <param name="index">The quest value index.</param>
  /// <param name="bytes">The current UTF-8 bytes.</param>
  /// <returns>True for a populated string value.</returns>
  private static unsafe bool TryGetScenarioTreeString(AtkUnitBase* addon, int index, out ReadOnlySpan<byte> bytes)
  {
    bytes = default;
    if (addon->AtkValues == null || (uint)index >= addon->AtkValuesCount ||
        addon->AtkValues[index].Type is not (ValueType.String or ValueType.ConstString or ValueType.ManagedString) ||
        !addon->AtkValues[index].String.HasValue)
    {
      return false;
    }

    bytes = addon->AtkValues[index].String.AsSpan();
    return !bytes.IsEmpty;
  }

  /// <summary>
  ///     Tries to read one visible ScenarioTree string slot.
  /// </summary>
  /// <param name="atkValues">The live addon payload.</param>
  /// <param name="valueIndex">The value index to read.</param>
  /// <param name="visibleText">The visible string, if any.</param>
  /// <returns>True when a usable visible string was found.</returns>
  private static unsafe bool TryGetScenarioTreeText(
      AtkValue* atkValues,
      int valueIndex,
      out string visibleText)
  {
    visibleText = string.Empty;

    if (atkValues[valueIndex].Type is not
        (ValueType.String or
         ValueType.ConstString or
         ValueType.ManagedString) ||
        !atkValues[valueIndex].String.HasValue)
    {
      return false;
    }

    visibleText = MemoryHelper.ReadSeStringAsString(
        out _,
        (nint)atkValues[valueIndex].String.Value);
    return !string.IsNullOrWhiteSpace(visibleText);
  }

  /// <summary>
  ///     Represents one visible ScenarioTree quest slot.
  /// </summary>
  /// <param name="ValueIndex">The addon value index.</param>
  /// <param name="QuestRowId">The resolved quest row id from AgentScenarioTree.</param>
  /// <param name="OriginalText">The original visible text.</param>
  /// <param name="TextNodeKey">The backing visible text-node key, if any.</param>
  private sealed record ScenarioTreeVisibleEntry(
      int ValueIndex,
      uint QuestRowId,
      string OriginalText,
      nint TextNodeKey);

  /// <summary>Stores the current source, display and bound node for one resolved quest slot.</summary>
  /// <param name="Key">The stable hover key.</param>
  /// <param name="ValueIndex">The addon value index.</param>
  /// <param name="QuestRowId">The canonical quest ID.</param>
  /// <param name="OriginalText">The full source.</param>
  /// <param name="TranslatedText">The unmodified translation.</param>
  /// <param name="TextNodeKey">The current node, or zero for a value-only slot.</param>
  /// <param name="IsTitle">Whether this slot shows a quest name.</param>
  /// <param name="DisplayText">The normalized native replacement.</param>
  /// <param name="SourceBytes">The original slot bytes.</param>
  /// <param name="DisplayBytes">The native replacement bytes.</param>
  private sealed record ScenarioTreeRuntimeEntry(
      string Key,
      int ValueIndex,
      uint QuestRowId,
      string OriginalText,
      string TranslatedText,
      nint TextNodeKey,
      bool IsTitle,
      string DisplayText,
      byte[] SourceBytes,
      byte[] DisplayBytes);
}
