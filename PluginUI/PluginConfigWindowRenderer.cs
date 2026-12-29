// <copyright file="PluginConfigWindowRenderer.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Components;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.PluginUI.Tabs;

namespace Echoglossian.PluginUI;

/// <summary>
/// Draws the reusable Echoglossian configuration window.
/// </summary>
public sealed class PluginConfigWindowRenderer
{
    private readonly NativeFontSettings nativeFontSettings = new();
    private readonly LocalizationPackageSettings packageSettings = new();
    private bool showAdvancedTranslationSetup;

    /// <summary>
    /// Gets the bounds captured during the most recent successful draw.
    /// </summary>
    internal RectangleF? LastWindowBounds { get; private set; }

    /// <summary>Gets the page to select when capturing this renderer in the previewer.</summary>
    internal (int Tab, int Surface, int Toast, bool Advanced)? CapturePage { get; init; }

    /// <summary>
    /// Draws the configuration window and saves any changes through the active
    /// configuration-save path.
    /// </summary>
    /// <param name="context">The state and runtime dependencies for the window.</param>
    /// <param name="isOpen">The window open state.</param>
    /// <returns><see langword="true" /> when the configuration changed.</returns>
    public bool Draw(PluginConfigWindowContext context, ref bool isOpen)
    {
        var changed = false;
        var languages = context.Languages as Dictionary<int, LanguageInfo> ??
                        new Dictionary<int, LanguageInfo>(context.Languages);
        TargetLanguageRuntimeState.Synchronize(
            context.Configuration,
            languages);
        LanguageDropdownHelper.Initialize(languages);

        ImGui.SetNextWindowSizeConstraints(
            new Vector2(900, 900),
            new Vector2(1920, 1080));
        ImGui.Begin(
            $"{Resources.ConfigWindowTitle} - Plugin Version: {context.PluginVersion}",
            ref isOpen);

        this.DrawTranslationStatusHeader(context);
        ImGui.Spacing();
        using (ImRaii.Group())
        {
            using var tabBar = ImRaii.TabBar(
                "TabBar",
                ImGuiTabBarFlags.NoCloseWithMiddleMouseButton);
            if (tabBar)
            {
                using (var tab = ImRaii.TabItem(Resources.ConfigTab7Name, this.CaptureTabFlags(0)))
                {
                    if (tab)
                    {
                        changed |= this.DrawTranslationSetupTab(context, languages);
                    }
                }

                using (var tab = ImRaii.TabItem(Resources.ConfigTab0Name, this.CaptureTabFlags(1)))
                {
                    if (tab)
                    {
                        changed |= OverlayTab.Draw(
                            context.Configuration,
                            this.CapturePage?.Surface,
                            this.CapturePage?.Toast);
                    }
                }

                using (var tab = ImRaii.TabItem(Resources.ConfigTab8Name, this.CaptureTabFlags(2)))
                {
                    if (tab)
                    {
                        changed |= TroubleshootingTab.Draw(
                            context.Configuration,
                            context.RuntimeActionsAvailable);
                    }
                }

                using (var tab = ImRaii.TabItem(Resources.ConfigTabAbout, this.CaptureTabFlags(3)))
                {
                    if (tab)
                    {
                        changed |= AboutTab.Draw(
                            context.Configuration,
                            context.LogoTextureHandle,
                            context.ImagesAvailable);
                    }
                }
            }
        }

        changed |= this.nativeFontSettings.DrawDialogs();
        this.packageSettings.DrawDialogs();
        PluginConfigWindowFooter.DrawFooter(
            ref isOpen,
            ref changed,
            context.PixTextureHandle,
            context.CryptoTextureHandle,
            context.ImagesAvailable);

        if (context.RuntimeActionsAvailable)
        {
            changed |= PluginAssetRequirementUiHelper.DrawMissingAssetsPopup(
                context.Configuration);
        }

        this.LastWindowBounds = new RectangleF(
            ImGui.GetWindowPos().X,
            ImGui.GetWindowPos().Y,
            ImGui.GetWindowSize().X,
            ImGui.GetWindowSize().Y);

        ImGui.End();

        if (changed)
        {
            Echoglossian.SaveConfig(context.Configuration);
        }

        return changed;
    }

