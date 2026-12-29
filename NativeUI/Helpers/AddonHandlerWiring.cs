// <copyright file="AddonHandlerWiring.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using global::Echoglossian.Cache;
using global::Echoglossian.NativeUI.AddonHandlers.Common;

namespace Echoglossian;

public partial class Echoglossian
{
  /// <summary>
  /// Handles the registration of addon handlers.
  /// </summary>
  private unsafe void EgloAddonHandler()
  {
    PluginRuntimeLog.Debug("Echoglossian", "EgloAddonHandler called.");

    this.registeredAddonHandlers =
        [
        ];

    if (!this.configuration.Translate)
    {
      return;
    }

    if (this.configuration.TranslateOperationGuideWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "OperationGuide",
              Handler: new OperationGuideHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
    }

    if (this.configuration.TranslateHudWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "Hud",
              Handler: new HudWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "Hud2",
              Handler: new Hud2WindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
    }

    if (this.configuration.TranslateGameMainMenu)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "AddonContextMenuTitle",
              Handler: new AddonContextMenuTitleHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "_MainCommand",
              Handler: new MainCommandHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "SystemMenu",
              Handler: new SystemMenuHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
    }

    if (this.configuration.TranslateContextMenu)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "ContextMenu",
              Handler: new ContextMenuHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService,
                  this.FindContextMenuText,
                  row => this.InsertContextMenuTextData(row),
                  static () => ContextMenuTextCacheManager.IsPreloaded)));
    }

    if (this.configuration.TranslateActionMenuWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "ActionMenu",
              Handler: new ActionMenuWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
    }

    if (this.configuration.TranslateCharacterWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "Character",
              Handler: new CharacterWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "CharacterClass",
              Handler: new CharacterClassSubWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "CharacterRepute",
              Handler: new CharacterReputeSubWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "CharacterProfile",
              Handler: new CharacterProfileSubWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
      this.registeredAddonHandlers.Add(
          (AddonName: "CharacterStatus",
              Handler: new CharacterStatusSubWindowHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService)));
    }

    if (this.configuration.TranslateTalk)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "Talk",
              Handler: new TalkHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnTalkMessageAsync,
                  (talkMessage, cancellationToken) =>
                      InsertTalkData(talkMessage, cancellationToken),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.talkOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(this.talkOverlay, clearText: true),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont),
                  this.ResolveDialogueInterlocutorHintsAsync)));
    }

    if (this.configuration.TranslateBattleTalk)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_BattleTalk",
              Handler: new BattleTalkHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnBattleTalkMessageAsync,
                  (battleTalkMessage, cancellationToken) =>
                      InsertBattleTalkDataAsync(
                          battleTalkMessage,
                          cancellationToken),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.battleTalkOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.battleTalkOverlay,
                      clearText: true),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont),
                  this.ResolveDialogueInterlocutorHintsAsync)));
    }

    if (this.configuration.TranslateTalkSubtitle)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "TalkSubtitle",
              Handler: new TalkSubtitleHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnTalkSubtitleMessage,
                  this.FindAndReturnTalkSubtitleMessageAsync,
                  (talkSubtitleMessage, cancellationToken) =>
                      InsertTalkSubtitleDataAsync(
                          talkSubtitleMessage,
                          cancellationToken),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.talkSubtitleOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.talkSubtitleOverlay,
                      clearText: true),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateMiniTalk)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_MiniTalk",
               Handler: new MiniTalkHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnMiniTalkMessage,
                  this.FindAndReturnMiniTalkMessageAsync,
                  (miniTalkMessage, cancellationToken) =>
                      InsertMiniTalkData(miniTalkMessage, cancellationToken),
                  (bubbleKey, translatedName, translatedText, originalName) =>
                      this.UpdateMiniTalkBubbleOverlayContent(
                          bubbleKey,
                          translatedName,
                          translatedText,
                          originalName),
                  (bubbleKey, clearText) => this.ClearMiniTalkBubbleOverlay(
                      bubbleKey,
                      clearText),
                  this.SyncMiniTalkBubbleOverlayBounds,
                  AddonTextNodeResolvers.ResolveMiniTalkBubbleTextNodes,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateCutSceneSelectString)
    {
      PluginRuntimeLog.Debug(
          "Echoglossian",
          "Registering CutSceneSelectString handler " +
          $"overlay={this.configuration.UseImGuiForCutSceneSelectString} " +
          $"swap={this.configuration.SwapTextsUsingImGui}");
      this.registeredAddonHandlers.Add(
          (AddonName: "CutSceneSelectString",
              Handler: new CutSceneSelectStringHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnCutSceneSelectStringMessage,
                  this.FindAndReturnCutSceneSelectStringMessageAsync,
                  (selectString, cancellationToken) =>
                      InsertCutSceneSelectStringData(
                          selectString,
                          cancellationToken),
                  (translatedQuestion, translatedOptions, originalQuestion) =>
                      this.UpdateOverlayContent(
                          this.cutSceneSelectStringOverlay,
                          translatedQuestion,
                          translatedOptions,
                          originalQuestion),
                  () => this.ClearOverlay(
                      this.cutSceneSelectStringOverlay,
                      clearText: true),
                  addon => this.UpdateOverlayBounds(
                      this.cutSceneSelectStringOverlay,
                      addon),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
      PluginRuntimeLog.Debug("Echoglossian", "CutSceneSelectString handler registered");
    }

    if (this.configuration.TranslateYesNoScreen)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "SelectYesno",
              Handler: new SelectYesNoHandler(
                  this.configuration,
                  TranslationService,
                  this.hoverTooltipManager,
                  this.FindSelectionDialogText,
                  this.FindSelectionDialogTextAsync,
                  (selectionDialogText, cancellationToken) =>
                      this.InsertSelectionDialogTextData(
                          selectionDialogText,
                          cancellationToken),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateSelectOk)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "SelectOk",
              Handler: new SelectOkHandler(
                  this.configuration,
                  TranslationService,
                  this.hoverTooltipManager,
                  this.FindSelectionDialogText,
                  this.FindSelectionDialogTextAsync,
                  (selectionDialogText, cancellationToken) =>
                      this.InsertSelectionDialogTextData(
                          selectionDialogText,
                          cancellationToken),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateSelectString)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "SelectString",
              Handler: new SelectStringHandler(
                  this.configuration,
                  TranslationService,
                  this.hoverTooltipManager,
                  this.FindAndReturnCutSceneSelectStringMessage,
                  this.FindAndReturnCutSceneSelectStringMessageAsync,
                  (selectString, cancellationToken) =>
                      InsertCutSceneSelectStringData(
                          selectString,
                          cancellationToken),
                  this.FindSelectionDialogText,
                  this.FindSelectionDialogTextAsync,
                  (selectionDialogText, cancellationToken) =>
                      this.InsertSelectionDialogTextData(
                          selectionDialogText,
                          cancellationToken),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateSelectIconString)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "SelectIconString",
              Handler: new SelectIconStringHandler(
                  this.configuration,
                  TranslationService,
                  this.hoverTooltipManager,
                  this.FindSelectionDialogText,
                  this.FindSelectionDialogTextAsync,
                  (selectionDialogText, cancellationToken) =>
                      this.InsertSelectionDialogTextData(
                          selectionDialogText,
                          cancellationToken),
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (this.configuration.TranslateTooltipAddon)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "Tooltip",
              Handler: new TooltipHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService,
                  this.tooltipAddonOverlay,
                  this.tooltipAddonAnchoredOverlayRuntime,
                  this.ResolveQuestTooltipTextCacheFirst,
                  this.FindTooltipText,
                  this.FindTooltipTextCandidates,
                  this.InsertTooltipTextData,
                  this.EnsureTooltipProjection)));
    }

    var questAddonDependencies = this.CreateQuestAddonHandlerDependencies();

    var journalHandler = new JournalHandler(questAddonDependencies);
    var journalDetailHandler = new JournalDetailHandler(questAddonDependencies);

    this.registeredAddonHandlers.Add(
        (AddonName: "Journal",
            Handler: journalHandler));
    this.registeredAddonHandlers.Add(
        (AddonName: "Journal",
            Handler: journalDetailHandler));
    this.registeredAddonHandlers.Add(
        (AddonName: "JournalDetail",
            Handler: journalDetailHandler));

    if (this.configuration.TranslateJournalAccept)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "JournalAccept",
              Handler: new JournalAcceptHandler(questAddonDependencies)));
    }

    if (this.configuration.TranslateJournalResult)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "JournalResult",
              Handler: new JournalResultHandler(questAddonDependencies)));
    }

    if (this.configuration.TranslateReplayList)
    {
      this.registeredAddonHandlers.Add(
          (ReplayWindowHandler.ListAddon,
              new ReplayWindowHandler(
                  ReplayWindowHandler.ListAddon,
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService,
                  this.FindScopedQuestPlateAsync)));
    }

    if (this.configuration.TranslateReplayDetail)
    {
      this.registeredAddonHandlers.Add(
          (ReplayWindowHandler.DetailAddon,
              new ReplayWindowHandler(
                  ReplayWindowHandler.DetailAddon,
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService,
                  this.FindScopedQuestPlateAsync)));
    }

    if (this.configuration.TranslateRecommendList)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "RecommendList",
              Handler: new RecommendListHandler(questAddonDependencies)));
    }

    if (this.configuration.TranslateAreaMap)
    {
      // MapSurfaceStringArrayHandler owns map-domain labels; the legacy
      // AreaMapHandler rescans the same dense text-node tree on every PreDraw.
      this.registeredAddonHandlers.Add(
          (AddonName: MapSurfaceStringArrayHandler.AreaMapAddonName,
              Handler: new MapSurfaceStringArrayHandler(
                  MapSurfaceStringArrayHandler.AreaMapAddonName,
                  questAddonDependencies)));
      this.registeredAddonHandlers.Add(
          (AddonName: MapSurfaceStringArrayHandler.MiniMapAddonName,
              Handler: new MapSurfaceStringArrayHandler(
                  MapSurfaceStringArrayHandler.MiniMapAddonName,
                  questAddonDependencies)));
    }

    if (this.configuration.TranslateAethernetWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: MapSurfaceStringArrayHandler.TeleportTownAddonName,
              Handler: new MapSurfaceStringArrayHandler(
                  MapSurfaceStringArrayHandler.TeleportTownAddonName,
                  questAddonDependencies)));
    }

    if (this.configuration.TranslateTeleportWindow)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: MapSurfaceStringArrayHandler.TeleportAddonName,
              Handler: new MapSurfaceStringArrayHandler(
                  MapSurfaceStringArrayHandler.TeleportAddonName,
                  questAddonDependencies)));
    }

    if (this.configuration.TranslateToDoList)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_ToDoList",
              Handler: new ToDoListHandler(questAddonDependencies)));
      this.registeredAddonHandlers.Add(
          (AddonName: "_ToDoList",
              Handler: new ToDoListDutyAndFateHandler(
                  this.configuration,
                  this.hoverTooltipManager,
                  TranslationService,
                  this.DisableTranslationAccordingToState)));
    }

    if (this.configuration.TranslateToDo)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "ToDo",
              Handler: new ToDoHandler(
                  this.configuration,
                  TranslationService,
                  this.FindToDoTextAsync,
                  this.PersistToDoTextAsync,
                  this.hoverTooltipManager)));
    }

    if (this.configuration.TranslateScenarioTree)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "ScenarioTree",
              Handler: new ScenarioTreeHandler(questAddonDependencies)));
    }

    if (!NativeUI.AddonHandlers.Toasts.ToastGuiSupportedToastPolicy.UseSupportedNormalToastRuntime(
            this.configuration) &&
        this.configuration.TranslateToast &&
        this.configuration.TranslateWideTextToast)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_WideText",
              Handler: new WideTextToastHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnToastMessage,
                  toastMessage => this.InsertToastMessageData(toastMessage),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.toastOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(this.toastOverlay, clearText: true),
                  this.SyncWideTextToastOverlayBounds,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont),
                  static () => ToastMessageCacheManager.IsPreloaded)));
    }

    if (!NativeUI.AddonHandlers.Toasts.ToastGuiSupportedToastPolicy.UseSupportedErrorToastRuntime(
            this.configuration) &&
        this.configuration.TranslateToast &&
        this.configuration.TranslateErrorToast)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_TextError",
              Handler: new ErrorToastHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnToastMessage,
                  toastMessage => this.InsertToastMessageData(toastMessage),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.errorToastOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.errorToastOverlay,
                      clearText: true),
                  this.SyncErrorToastOverlayBounds,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont),
                  static () => ToastMessageCacheManager.IsPreloaded)));
    }

    if (!NativeUI.AddonHandlers.Toasts.ToastGuiSupportedToastPolicy.UseSupportedNormalToastRuntime(
            this.configuration) &&
        this.configuration.TranslateToast &&
        this.configuration.TranslateAreaToast)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_AreaText",
              Handler: new AreaToastHandler(
                  this.configuration,
                  TranslationService,
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.areaToastOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.areaToastOverlay,
                      clearText: true),
                  this.SyncAreaToastOverlayBounds,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    if (!NativeUI.AddonHandlers.Toasts.ToastGuiSupportedToastPolicy.UseSupportedNormalToastRuntime(
            this.configuration) &&
        this.configuration.TranslateToast &&
        this.configuration.TranslateClassChangeToast)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_TextClassChange",
              Handler: new ClassChangeToastHandler(
                  this.configuration,
                  TranslationService,
                  this.FindAndReturnToastMessage,
                  toastMessage => this.InsertToastMessageData(toastMessage),
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.classChangeToastOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.classChangeToastOverlay,
                      clearText: true),
                  this.SyncClassChangeToastOverlayBounds,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont),
                  static () => ToastMessageCacheManager.IsPreloaded)));
    }

    if (this.configuration.TranslateTextGimmickHint)
    {
      this.registeredAddonHandlers.Add(
          (AddonName: "_TextGimmickHint",
              Handler: new TextGimmickHintHandler(
                  this.configuration,
                  TranslationService,
                  this.FindGimmickHintAsync,
                  this.PersistGimmickHintAsync,
                  (translatedName, translatedText, originalName) =>
                      this.UpdateOverlayContent(
                          this.textGimmickHintOverlay,
                          translatedName,
                          translatedText,
                          originalName),
                  () => this.ClearOverlay(
                      this.textGimmickHintOverlay,
                      clearText: true),
                  this.SyncTextGimmickHintToastOverlayBounds,
                  text => this.RemoveDiacritics(
                      text,
                      this.SpecialCharsSupportedByGameFont))));
    }

    AddonHandlerRegistrar.RegisterMany(
        this.registeredAddonHandlers,
        AddonLifecycle);

    /*"PreSetup","PostSetup", "PreUpdate", "PostUpdate", "PreDraw", "PostDraw", "PreFinalize", "PreReceiveEvent", "PostReceiveEvent", "PreRequestedUpdate", "PostRequestedUpdate", "PreRefresh", "PostRefresh" */

    // tracking addon lifecycle for debug
    AddonEvent[] lifecycleLogEventsWithoutUpdatesAndDraws =
    [
      AddonEvent.PreSetup,
      AddonEvent.PreFinalize,
      AddonEvent.PreRequestedUpdate,
      AddonEvent.PreRefresh,
      AddonEvent.PreReceiveEvent,
      AddonEvent.PreOpen,
      AddonEvent.PreClose,
      AddonEvent.PreShow,
      AddonEvent.PreHide,
      AddonEvent.PreMove,
      AddonEvent.PreMouseOver,
      AddonEvent.PreMouseOut,
      AddonEvent.PreFocus,
      AddonEvent.PostSetup,
      AddonEvent.PostRequestedUpdate,
      AddonEvent.PostRefresh,
      AddonEvent.PostReceiveEvent,
      AddonEvent.PostOpen,
      AddonEvent.PostClose,
      AddonEvent.PostShow,
      AddonEvent.PostHide,
      AddonEvent.PostMove,
      AddonEvent.PostMouseOver,
      AddonEvent.PostMouseOut,
      AddonEvent.PostFocus,
    ];

    AddonEvent[] lifecycleLogEventsWithoutUpdates =
    [
      AddonEvent.PreSetup,
      AddonEvent.PreDraw,
      AddonEvent.PreFinalize,
      AddonEvent.PreRequestedUpdate,
      AddonEvent.PreRefresh,
      AddonEvent.PreReceiveEvent,
      AddonEvent.PreOpen,
      AddonEvent.PreClose,
      AddonEvent.PreShow,
      AddonEvent.PreHide,
      AddonEvent.PreMove,
      AddonEvent.PreMouseOver,
      AddonEvent.PreMouseOut,
      AddonEvent.PreFocus,
      AddonEvent.PostSetup,
      AddonEvent.PostDraw,
      AddonEvent.PostRequestedUpdate,
      AddonEvent.PostRefresh,
      AddonEvent.PostReceiveEvent,
      AddonEvent.PostOpen,
      AddonEvent.PostClose,
      AddonEvent.PostShow,
      AddonEvent.PostHide,
      AddonEvent.PostMove,
      AddonEvent.PostMouseOver,
      AddonEvent.PostMouseOut,
      AddonEvent.PostFocus,
    ];

    // AddonLifecycleExtensions.LogAddon(
    //     AddonLifecycle,
    //     "Talk",
    //     lifecycleLogEventsWithoutUpdatesAndDraws);
      // AddonLifecycleExtensions.LogAddon(
      //   AddonLifecycle,
      //   "_BattleTalk",
      //   lifecycleLogEventsWithoutUpdatesAndDraws);

  }

  /// <summary>
  ///     Projects resolver output onto the smaller per-request dialogue hint
  ///     contract without retaining live actor snapshots in translation state.
  /// </summary>
  /// <param name="metadata">The resolved quest and live interlocutor metadata.</param>
  /// <returns>The hints applicable to the current dialogue translation request.</returns>
  private static DialogueInterlocutorHints CreateDialogueInterlocutorHints(
      DialogueInterlocutorMetadata? metadata)
  {
    return metadata == null
        ? default
        : new DialogueInterlocutorHints(
            metadata.SpeakerRoleHint,
            metadata.SpeakerGenderHint,
            metadata.AddresseeHint,
            metadata.AddresseeRoleHint,
            metadata.AddresseeGenderHint,
            metadata.Provenance,
            metadata.ConfidenceTier);
  }

  /// <summary>
  ///     Resolves current dialogue hints through the owned handler operation
  ///     instead of the native callback that queued it.
  /// </summary>
  /// <param name="originalName">The visible dialogue speaker name.</param>
  /// <param name="originalText">The visible dialogue source text.</param>
  /// <param name="sourceLanguage">The captured source-language contract.</param>
  /// <param name="cancellationToken">The handler-owned cancellation token.</param>
  /// <returns>The resolved hints for the current dialogue request.</returns>
  private async Task<DialogueInterlocutorHints> ResolveDialogueInterlocutorHintsAsync(
      string originalName,
      string originalText,
      SourceClientLanguage sourceLanguage,
      CancellationToken cancellationToken)
  {
    var resolver = new DialogueInterlocutorMetadataResolver(this);
    var metadata = await resolver.ResolveAsync(
        new DialogueInterlocutorMetadataRequest(
            originalText,
            originalName,
            sourceLanguage.PersistenceCode,
            GetGameVersion() ?? string.Empty,
            AcceptedQuestDialogueMetadataDerivationVersion),
        cancellationToken).ConfigureAwait(false);
    return CreateDialogueInterlocutorHints(metadata);
  }
}


