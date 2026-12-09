// <copyright file="NativeFontRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Tabs;

namespace Echoglossian;

/// <summary>Applies the active language's native font profile on the game framework thread.</summary>
public partial class Echoglossian
{
  private static readonly FontType[] NativeTextFontFamilies =
  [
    FontType.Axis,
    FontType.Jupiter,
    FontType.JupiterLarge,
    FontType.MiedingerMed,
    FontType.TrumpGothic,
  ];

  private NativeFontSelection[] nativeFontProfile = [];
  private NativeFontReplacement? nativeFontReplacement;
  private bool nativeFontAttempted;

#if DEBUG
  private bool debugAxisReplacement;
#endif

  /// <summary>Returns the selected language's native font requests when translation writes native text.</summary>
  /// <param name="config">The current plugin configuration.</param>
  /// <param name="glyphFallbackPath">The bundled font configured for automatic glyph fallback.</param>
  /// <param name="glyphFallbackCharacters">The language repertoire for automatic glyph fallback.</param>
  /// <returns>The valid active profile, in family order.</returns>
  internal static NativeFontSelection[] GetActiveNativeFontProfile(
      Config config,
      string? glyphFallbackPath = null,
      string? glyphFallbackCharacters = null)
  {
    if (!config.Translate ||
        LanguagePresentationPolicy.RequiresOverlayOnly(config.Lang) ||
        !UsesNativeTranslation(config))
    {
      return [];
    }

    var profile = new Dictionary<FontType, NativeFontSelection>();
    if (config.UseCustomFonts)
    {
      foreach (var selection in config.NativeFontSelections ?? [])
      {
        if (selection != null && selection.LanguageId == config.Lang &&
            Enum.IsDefined(selection.Family) &&
            (selection.SystemFace is { } face
                ? !string.IsNullOrWhiteSpace(face.FamilyName) && !string.IsNullOrWhiteSpace(face.FaceName)
                : NativeFontSelection.IsFontPath(selection.FilePath)))
        {
          profile[selection.Family] = selection;
        }
      }
    }

    if (NativeFontSelection.IsFontPath(glyphFallbackPath) && !string.IsNullOrEmpty(glyphFallbackCharacters))
    {
      foreach (var family in NativeTextFontFamilies)
      {
        profile.TryAdd(
            family,
            new NativeFontSelection(config.Lang, family, null, glyphFallbackPath)
            {
              GameGlyphFallbackCharacters = glyphFallbackCharacters,
            });
      }
    }

    return profile.Values.OrderBy(selection => selection.Family).ToArray();
  }

  /// <summary>Checks the configured translation surfaces for native or swap presentation.</summary>
  /// <param name="config">The already eligible language profile.</param>
  /// <returns>Whether an enabled surface writes translated text into the game UI.</returns>
  private static bool UsesNativeTranslation(Config config)
  {
    return Native(config.TranslateTalk, config.TalkTranslationDisplayMode) ||
        Native(config.TranslateBattleTalk, config.BattleTalkTranslationDisplayMode) ||
        Native(config.TranslateTalkSubtitle, config.TalkSubtitleTranslationDisplayMode) ||
        Native(config.TranslateMiniTalk, config.MiniTalkTranslationDisplayMode) ||
        Native(config.TranslateJournal, config.JournalTranslationDisplayMode) ||
        Native(config.TranslateJournalDetail, config.JournalDetailTranslationDisplayMode) ||
        Native(config.TranslateJournalAccept, config.JournalAcceptTranslationDisplayMode) ||
        Native(config.TranslateJournalResult, config.JournalResultTranslationDisplayMode) ||
        Native(config.TranslateScenarioTree, config.ScenarioTreeTranslationDisplayMode) ||
        Native(config.TranslateToDoList, config.ToDoListTranslationDisplayMode) ||
        Native(config.TranslateToDo, config.ToDoTranslationDisplayMode) ||
        Native(config.TranslateRecommendList, config.RecommendListTranslationDisplayMode) ||
        Native(config.TranslateCharacterWindow, config.CharacterWindowTranslationDisplayMode) ||
        Native(config.TranslateMainCommandWindow, config.MainCommandWindowTranslationDisplayMode) ||
        Native(config.TranslateActionMenuWindow, config.ActionMenuWindowTranslationDisplayMode) ||
        Native(config.TranslateContextMenu, config.ContextMenuTranslationDisplayMode) ||
        Native(config.TranslateAddonContextMenuTitle, config.AddonContextMenuTitleTranslationDisplayMode) ||
        Native(config.TranslateHudWindow, config.HudWindowTranslationDisplayMode) ||
        Native(config.TranslateOperationGuideWindow, config.OperationGuideTranslationDisplayMode) ||
        Native(config.TranslateCutSceneSelectString, config.CutSceneSelectStringTranslationDisplayMode) ||
        Native(config.TranslateSelectString, config.SelectStringTranslationDisplayMode) ||
        Native(config.TranslateSelectIconString, config.SelectIconStringTranslationDisplayMode) ||
        Native(config.TranslateSelectOk, config.SelectOkTranslationDisplayMode) ||
        Native(config.TranslateYesNoScreen, config.SelectYesNoTranslationDisplayMode) ||
        Native(config.TranslateAreaMap, config.AreaMapTranslationDisplayMode) ||
        Native(config.TranslateAethernetWindow, config.AethernetWindowTranslationDisplayMode) ||
        Native(config.TranslateTeleportWindow, config.TeleportWindowTranslationDisplayMode) ||
        Native(config.TranslateTooltipAddon, config.TooltipAddonTranslationDisplayMode) ||
        Native(config.TranslateNamePlates, config.NamePlateTranslationDisplayMode) ||
        Native(config.TranslateWideTextToast, config.WideTextToastTranslationDisplayMode) ||
        Native(config.TranslateErrorToast, config.ErrorToastTranslationDisplayMode) ||
        Native(config.TranslateAreaToast, config.AreaToastTranslationDisplayMode) ||
        Native(config.TranslateClassChangeToast, config.ClassChangeToastTranslationDisplayMode) ||
        Native(config.TranslateQuestToast, config.QuestToastTranslationDisplayMode) ||
        Native(config.TranslateTextGimmickHint, config.TextGimmickHintTranslationDisplayMode) ||
        (config.TranslateToast && !config.UseImGuiForToasts);

    static bool Native(bool enabled, JournalTranslationDisplayMode mode)
    {
      return enabled && TranslationDisplayModeHelper.WritesNativeTranslation(mode);
    }
  }

