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

  private static readonly TimeSpan NativeFontInitializationRetryDelay = TimeSpan.FromSeconds(30);

  private NativeFontSelection[] nativeFontProfile = [];
  private long? nativeFontInitializationFailedAt;
  private NativeFontReplacement? nativeFontReplacement;
  private PendingNativeFonts? pendingNativeFonts;
  private bool nativeFontAttempted;

#if DEBUG
  private NativeFontSelection[]? debugAxisProfile;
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
          profile[selection.Family] = NativeFontSelection.IsLargeRepertoire(glyphFallbackCharacters)
              ? selection with
              {
                ReplacementCharacters = NativeGlyphFallbackCommonCharacters +
                    NativeGlyphFallbackCommonCharacters.ToUpperInvariant() + glyphFallbackCharacters,
              }
              : selection;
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
        Native(config.TranslateReplayList, config.ReplayListTranslationDisplayMode) ||
        Native(config.TranslateReplayDetail, config.ReplayDetailTranslationDisplayMode) ||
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

  /// <summary>Requests a new profile only after an effective configuration change.</summary>
  private void RefreshNativeFontProfile()
  {
    var fallbackPath = this.languagesDictionary.TryGetValue(this.configuration.Lang, out var language) &&
        language.NativeGlyphFallbackFontName is { } fileName
        ? UiFontFileNames.ResolvePath(PluginInterface.AssemblyLocation.DirectoryName!, fileName)
        : null;
    var next = GetActiveNativeFontProfile(this.configuration, fallbackPath, language?.NativeGlyphFallbackCharacters);
    var changed = !next.SequenceEqual(this.nativeFontProfile);
#if DEBUG
    if (this.debugAxisProfile is [var diagnostic] && (changed || !this.CanRunDebugAxisProfile(diagnostic)))
    {
      this.debugAxisProfile = null;
      changed = true;
      if (diagnostic.HindiTalkProbe)
      {
        this.StopNativeFontSession();
      }
    }
#endif
    if (changed)
    {
      this.nativeFontProfile = next;
      this.CancelNativeFontPreparation();
    }
  }

  /// <summary>Starts and collects asynchronous preparation without blocking the game tick.</summary>
  private void TickNativeFonts()
  {
    var profile = this.nativeFontProfile;
    var canApply = false;
    if (!Volatile.Read(ref this.brokerShutdownStarted) && FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
#if DEBUG
      if (this.debugAxisProfile != null)
      {
        profile = this.debugAxisProfile;
        canApply = this.CanRunDebugAxisProfile(profile[0]);
      }
      else
#endif
      {
        canApply = this.configuration.Translate && profile.Length != 0;
      }
    }

    if (!canApply || this.nativeFontReplacement?.IsCurrent == false)
    {
#if DEBUG
      if (this.debugAxisProfile != null)
      {
        this.debugAxisProfile = null;
        canApply = false;
      }
#endif
      this.StopNativeFontSession();
    }

    if (this.pendingNativeFonts is { } pending)
    {
      if (!pending.Work.IsCompleted)
      {
        return;
      }

      this.pendingNativeFonts = null;
      this.CompleteNativeFontPreparation(pending, canApply);
    }

    if (canApply && this.TryBeginNativeFontPreparation())
    {
      this.StartNativeFontPreparation(profile);
    }
  }

  /// <summary>Admits one preparation for the requested profile after any initialization cooldown.</summary>
  /// <param name="now">An optional monotonic timestamp. Only a failed attempt needs a clock reading.</param>
  /// <returns>Whether this tick should start preparation.</returns>
  internal bool TryBeginNativeFontPreparation(long? now = null)
  {
    if (this.nativeFontAttempted ||
        (this.nativeFontInitializationFailedAt is { } failedAt &&
         Stopwatch.GetElapsedTime(failedAt, now ?? Stopwatch.GetTimestamp()) < NativeFontInitializationRetryDelay))
    {
      return false;
    }

    this.nativeFontAttempted = true;
    return true;
  }

  /// <summary>Captures the requested variant data and starts the background work.</summary>
  /// <param name="profile">The current native font selections.</param>
  private void StartNativeFontPreparation(NativeFontSelection[] profile)
  {
    try
    {
      var captureStart = Stopwatch.GetTimestamp();
      this.nativeFontReplacement ??= new NativeFontReplacement(
          NativeFontInterop,
          TextureProvider,
          family => ShowNativeFontWarning(
              string.Format(Resources.CustomFontsFailed, NativeFontSettings.FamilyLabel(family))));
      this.nativeFontInitializationFailedAt = null;
      var requests = this.nativeFontReplacement.CaptureChanges(profile);
      if (requests.Count == 0)
      {
        this.nativeFontReplacement.ApplyProfile(profile, []);
        return;
      }

      var fallbackPath = this.languagesDictionary.TryGetValue(profile[0].LanguageId, out var language) &&
          language.NativeGlyphFallbackFontName is { } fileName
          ? UiFontFileNames.ResolvePath(PluginInterface.AssemblyLocation.DirectoryName!, fileName)
          : GetBundledNativeFontPath();
      var textures = TextureProvider;
      var cancellation = new CancellationTokenSource();
      var token = cancellation.Token;
      var preparationStart = Stopwatch.GetTimestamp();
      var work = Task.Run(() => NativeFontPreparation.BuildAsync(requests, textures, fallbackPath, token), token);
      this.pendingNativeFonts = new(
          profile, cancellation, work, Stopwatch.GetElapsedTime(captureStart, preparationStart), preparationStart);
    }
    catch (Exception exception)
    {
      var initializationFailed = this.nativeFontReplacement == null;
#if DEBUG
      if (profile is [{ HindiTalkProbe: true }])
      {
        this.debugAxisProfile = null;
        this.StopNativeFontSession();
      }
#endif

      if (initializationFailed)
      {
        this.ReportNativeFontInitializationFailure(exception);
        return;
      }

      ReportNativeFontFailure(exception);
    }
  }

  /// <summary>Publishes the completed profile or releases its resources if it has been superseded.</summary>
  /// <param name="pending">The preparation that the current tick has observed to be complete.</param>
  /// <param name="canApply">Whether the game and settings still allow native fonts.</param>
  private void CompleteNativeFontPreparation(PendingNativeFonts pending, bool canApply)
  {
    using var cancellation = pending.Cancellation;
    try
    {
      // The tick only takes this path once the task has reached a terminal state.
      var results = pending.Work.GetAwaiter().GetResult();
      if (canApply && !cancellation.IsCancellationRequested && this.nativeFontReplacement is { IsCurrent: true } replacement)
      {
        var publishStart = Stopwatch.GetTimestamp();
        replacement.ApplyProfile(pending.Profile, results);
#if DEBUG
        if (pending.Profile is [var diagnostic] && diagnostic.HindiTalkProbe)
        {
          if (replacement.IsInstalled(diagnostic) && this.TryShowHindiTalkProbe())
          {
            PluginRuntimeLog.Information(HindiTalkProbeScope, "Hindi sample applied to the native Talk body.");
          }
          else
          {
            this.debugAxisProfile = null;
            this.StopNativeFontSession();
          }
        }
#endif

        PluginRuntimeLog.Information(
            "NativeFontReplacement",
            $"Font update for {results.Count} families took {pending.CaptureTime.TotalMilliseconds:F1} ms to capture, " +
            $"{Stopwatch.GetElapsedTime(pending.PreparationStart, publishStart).TotalMilliseconds:F1} ms to prepare, " +
            $"and {Stopwatch.GetElapsedTime(publishStart).TotalMilliseconds:F1} ms to apply.");
      }
      else
      {
        foreach (var result in results)
        {
          result.Dispose();
        }
      }
    }
    catch (Exception) when (cancellation.IsCancellationRequested)
    {
    }
    catch (Exception exception)
    {
#if DEBUG
      if (pending.Profile is [{ HindiTalkProbe: true }])
      {
        this.debugAxisProfile = null;
        this.StopNativeFontSession();
      }
#endif

      ReportNativeFontFailure(exception);
    }
  }

  /// <summary>Cancels stale work and lets the next tick admit the latest profile.</summary>
  private void CancelNativeFontPreparation()
  {
    this.pendingNativeFonts?.Cancellation.Cancel();
    this.nativeFontAttempted = false;
  }

  /// <summary>Releases any unfinished worker result after the framework update has been unregistered.</summary>
  /// <returns>A task that completes after canceled work has released its resources.</returns>
  private async Task DrainNativeFontPreparationAsync()
  {
    var pending = this.pendingNativeFonts;
    this.pendingNativeFonts = null;
    if (pending == null)
    {
      return;
    }

    using var cancellation = pending.Cancellation;
    cancellation.Cancel();
    try
    {
      foreach (var result in await pending.Work.ConfigureAwait(false))
      {
        result.Dispose();
      }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning("NativeFontReplacement", $"Font preparation failed during shutdown: {exception.Message}");
    }
  }

  /// <summary>Starts a fresh cooldown and permits another attempt for the same profile.</summary>
  /// <param name="now">The monotonic time at which initialization failed.</param>
  /// <returns>Whether the player should be notified of the first failure.</returns>
  internal bool RecordNativeFontInitializationFailure(long now)
  {
    var firstFailure = this.nativeFontInitializationFailedAt == null;
    this.nativeFontInitializationFailedAt = now;
    this.nativeFontAttempted = false;
    return firstFailure;
  }

  /// <summary>Records a hook initialization failure and notifies the player once until recovery.</summary>
  /// <param name="exception">The failure before font preparation started.</param>
  private void ReportNativeFontInitializationFailure(Exception exception)
  {
    var firstFailure = this.RecordNativeFontInitializationFailure(Stopwatch.GetTimestamp());
    PluginRuntimeLog.Warning("NativeFontReplacement", $"Native font initialization failed: {exception.Message}");
    if (firstFailure)
    {
      ShowNativeFontWarning(Resources.CustomFontsInitializationFailed);
    }
  }

  /// <summary>Reports an unexpected error while preparing or applying the font profile.</summary>
  /// <param name="exception">The preparation or publication failure.</param>
  private static void ReportNativeFontFailure(Exception exception)
  {
    PluginRuntimeLog.Warning("NativeFontReplacement", $"Font profile failed: {exception.Message}");
    ShowNativeFontWarning(Resources.CustomFontsUnavailable);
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
    this.CancelNativeFontPreparation();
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
#if DEBUG
    finally
    {
      this.RestoreHindiTalkProbe();
    }
#endif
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

  /// <summary>An immutable request and the resources needed to cancel or collect its worker.</summary>
  /// <param name="Profile">The requested font profile.</param>
  /// <param name="Cancellation">The worker cancellation source.</param>
  /// <param name="Work">The preparation task.</param>
  /// <param name="CaptureTime">Time spent reading live font data.</param>
  /// <param name="PreparationStart">Timestamp when work was scheduled.</param>
  private sealed record PendingNativeFonts(
      NativeFontSelection[] Profile,
      CancellationTokenSource Cancellation,
      Task<List<NativeFontPreparation>> Work,
      TimeSpan CaptureTime,
      long PreparationStart);
}
