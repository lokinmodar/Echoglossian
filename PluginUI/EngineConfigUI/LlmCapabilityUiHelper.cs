// <copyright file="LlmCapabilityUiHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.Translators.Capabilities;

namespace Echoglossian.PluginUI.EngineConfigUI;

/// <summary>
///     Resolves LLM configuration control state from the shared capability
///     policy used for provider request payloads.
/// </summary>
public static class LlmCapabilityUiHelper
{
    // Only the configuration UI thread owns these snapshots. Each engine retains its latest selection.
    private static readonly Dictionary<Echoglossian.TransEngines,
        (LlmCapabilityScope Scope, IReadOnlyList<LlmCapabilityRuleDefinition> Rules, LlmCapabilitySnapshot Snapshot)> Snapshots = [];

    /// <summary>Restores live effort support on active routes without opening the settings panel.</summary>
    internal static void RequestSavedEffortRefresh(Config config)
    {
        if (!config.Translate || config.ReasoningEffortByModel is not { Count: > 0 })
        {
            return;
        }

        var primary = (Echoglossian.TransEngines)config.ChosenTransEngine;
        var dialogue = LlmSurfaceGroupRoutingPolicy.TryResolveGoogleReviewer(config, out var reviewer)
            ? reviewer
            : LlmSurfaceGroupRoutingPolicy.ResolveEngine(config, TranslationSurfaceGroup.Dialogue);
        if (config.UseLiveOllamaModelList &&
            (primary == Echoglossian.TransEngines.Ollama || dialogue == Echoglossian.TransEngines.Ollama) &&
            config.GetSavedReasoningEffort(LlmCapabilityPolicyService.CreateScope(
                Echoglossian.TransEngines.Ollama, "Ollama", config.OllamaUrl, config.OllamaModel)) != null)
        {
            OllamaEngineUI.RequestSelectedModelRefresh(config);
        }

        if (config.UseLiveOpenRouterModelList &&
            (primary == Echoglossian.TransEngines.OpenRouter || dialogue == Echoglossian.TransEngines.OpenRouter) &&
            config.GetSavedReasoningEffort(LlmCapabilityPolicyService.CreateScope(
                Echoglossian.TransEngines.OpenRouter, "OpenRouter", config.OpenRouterBaseUrl, config.OpenRouterModel)) != null)
        {
            OpenRouterEngineUI.RequestLiveModelRefresh(config);
        }
    }

    /// <summary>Warns about unsupported server addresses without displaying their contents in the warning.</summary>
    internal static bool DrawApiRoot(string label, ref string value, int maxLength)
    {
        var changed = FieldValidationHelper.ValidatedInputText(label, ref value, maxLength, out var empty);
        if (!empty && !LlmCapabilityScope.IsValidEndpoint(value))
        {
            ImGui.TextWrapped(Resources.InvalidLlmApiRoot);
        }

        return changed;
    }

    /// <summary>Shares one capability lookup across controls until the model or published rules change.</summary>
    internal static LlmCapabilitySnapshot GetSnapshot(LlmCapabilityScope scope)
    {
        var rules = LlmCapabilityCacheManager.GetRuleDefinitions();
        if (Snapshots.TryGetValue(scope.Engine, out var cached) && cached.Scope == scope && ReferenceEquals(cached.Rules, rules))
        {
            return cached.Snapshot;
        }

        var snapshot = LlmCapabilityResolver.Resolve(scope, rules);
        Snapshots[scope.Engine] = (scope, rules, snapshot);
        return snapshot;
    }

    /// <summary>Shows the levels accepted by the selected endpoint, model and request modes.</summary>
    internal static bool DrawReasoningEffort(Config config, LlmCapabilityScope scope, LlmCapabilitySnapshot snapshot)
    {
        var levels = LlmCapabilityStaticCatalog.GetReasoningEffortLevels(scope, snapshot);
        if (levels.IsEmpty)
        {
            return false;
        }

        var selected = config.GetReasoningEffort(scope, snapshot);
        using var combo = ImRaii.Combo(Resources.ReasoningEffortLabel, GetReasoningEffortLabel(selected));
        if (!combo)
        {
            return false;
        }

        var changed = ImGui.Selectable(Resources.ReasoningEffortDefault, selected is null);
        if (changed)
        {
            config.SetReasoningEffort(scope, null);
        }

        foreach (var level in levels)
        {
            if (ImGui.Selectable(GetReasoningEffortLabel(level), selected == level))
            {
                config.SetReasoningEffort(scope, level);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Gets the localized label for a reasoning-effort wire value.</summary>
    private static string GetReasoningEffortLabel(string? level)
    {
        return level switch
        {
            "none" => Resources.ReasoningEffortNone,
            "minimal" => Resources.ReasoningEffortMinimal,
            "max" => Resources.ReasoningEffortMax,
            "low" => Resources.ReasoningEffortLow,
            "medium" => Resources.ReasoningEffortMedium,
            "high" => Resources.ReasoningEffortHigh,
            "xhigh" => Resources.ReasoningEffortExtraHigh,
            _ => Resources.ReasoningEffortDefault,
        };
    }

    /// <summary>
    ///     Gets the temperature slider state for the active LLM capability
    ///     scope.
    /// </summary>
    /// <param name="scope">The active capability lookup scope.</param>
    /// <param name="fallbackMin">The engine-specific default minimum value.</param>
    /// <param name="fallbackMax">The engine-specific default maximum value.</param>
    /// <returns>The effective slider state and disabled-control explanation.</returns>
    public static LlmCapabilitySliderState GetTemperatureSliderState(
        LlmCapabilityScope scope,
        float fallbackMin,
        float fallbackMax)
    {
        var decision = LlmCapabilityPolicyService.GetSnapshot(scope)
            .GetDecision(LlmCapabilityParameterName.Temperature);
        return GetTemperatureSliderState(decision, fallbackMin, fallbackMax);
    }

    /// <summary>Builds the slider from the same snapshot as other controls drawn for this model.</summary>
    internal static LlmCapabilitySliderState GetTemperatureSliderState(
        LlmCapabilityParameterDecision decision,
        float fallbackMin,
        float fallbackMax)
    {
        var minValue = decision.MinValue ?? fallbackMin;
        var maxValue = decision.MaxValue ?? fallbackMax;

        if (decision.SupportState == LlmCapabilitySupportState.Supported &&
            !decision.OmitWhenDefaultOnly)
        {
            return new LlmCapabilitySliderState(true, minValue, maxValue, string.Empty);
        }

        var tooltipText = decision.OmitWhenDefaultOnly
            ? Resources.TemperatureControlDefaultOnlyTooltip
            : decision.SupportState == LlmCapabilitySupportState.Unknown
                ? Resources.TemperatureControlUnknownTooltip
                : Resources.TemperatureControlUnsupportedTooltip;
        return new LlmCapabilitySliderState(false, minValue, maxValue, tooltipText);
    }
}

/// <summary>
///     Describes the effective UI state for an LLM temperature slider.
/// </summary>
/// <param name="IsEnabled">Whether the control may accept user input.</param>
/// <param name="MinValue">The inclusive slider minimum value.</param>
/// <param name="MaxValue">The inclusive slider maximum value.</param>
/// <param name="TooltipText">The explanation shown for a disabled control.</param>
public readonly record struct LlmCapabilitySliderState(
    bool IsEnabled,
    float MinValue,
    float MaxValue,
    string TooltipText);