    /// <summary>
    /// Draws the compact translation status line outside the tab content.
    /// </summary>
    /// <param name="context">The configuration-window context.</param>
    private void DrawTranslationStatusHeader(PluginConfigWindowContext context)
    {
        var config = context.Configuration;
        if (context.TranslationActivationCoordinator?.State ==
            TranslationActivationState.Transitioning)
        {
            ImGui.TextColored(
                new Vector4(1f, 0.65f, 0f, 1f),
                Resources.TranslationToggleTransitioningTooltip);
            return;
        }

        var blockReason = TranslationActivationGuard.GetBlockReason(
            config,
            Echoglossian.SelectedLanguage);
        var translationBlockedByMissingAssets =
            blockReason == TranslationActivationGuard.BlockReason
                .MissingRequiredAssets;
        var translationBlockedByEngineConfiguration =
            blockReason == TranslationActivationGuard.BlockReason
                .EngineConfigurationIncomplete;

        if (translationBlockedByMissingAssets)
        {
            ImGui.TextColored(
                new Vector4(255, 165, 0, 255),
                Resources.TranslationBlockedByMissingAssetsStatusText);
            return;
        }

        if (translationBlockedByEngineConfiguration)
        {
            ImGui.TextColored(
                new Vector4(255, 165, 0, 255),
                Resources.TranslationBlockedByEngineConfigurationText);
            return;
        }

        if (config.Translate)
        {
            ImGui.TextColored(
                new Vector4(0, 255, 0, 255),
                Resources.TranslationEnabled);
            return;
        }

        ImGui.TextColored(
            new Vector4(255, 255, 0, 255),
            Resources.TranslationDisabled);
    }

    /// <summary>
    /// Draws the combined language, engine, activation, and general settings
    /// tab.
    /// </summary>
    /// <param name="context">The configuration-window context.</param>
    /// <param name="languages">The mutable language dictionary used by existing tabs.</param>
    /// <returns><see langword="true" /> when the configuration changed.</returns>
    private bool DrawTranslationSetupTab(
        PluginConfigWindowContext context,
        Dictionary<int, LanguageInfo> languages)
    {
        var changed = false;

        using var scrollingChild = ImRaii.Child(
            "TranslationSetupSettings",
            new Vector2(-1, -100),
            false,
            ImGuiWindowFlags.NoBackground);

        if (!scrollingChild)
        {
            return false;
        }

        this.DrawTranslationSetupSectionHeader(
            Resources.LanguageSelectLabelText);
        changed |= this.DrawTranslationLanguageSelectionSection(
            context,
            languages);
        ImGui.Spacing();
        var blockReason = TranslationActivationGuard.GetBlockReason(
            context.Configuration,
            Echoglossian.SelectedLanguage);
        changed |= this.DrawRecommendedTranslationButton(context, blockReason);

        var showAdvanced = this.CapturePage?.Advanced ?? this.showAdvancedTranslationSetup;
        ImGui.SameLine();
        if (ImGui.Button(showAdvanced
            ? Resources.HideAdvancedTranslationSetup
            : Resources.AdvancedTranslationSetup))
        {
            this.showAdvancedTranslationSetup = !showAdvanced;
            showAdvanced = this.CapturePage?.Advanced ?? this.showAdvancedTranslationSetup;
        }

        if (!showAdvanced)
        {
            if (blockReason == TranslationActivationGuard.BlockReason.MissingRequiredAssets)
            {
                changed |= PluginAssetRequirementUiHelper.DrawInlineWarning(
                    context.Configuration,
                    context.RuntimeActionsAvailable);
            }

            return changed;
        }

        this.DrawTranslationSetupSectionBreak();
        changed |= this.nativeFontSettings.Draw(context.Configuration);
        this.DrawTranslationSetupSectionBreak();

        this.DrawTranslationSetupSectionHeader(
            Resources.TranslationEngineChoose);
        changed |= TranslationEnginesTab.Draw(
            context.Configuration,
            context.Configuration.Lang,
            languages,
            context.RebuildTranslationService,
            context.RuntimeActionsAvailable);
        if (context.Configuration.UseCustomLocalizationPackage)
        {
            this.packageSettings.Draw(context);
        }

        this.DrawTranslationSetupSectionBreak();
        this.DrawTranslationSetupSectionHeader(Resources.EnableTranslation);
        changed |= this.DrawTranslationActivationSection(
            context);

        this.DrawTranslationSetupSectionBreak();
        this.DrawTranslationSetupSectionHeader(Resources.ConfigTabGeneralName);
        changed |= GeneralTab.Draw(context.Configuration);

        return changed;
    }

