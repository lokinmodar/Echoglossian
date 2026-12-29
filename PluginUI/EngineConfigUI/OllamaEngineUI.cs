// <copyright file="OllamaEngineUI.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Components;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Ollama;

namespace Echoglossian.PluginUI.EngineConfigUI;

/// <summary>Configures the selected Ollama server and model.</summary>
public static class OllamaEngineUI
{
    private const string LiveModelRefreshScope = "Ollama";
    private const string SelectedModelRefreshScope = "Ollama/selected-model";

    /// <summary>Draws the model list, available generation controls and prompt editor.</summary>
    public static bool Draw(
        Config config,
        PromptTemplateManager promptManager,
        bool runtimeActionsAvailable = true)
    {
        var changed = false;
        var reloadMetadata = false;

        ImGui.TextWrapped(Resources.SettingsForOllamaText);
        ImGui.Spacing();

        bool isEndpointInvalid;
        changed |= FieldValidationHelper.ValidatedInputText(
            Resources.APIEndpoint,
            ref config.OllamaUrl,
            300,
            out isEndpointInvalid);

        var previous = config.UseLiveOllamaModelList;
        if (ImGui.Checkbox(
                Resources.FetchLiveModels,
                ref config.UseLiveOllamaModelList))
        {
            changed = true;
            if (config.UseLiveOllamaModelList && !previous)
            {
                LiveModelRefreshCoordinator.ForceRefresh(
                    LiveModelRefreshScope,
                    BuildLiveModelRefreshSignature(config),
                    cancellationToken => OllamaModelManager.RefreshAsync(
                        config.OllamaUrl ?? string.Empty,
                        cancellationToken));
            }
            else if (!config.UseLiveOllamaModelList)
            {
                OllamaModelManager.ResetToDefault();
                LiveModelRefreshCoordinator.Clear(LiveModelRefreshScope);
                LiveModelRefreshCoordinator.Clear(SelectedModelRefreshScope);
            }
        }

        if (config.UseLiveOllamaModelList)
        {
            ImGui.SameLine();
            if (PreviewRuntimeActionUiHelper.DrawButton(
                    Resources.Reload,
                    runtimeActionsAvailable))
            {
                reloadMetadata = true;
                LiveModelRefreshCoordinator.ForceRefresh(
                    LiveModelRefreshScope,
                    BuildLiveModelRefreshSignature(config),
                    cancellationToken => OllamaModelManager.RefreshAsync(
                        config.OllamaUrl ?? string.Empty,
                        cancellationToken));
            }
        }

        LiveModelRefreshCoordinator.RequestIfNeeded(
            LiveModelRefreshScope,
            config.UseLiveOllamaModelList,
            BuildLiveModelRefreshSignature(config),
            cancellationToken => OllamaModelManager.RefreshAsync(
                config.OllamaUrl ?? string.Empty,
                cancellationToken));

        if (config.UseLiveOllamaModelList &&
            OllamaModelManager.CurrentModelList.Count == 0)
        {
            ImGui.TextColored(
                new Vector4(1f, 0.4f, 0.4f, 1f),
                Resources.CouldNotFetchOllamaModels);
        }

        var models = config.UseLiveOllamaModelList
            ? OllamaModelManager.CurrentModelList
            : OllamaTextModelDefaults.PredefinedModels;

        changed |= ModelDropdownUI.Draw(
            Resources.Model,
            ref config.OllamaModel,
            models,
            "Ollama",
            OllamaModelManager.GetTooltips());

        if (runtimeActionsAvailable && config.UseLiveOllamaModelList)
        {
            RequestSelectedModelRefresh(config, reloadMetadata);
        }

        var scope = LlmCapabilityPolicyService.CreateScope(
            Echoglossian.TransEngines.Ollama,
            "Ollama",
            config.OllamaUrl?.TrimEnd('/') ?? "http://localhost:11434",
            config.OllamaModel ?? "llama3");
        var snapshot = LlmCapabilityUiHelper.GetSnapshot(scope);
        var sliderState = LlmCapabilityUiHelper.GetTemperatureSliderState(
            snapshot.GetDecision(LlmCapabilityParameterName.Temperature),
            0.1f,
            1.0f);
        var temp = config.OllamaTemperature;
        ImGui.BeginDisabled(!sliderState.IsEnabled);
        if (ImGui.SliderFloat(
                Resources.Temperature,
                ref temp,
                sliderState.MinValue,
                sliderState.MaxValue,
                "%.1f"))
        {
            config.OllamaTemperature = temp;
            changed = true;
        }

        ImGui.EndDisabled();
        if (!sliderState.IsEnabled &&
            ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(sliderState.TooltipText);
        }

        if (config.UseLiveOllamaModelList)
        {
            changed |= LlmCapabilityUiHelper.DrawReasoningEffort(config, scope, snapshot);
        }

        changed |= PromptEditorUI.Draw(
            promptManager,
            Echoglossian.PromptType.Ollama,
            PromptTemplateManager.GetDefaultPrompt(Echoglossian.PromptType.Ollama),
            Echoglossian.TransEngines.Ollama.ToString());

        if (changed)
        {
            FieldValidationHelper.MarkAllRequiredFieldsTouched(config);
        }

        return changed;
    }

    /// <summary>Coalesces startup and UI requests for the selected model without fetching the tag list again.</summary>
    internal static void RequestSelectedModelRefresh(Config config, bool force = false, HttpClient? transport = null)
    {
        if (!config.UseLiveOllamaModelList)
        {
            LiveModelRefreshCoordinator.Clear(SelectedModelRefreshScope);
            return;
        }

        var signature = $"{config.OllamaUrl?.Trim().TrimEnd('/')}\n{config.OllamaModel?.Trim()}";
        if (force)
        {
            LiveModelRefreshCoordinator.ForceRefresh(SelectedModelRefreshScope, signature, RefreshAsync);
        }
        else
        {
            LiveModelRefreshCoordinator.RequestIfNeeded(SelectedModelRefreshScope, true, signature, RefreshAsync);
        }

        // The coordinator reruns the same delegate when a selection changes during a request.
        Task RefreshAsync(CancellationToken token) => config.UseLiveOllamaModelList
            ? OllamaModelManager.RefreshSelectedModelAsync(
                config.OllamaUrl ?? string.Empty, config.OllamaModel ?? string.Empty, token, transport)
            : Task.CompletedTask;
    }

    /// <summary>Identifies a tag-list lookup independently from the selected model.</summary>
    private static string BuildLiveModelRefreshSignature(Config config)
    {
        return $"baseUrl={config.OllamaUrl?.Trim()}";
    }
}