  /// <summary>Replaces the requested profile only after an effective configuration change.</summary>
  private void RefreshNativeFontProfile()
  {
#if DEBUG
    if (this.debugAxisReplacement && this.configuration.UseCustomFonts)
    {
      this.debugAxisReplacement = false;
      this.StopNativeFontSession();
    }
#endif
    var fallbackPath = this.languagesDictionary.TryGetValue(this.configuration.Lang, out var language) &&
        language.NativeGlyphFallbackFontName is { } fileName
        ? UiFontFileNames.ResolvePath(PluginInterface.AssemblyLocation.DirectoryName!, fileName)
        : null;
    var next = GetActiveNativeFontProfile(this.configuration, fallbackPath, language?.NativeGlyphFallbackCharacters);
    if (next.SequenceEqual(this.nativeFontProfile))
    {
      return;
    }

#if DEBUG
    this.debugAxisReplacement = false;
#endif
    this.StopNativeFontSession();
    this.nativeFontProfile = next;
    this.nativeFontAttempted = false;
  }

  /// <summary>Applies a pending profile after login, and retires it after the game rebuilds its fonts.</summary>
  private void TickNativeFonts()
  {
#if DEBUG
    if (this.debugAxisReplacement)
    {
      if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess() ||
          this.nativeFontReplacement?.IsInvalidated == true ||
          LanguagePresentationPolicy.RequiresOverlayOnly(this.configuration.Lang))
      {
        this.debugAxisReplacement = false;
        this.StopNativeFontSession();
      }

      return;
    }
#endif
    if (this.nativeFontProfile.Length == 0)
    {
      return;
    }

    if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess() || !this.configuration.Translate)
    {
      this.StopNativeFontSession();
      this.nativeFontAttempted = false;
      return;
    }

    if (this.nativeFontReplacement?.IsInvalidated == true)
    {
      this.StopNativeFontSession();
      this.nativeFontAttempted = false;
      return;
    }

    if (this.nativeFontAttempted)
    {
      return;
    }

    this.nativeFontAttempted = true;
    this.TryStartNativeFontSession(this.nativeFontProfile);
  }

  /// <summary>Starts a replacement generation while allowing translation to continue on native fonts if it fails.</summary>
  /// <param name="profile">The configured native font replacements.</param>
  /// <returns>Whether at least one family became active.</returns>
  private bool TryStartNativeFontSession(IReadOnlyList<NativeFontSelection> profile)
  {
    try
    {
      this.nativeFontReplacement = new NativeFontReplacement(
          profile,
          NativeFontInterop,
          TextureProvider,
          GetBundledNativeFontPath(),
          family => ShowNativeFontWarning(
              string.Format(Resources.CustomFontsFailed, NativeFontSettings.FamilyLabel(family))));
      return this.nativeFontReplacement.IsActive;
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning("NativeFontReplacement", $"Custom fonts failed to start: {exception.Message}");
      ShowNativeFontWarning(Resources.CustomFontsUnavailable);
      return false;
    }
  }

  /// <summary>Resolves the bundled Noto Sans file for the native font pipeline.</summary>
  /// <returns>The full path to the font file.</returns>
  private static string GetBundledNativeFontPath()
  {
    return UiFontFileNames.ResolvePath(
        PluginInterface.AssemblyLocation.DirectoryName!,
        UiFontFileNames.BaseFontFileName);
  }

  /// <summary>Restores the game fonts and releases the runtime's active replacement.</summary>
  private void StopNativeFontSession()
  {
    var replacement = this.nativeFontReplacement;
    this.nativeFontReplacement = null;
    try
    {
      replacement?.Dispose();
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Error("NativeFontReplacement", $"Game font restoration failed: {exception}");
    }
  }

  /// <summary>Reports a native font application failure through the localized plugin notifications.</summary>
  /// <param name="message">The localized notification content.</param>
  private static void ShowNativeFontWarning(string message)
  {
    NotificationManager.AddNotification(new Notification
    {
      Content = message,
      Type = NotificationType.Warning,
    });
  }
}