    /// <summary>Returns the tab selection flag for a preview capture.</summary>
    /// <param name="tab">The position of the tab in the tab bar.</param>
    /// <returns>The flag to pass to the tab item.</returns>
    private ImGuiTabItemFlags CaptureTabFlags(int tab)
    {
        return this.CapturePage?.Tab == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
    }

    /// <summary>Draws the one-click setup action using the existing activation guard.</summary>
    /// <param name="context">The configuration-window context.</param>
    /// <param name="blockReason">The current activation prerequisite, if any.</param>
    /// <returns>Whether the hosted configuration changed synchronously.</returns>
    private bool DrawRecommendedTranslationButton(
        PluginConfigWindowContext context,
        TranslationActivationGuard.BlockReason blockReason)
    {
        var coordinator = context.TranslationActivationCoordinator;
        ImGui.BeginDisabled(blockReason != TranslationActivationGuard.BlockReason.None ||
                            coordinator?.State == TranslationActivationState.Transitioning);
        var clicked = ImGui.Button(Resources.EnableRecommendedTranslations);
        ImGui.EndDisabled();

        if (!clicked)
        {
            return false;
        }

        if (coordinator is not null)
        {
            _ = coordinator.RequestAsync(TranslationActivationRequest.EnableRecommended);
            return false;
        }

        var config = context.Configuration;
        var changed = RecommendedTranslationSetup.Apply(config);
        return this.AssignIfChanged(ref config.Translate, true) || changed;
    }

    /// <summary>
    /// Draws the compact heading used to separate setup-tab option groups.
    /// </summary>
    /// <param name="title">The section title to render.</param>
    private void DrawTranslationSetupSectionHeader(string title)
    {
        ImGui.TextDisabled(title);
        ImGui.Separator();
        ImGui.Spacing();
    }

    /// <summary>
    /// Draws spacing between setup-tab option groups.
    /// </summary>
    private void DrawTranslationSetupSectionBreak()
    {
        ImGui.Spacing();
        ImGui.Spacing();
        ImGui.Spacing();
    }

    /// <summary>
    /// Draws language selection and applies its existing runtime side effects.
    /// </summary>
    /// <param name="context">The configuration-window context.</param>
    /// <param name="languages">The available languages.</param>
    /// <returns><see langword="true" /> when the configuration changed.</returns>
    private bool DrawTranslationLanguageSelectionSection(
        PluginConfigWindowContext context,
        Dictionary<int, LanguageInfo> languages)
    {
        var config = context.Configuration;
        var changed = false;

        using (context.PushGeneralFont())
        {
            Echoglossian.LangToRemoveDiacritics =
                Echoglossian.SelectedLanguage
                    .SupportsNativeReplacementDiacriticsFallback;

            if (LanguageDropdownHelper.DrawLanguageDropdown(
                    ref config.Lang,
                    Resources.LanguageSelectLabelText))
            {
                var selectedLanguage = TargetLanguageRuntimeState.Synchronize(
                    config,
                    languages);
                Echoglossian.LangToRemoveDiacritics =
                    selectedLanguage.SupportsNativeReplacementDiacriticsFallback;

                if (TranslationEngineSelectionMigrationHelper
                    .NormalizeAndSyncSelection(
                        config,
                        config.Version,
                        selectedLanguage.SupportedEngines))
                {
                    context.RebuildTranslationService();
                    changed = true;
                }

                changed = true;
                context.ApplyLanguageRuntimeChanges(
                    config,
                    selectedLanguage);
            }
        }

        ImGui.SameLine();
        ImGui.Text(Resources.HoverTooltipIndicator);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(Resources.LanguageSelectionTooltip);
        }

