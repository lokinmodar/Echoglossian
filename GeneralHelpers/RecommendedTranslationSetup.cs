// <copyright file="RecommendedTranslationSetup.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian;

/// <summary>Applies the recommended modes for the configured target language.</summary>
internal static class RecommendedTranslationSetup
{
  /// <summary>Enables the supported surfaces and selects their recommended presentation.</summary>
  /// <param name="config">The configuration being prepared for activation.</param>
  /// <returns>Whether any surface setting changed.</returns>
  internal static bool Apply(Config config)
  {
    var overlayOnly = LanguagePresentationPolicy.RequiresOverlayOnly(config.Lang);
    var mode = TranslationDisplayModeHelper.GetEffectiveDisplayMode(
        JournalTranslationDisplayMode.NativeUiTranslation,
        overlayOnly);
    var changed = config.SetGameMainMenuTranslationSettings(true, mode);

    // Dialogue and selection dialogs.
    changed |= Enable(ref config.TranslateTalk, ref config.TalkTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateBattleTalk, ref config.BattleTalkTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateTalkSubtitle, ref config.TalkSubtitleTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateMiniTalk, ref config.MiniTalkTranslationDisplayMode, mode);
    changed |= Enable(
        ref config.TranslateCutSceneSelectString,
        ref config.CutSceneSelectStringTranslationDisplayMode,
        mode);
    changed |= Enable(ref config.TranslateYesNoScreen, ref config.SelectYesNoTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateSelectOk, ref config.SelectOkTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateSelectString, ref config.SelectStringTranslationDisplayMode, mode);
    changed |= Enable(
        ref config.TranslateSelectIconString,
        ref config.SelectIconStringTranslationDisplayMode,
        mode);

    // Quest and map surfaces.
    changed |= Enable(ref config.TranslateJournal, ref config.JournalTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateJournalDetail, ref config.JournalDetailTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateJournalAccept, ref config.JournalAcceptTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateJournalResult, ref config.JournalResultTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateToDoList, ref config.ToDoListTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateToDo, ref config.ToDoTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateScenarioTree, ref config.ScenarioTreeTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateReplayList, ref config.ReplayListTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateReplayDetail, ref config.ReplayDetailTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateRecommendList, ref config.RecommendListTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateAreaMap, ref config.AreaMapTranslationDisplayMode, mode);
    changed |= Enable(
        ref config.TranslateAethernetWindow,
        ref config.AethernetWindowTranslationDisplayMode,
        mode);
    changed |= Enable(ref config.TranslateTeleportWindow, ref config.TeleportWindowTranslationDisplayMode, mode);

    // Game windows and nameplates.
    changed |= Enable(
        ref config.TranslateCharacterWindow,
        ref config.CharacterWindowTranslationDisplayMode,
        mode);
    changed |= Enable(
        ref config.TranslateActionMenuWindow,
        ref config.ActionMenuWindowTranslationDisplayMode,
        mode);
    changed |= Enable(ref config.TranslateContextMenu, ref config.ContextMenuTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateHudWindow, ref config.HudWindowTranslationDisplayMode, mode);
    changed |= Enable(
        ref config.TranslateOperationGuideWindow,
        ref config.OperationGuideTranslationDisplayMode,
        mode);
    changed |= Enable(ref config.TranslateNamePlates, ref config.NamePlateTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateTooltipAddon, ref config.TooltipAddonTranslationDisplayMode, mode);

    // Toasts.
    changed |= Enable(ref config.TranslateWideTextToast, ref config.WideTextToastTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateErrorToast, ref config.ErrorToastTranslationDisplayMode, mode);
    changed |= Enable(ref config.TranslateAreaToast, ref config.AreaToastTranslationDisplayMode, mode);
    changed |= Enable(
        ref config.TranslateClassChangeToast,
        ref config.ClassChangeToastTranslationDisplayMode,
        mode);
    changed |= Enable(
        ref config.TranslateTextGimmickHint,
        ref config.TextGimmickHintTranslationDisplayMode,
        mode);
    changed |= Enable(ref config.TranslateQuestToast, ref config.QuestToastTranslationDisplayMode, mode);

    changed |= Enable(
        ref config.TranslateTooltips,
        ref config.TooltipTranslationDisplayMode,
        JournalTranslationDisplayMode.TooltipTranslation);

    changed |= SetMode(ref config.TopToastTranslationDisplayMode, mode);
    changed |= SetMode(ref config.BottomToastTranslationDisplayMode, mode);
    changed |= SetMode(ref config.QuestToastLeftTranslationDisplayMode, mode);
    changed |= SetMode(ref config.QuestToastCentreTranslationDisplayMode, mode);
    changed |= SetMode(ref config.QuestToastRightTranslationDisplayMode, mode);

    changed |= !config.TranslateToast ||
               !config.TranslateTalkNpcNames ||
               !config.TranslateBattleTalkNpcNames;
    config.TranslateToast = true;
    config.TranslateTalkNpcNames = true;
    config.TranslateBattleTalkNpcNames = true;
    return changed;
  }

  /// <summary>Enables one surface and assigns its display mode.</summary>
  /// <param name="enabled">The surface toggle.</param>
  /// <param name="mode">The surface's saved mode.</param>
  /// <param name="recommended">The recommended mode for that surface.</param>
  /// <returns>Whether either setting changed.</returns>
  private static bool Enable(
      ref bool enabled,
      ref JournalTranslationDisplayMode mode,
      JournalTranslationDisplayMode recommended)
  {
    var changed = SetMode(ref mode, recommended) || !enabled;
    enabled = true;
    return changed;
  }

  /// <summary>Assigns a display mode and reports whether it changed.</summary>
  /// <param name="mode">The saved mode.</param>
  /// <param name="recommended">The recommended mode.</param>
  /// <returns>Whether the saved mode changed.</returns>
  private static bool SetMode(ref JournalTranslationDisplayMode mode, JournalTranslationDisplayMode recommended)
  {
    var changed = mode != recommended;
    mode = recommended;
    return changed;
  }
}
