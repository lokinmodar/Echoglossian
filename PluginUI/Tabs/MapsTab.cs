// <copyright file="MapsTab.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.PluginUI.Tabs;

/// <summary>
///     Renders settings for consumers backed by the shared MapText catalog.
/// </summary>
public static class MapsTab
{
    /// <summary>
    ///     Draws the map-domain settings tab.
    /// </summary>
    /// <param name="config">The current plugin configuration.</param>
    /// <returns><c>true</c> when a setting changed.</returns>
    public static bool Draw(Config config)
    {
        var changed = false;

        using var scrollingChild = ImRaii.Child(
            "MapSettings",
            new Vector2(-1, -1),
            false,
            ImGuiWindowFlags.NoBackground);
        if (!scrollingChild)
        {
            return false;
        }

        ImGui.TextWrapped(Resources.MapSettingsDescription);
        changed |= DrawMapSurfaceSection(
            config,
            Resources.TranslateAreaMapToggle,
            Resources.MapAreaAndMiniMapDescription,
            ref config.TranslateAreaMap,
            ref config.AreaMapTranslationDisplayMode);
        changed |= DrawMapSurfaceSection(
            config,
            Resources.TranslateAethernetWindowToggle,
            null,
            ref config.TranslateAethernetWindow,
            ref config.AethernetWindowTranslationDisplayMode);
        changed |= DrawMapSurfaceSection(
            config,
            Resources.TranslateTeleportWindowToggle,
            null,
            ref config.TranslateTeleportWindow,
            ref config.TeleportWindowTranslationDisplayMode);
        changed |= OverlayTab.DrawAreaToastSettings(config);

        if (changed)
        {
            FieldValidationHelper.MarkAllRequiredFieldsTouched(config);
        }

        return changed;
    }

    /// <summary>
    ///     Draws one MapText-backed surface with its enable toggle and display
    ///     mode.
    /// </summary>
    /// <param name="config">The current plugin configuration.</param>
    /// <param name="sectionLabel">The localized surface label.</param>
    /// <param name="description">The optional localized description.</param>
    /// <param name="enabled">The surface enable toggle.</param>
    /// <param name="displayMode">The configured display mode.</param>
    /// <returns><c>true</c> when a setting changed.</returns>
    private static bool DrawMapSurfaceSection(
        Config config,
        string sectionLabel,
        string? description,
        ref bool enabled,
        ref JournalTranslationDisplayMode displayMode)
    {
        var changed = false;

        ImGui.Spacing();
        ImGui.TextUnformatted(sectionLabel);
        ImGui.Separator();
        if (!string.IsNullOrWhiteSpace(description))
        {
            ImGui.TextWrapped(description);
        }

        changed |= ImGui.Checkbox(sectionLabel, ref enabled);
        if (enabled)
        {
            changed |= TranslationDisplayModeUiHelper.DrawDisplayModeCombo(
                sectionLabel,
                ref displayMode,
                config.OverlayOnlyLanguage);
        }

        return changed;
    }
}