        if (config.UnsupportedLanguage)
        {
            ImGui.Text(Resources.LanguageNotSupportedText);
        }

        if (config.OverlayOnlyLanguage)
        {
            ImGui.Text(Resources.LanguageOnlySupportedUsingOverlay);
        }

        return changed;
    }

    /// <summary>
    /// Draws translation activation and blocks it while dependencies are not
    /// ready.
    /// </summary>
    /// <param name="context">The configuration-window context.</param>
    /// <returns><see langword="true" /> when the configuration changed.</returns>
    private bool DrawTranslationActivationSection(
        PluginConfigWindowContext context)
    {
        var config = context.Configuration;
        var changed = false;

        var blockReason = TranslationActivationGuard.GetBlockReason(
            config,
            Echoglossian.SelectedLanguage);
        var translationBlockedByMissingAssets =
            blockReason == TranslationActivationGuard.BlockReason
                .MissingRequiredAssets;
        var translationBlockedByEngineConfiguration =
            blockReason == TranslationActivationGuard.BlockReason
                .EngineConfigurationIncomplete;
        var translationShouldBeBlocked =
            blockReason != TranslationActivationGuard.BlockReason.None;

        if (translationShouldBeBlocked)
        {
            if (config.Translate &&
                context.TranslationActivationCoordinator is not null)
            {
                _ = context.TranslationActivationCoordinator.RequestAsync(
                    TranslationActivationRequest.Disable);
            }
            else
            {
                changed |= this.AssignIfChanged(ref config.Translate, false);
            }
        }

        if (!config.UnsupportedLanguage)
        {
            var activationTransitioning =
                context.TranslationActivationCoordinator?.State ==
                TranslationActivationState.Transitioning;
            if (translationBlockedByMissingAssets ||
                translationBlockedByEngineConfiguration ||
                activationTransitioning)
            {
                ImGui.BeginDisabled();
            }

            var requestedTranslationState = config.Translate;
            if (ImGui.Checkbox(
                    Resources.EnableTranslation,
                    ref requestedTranslationState))
            {
                if (context.TranslationActivationCoordinator is not null)
                {
                    _ = context.TranslationActivationCoordinator.RequestAsync(
                        requestedTranslationState
                            ? TranslationActivationRequest.Enable
                            : TranslationActivationRequest.Disable);
                }
                else
                {
                    config.Translate = requestedTranslationState;
                    changed = true;
                }
            }

            if (translationBlockedByMissingAssets ||
                translationBlockedByEngineConfiguration ||
                activationTransitioning)
            {
                ImGui.EndDisabled();
            }

            if ((translationBlockedByMissingAssets ||
                    translationBlockedByEngineConfiguration) &&
                ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip(
                    translationBlockedByMissingAssets
                        ? Resources.TranslationRequiresDownloadedAssetsText
                        : Resources.TranslationBlockedByEngineConfigurationText);
            }
        }

        if (translationBlockedByMissingAssets)
        {
            ImGui.SameLine();
            ImGui.TextColored(
                new Vector4(255, 165, 0, 255),
                Resources.TranslationBlockedByMissingAssetsStatusText);
            changed |= PluginAssetRequirementUiHelper.DrawInlineWarning(
                config,
                context.RuntimeActionsAvailable);
        }
        else if (translationBlockedByEngineConfiguration)
        {
            ImGui.TextWrapped(
                Resources.TranslationBlockedByEngineConfigurationText);
        }

        return changed;
    }

    /// <summary>
    /// Assigns a value only when it differs from the current value.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="target">The value to update.</param>
    /// <param name="newValue">The proposed replacement value.</param>
    /// <returns><see langword="true" /> when the value changed.</returns>
    private bool AssignIfChanged<T>(ref T target, T newValue)
        where T : IEquatable<T>
    {
        if (target.Equals(newValue))
        {
            return false;
        }

        target = newValue;
        return true;
    }
}
