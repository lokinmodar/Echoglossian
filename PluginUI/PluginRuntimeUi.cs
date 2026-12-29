// <copyright file="PluginRuntimeUi.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian;

public partial class Echoglossian
{
  private readonly PluginConfigWindowRenderer configWindowRenderer = new();

  private readonly VisibleStorySurfaceRetranslationDispatcher
      visibleStorySurfaceRetranslationDispatcher = new();

  /// <summary>
  /// Updates the plugin's state on each tick.
  /// </summary>
  private void Tick(IFramework tFramework)
  {
#if DEBUG
    this.TickAddonProbeInfrastructure();
#endif

    if (this.PackageManager is { IsBusy: true } packages &&
        packages.Tick(this.configuration, RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(this.configuration.Lang)))
    {
      SaveConfig(this.configuration);
    }

    this.ApplyPendingRuntimeConfigurationChanges();
    this.TickNativeFonts();

    if (!this.configuration.Translate)
    {
      return;
    }

    this.TickAcceptedQuestPrefetch();
    this.TickActionDetailPrefetch();
    this.TickTraitDetailPrefetch();
    this.TickReferenceTextPrefetch();
    this.TickItemDetailPrefetch();
    this.TickNamePlatePrefetch();

    switch (NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.TalkTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.BattleTalkTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            this.configuration.OverlayOnlyLanguage ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.MiniTalkTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.CutSceneSelectStringTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.WideTextToastTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.ErrorToastTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.AreaToastTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.ClassChangeToastTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.QuestToastTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage) ||
            NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
                this.configuration.NamePlateTranslationDisplayMode,
                this.configuration.OverlayOnlyLanguage))
    {
      case true when !this.FontLoaded || this.FontLoadFailed:
        return;
      case true:
        return;
    }
  }

  /// <summary>
  ///     Builds the UI for the plugin.
  /// </summary>
  private void BuildUi()
  {
    this.rtlTexturePresentationService.BeginDrawFrame();
    PluginUI.Tabs.LocalizationPackageSettings.DrawVersionMismatch(this.PackageManager);

    if (this.config)
    {
      this.EchoglossianConfigUi();
    }

    this.DrawTranslationToggleHud();

    if (AssetsManager.RequiresDownloadedAssets(SelectedLanguage) &&
        !AssetsManager.PluginAssetsDownloaded)
    {
      this.ResetStructuredTooltipUiRuntime();
      return;
    }

    if (this.configuration.FontChangeTime > 0)
    {
      if (DateTime.Now.Ticks - 10000000 >
          this.configuration.FontChangeTime)
      {
        this.configuration.FontChangeTime = 0;
        this.FontLoadFailed = false;
      }
    }

    this.UpdateStructuredTooltipUiRuntime();

    if (!this.configuration.Translate)
    {
      return;
    }

    foreach (var overlayRegistration in this.registeredOverlays)
    {
      if (overlayRegistration.IsEnabled is not null &&
          !overlayRegistration.IsEnabled())
      {
        continue;
      }

      if (!overlayRegistration.Overlay.TryReadDisplay(out var shouldDisplay))
      {
        continue;
      }

      if (overlayRegistration.ShouldSynchronizeBeforeDraw(shouldDisplay))
      {
        if (!overlayRegistration.SyncBeforeDraw!() ||
            !overlayRegistration.Overlay.TryReadDisplay(out shouldDisplay))
        {
          continue;
        }
      }

      if (!shouldDisplay)
      {
        continue;
      }

      // Title is now resolved inside DrawTranslationWindow, so no need to pass customTitle
      this.DrawTranslationWindow(
          overlayRegistration.Overlay,
          overlayRegistration.Config,
          overlayRegistration.CustomTitleGetter?.Invoke());
    }

    this.DrawMiniTalkBubbleOverlays();
    this.DrawStructuredTooltipOverlays();
    var shouldDrawHoverTooltips = this.ShouldDrawHoverTooltips;

    if (shouldDrawHoverTooltips)
    {
      this.hoverTooltipManager.Draw();
    }
    else
    {
      this.hoverTooltipManager.Clear();
    }
  }

  /// <summary>
  /// Draws the database editor window.
  /// </summary>
  private void DrawDbEditorWindow()
  {
    this.dbEditorWindow?.Draw();
  }

  /// <summary>
  /// Draws the translator debugger and metrics window.
  /// </summary>
  private void DrawTranslatorMetricsWindow()
  {
    this.translatorMetricsWindow?.Draw();
  }

  /// <summary>
  ///     Retranslates the currently visible story-facing text using the active
  ///     engine and persists the refreshed result when a registered handler can
  ///     resolve a live source payload.
  /// </summary>
  /// <returns>
  ///     A result describing whether a visible story-facing surface was
  ///     available and whether the explicit retranslation succeeded.
  /// </returns>
  private async Task<NativeUI.AddonHandlers.Talk.VisibleDialogueRetranslationResult>
      RetranslateVisibleDialogueAndPersistAsync()
  {
    IReadOnlyList<(string AddonName, IAddonTranslationHandler Handler)> handlers =
        this.registeredAddonHandlers ?? [];
    var result = await this.visibleStorySurfaceRetranslationDispatcher
        .DispatchAsync(handlers)
        .ConfigureAwait(false);

    if (result.IsApplicable && result.Surface != null)
    {
      VisibleStorySurfaceDiagnosticsStore.SetRetranslationOutcome(
          result.Surface.Value,
          result.Success,
          result.Message,
          DateTime.UtcNow);
    }

    return result;
  }

  /// <summary>
  /// Opens the DB editor and preselects a requested table.
  /// </summary>
  /// <param name="tableName">The requested DB manager table name.</param>
  private void OpenDbEditorForTable(string tableName)
  {
    if (this.dbEditorWindow == null)
    {
      return;
    }

    this.dbEditorWindow.OpenAndSelectTable(tableName);
  }

  /// <summary>
  /// Open the Echoglossian DB Editor window when the command is executed.
  /// </summary>
  /// <param name="command">Command name.</param>
  /// <param name="args">Command arguments.</param>
  private void OnEgloDbEditorCommand(string command, string args)
  {
    this.dbEditorWindow?.IsOpen = true;
  }

  /// <summary>
  /// Opens the translator debugger and metrics window when the command is executed.
  /// </summary>
  /// <param name="command">Command name.</param>
  /// <param name="args">Command arguments.</param>
  private void OnEgloTranslatorDebuggerCommand(string command, string args)
  {
    if (this.translatorMetricsWindow is not null)
    {
      this.translatorMetricsWindow.IsOpen = true;
    }
  }

  /// <summary>
  /// Sets the configuration flag to true when the config window is opened.
  /// </summary>
  private void ConfigWindow()
  {
    this.config = true;
  }

  /// <summary>
  /// Sets the configuration flag to true when the command is executed.
  /// </summary>
  /// <param name="command">The command that triggered the execution.</param>
  /// <param name="arguments">Arguments associated with the command.</param>
  private void Command(string command, string arguments)
  {
    var parsedCommand = TranslationToggleCommandParser.Parse(arguments);
    switch (parsedCommand)
    {
      case TranslationToggleCommand.OpenConfiguration:
        this.config = true;
        return;
      case TranslationToggleCommand.Enable:
        _ = this.HandleTranslationActivationCommandAsync(
            TranslationActivationRequest.Enable);
        return;
      case TranslationToggleCommand.Disable:
        _ = this.HandleTranslationActivationCommandAsync(
            TranslationActivationRequest.Disable);
        return;
      case TranslationToggleCommand.Toggle:
        _ = this.HandleTranslationActivationCommandAsync(
            TranslationActivationRequest.Toggle);
        return;
      default:
        ChatGuiInterface.Print(Resources.TranslationCommandUsage);
        return;
    }
  }

  /// <summary>
  /// Executes one translation activation command and prints localized feedback.
  /// </summary>
  /// <param name="request">The requested activation change.</param>
  /// <returns>A task that completes after command feedback is printed.</returns>
  private async Task HandleTranslationActivationCommandAsync(
      TranslationActivationRequest request)
  {
    var outcome = await this.translationActivationCoordinator.RequestAsync(request)
        .ConfigureAwait(false);
    await FrameworkInterface.RunOnFrameworkThread(
        () => ChatGuiInterface.Print(
            GetTranslationActivationCommandFeedback(outcome))).ConfigureAwait(false);
  }

  /// <summary>
  /// Resolves localized command feedback for a completed activation request.
  /// </summary>
  /// <param name="outcome">The completed activation outcome.</param>
  /// <returns>The localized feedback text.</returns>
  private static string GetTranslationActivationCommandFeedback(
      TranslationActivationOutcome outcome)
  {
    return outcome.Status switch
    {
      TranslationActivationResult.Enabled => Resources.TranslationCommandEnabled,
      TranslationActivationResult.Disabled => Resources.TranslationCommandDisabled,
      TranslationActivationResult.AlreadyEnabled =>
          Resources.TranslationCommandAlreadyEnabled,
      TranslationActivationResult.AlreadyDisabled =>
          Resources.TranslationCommandAlreadyDisabled,
      TranslationActivationResult.TransitionInProgress =>
          Resources.TranslationCommandTransitionInProgress,
      TranslationActivationResult.Blocked => outcome.BlockReason switch
      {
        TranslationActivationGuard.BlockReason.UnsupportedLanguage =>
            Resources.TranslationCommandBlockedUnsupportedLanguage,
        TranslationActivationGuard.BlockReason.MissingRequiredAssets =>
            Resources.TranslationCommandBlockedMissingAssets,
        _ => Resources.TranslationCommandBlockedEngineConfiguration,
      },
      _ => Resources.TranslationCommandFailed,
    };
  }
}
