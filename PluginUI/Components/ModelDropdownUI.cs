// <copyright file="ModelDropdownUI.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.OpenAI;

namespace Echoglossian.PluginUI.Components;

public static class ModelDropdownUI
{
    public static bool Draw(
        string label,
        ref string modelId,
        IReadOnlyList<LlmTextModel> models,
        string engine,
        Dictionary<string, string>? tooltips = null,
        Func<LlmTextModel, int>? sortOverride = null)
    {
        LlmTextModel? selected;
        return DrawInternal(
            label,
            models,
            engine,
            tooltips,
            sortOverride,
            ref modelId,
            out selected);
    }

    public static bool Draw(
        string label,
        IReadOnlyList<LlmTextModel> models,
        string engine,
        out LlmTextModel? selectedModel,
        Dictionary<string, string>? tooltips = null,
        Func<LlmTextModel, int>? sortOverride = null,
        string? initialModelId = null)
    {
        var selectedId = initialModelId ??
                         models.FirstOrDefault()?.Id ?? string.Empty;
        return DrawInternal(
            label,
            models,
            engine,
            tooltips,
            sortOverride,
            ref selectedId,
            out selectedModel);
    }

    /// <summary>Resolves the active ID without selecting a different model when discovery is incomplete.</summary>
    internal static (int Index, string Label) ResolveSelection(IReadOnlyList<LlmTextModel> models, string? modelId)
    {
        var id = modelId?.Trim() ?? string.Empty;
        for (var i = 0; i < models.Count; i++)
        {
            if (string.Equals(models[i].Id, id, StringComparison.Ordinal))
            {
                return (i, LabelFor(models[i]));
            }
        }

        return (-1, id);
    }

    /// <summary>Formats a discovered model consistently in the preview and the option list.</summary>
    private static string LabelFor(LlmTextModel model)
    {
        return model.IsDefault ? model.DisplayName + Resources.DefaultTag : model.DisplayName;
    }

    private static bool DrawInternal(
        string label,
        IReadOnlyList<LlmTextModel> models,
        string engine,
        Dictionary<string, string>? tooltips,
        Func<LlmTextModel, int>? sortOverride,
        ref string modelId,
        out LlmTextModel? selectedModel)
    {
        selectedModel = null;

        IReadOnlyList<LlmTextModel> sortedModels = models is { Count: > 0 }
            ? models.OrderBy(sortOverride ?? BuildDefaultSort).ThenBy(m => m.DisplayName).ToList()
            : [];
        var (currentIndex, currentLabel) = ResolveSelection(sortedModels, modelId);

        string GetEngineTierGroup(LlmTextModel model)
        {
            var tier = model.Id switch
            {
                var id when id.StartsWith("gpt-4o") => Resources.ModelTierGpt4o,
                var id when id.StartsWith("gpt-4") => Resources.ModelTierGpt4,
                var id when id.StartsWith("gpt-3.5") => Resources.ModelTierGpt35,
                var id when id.StartsWith("gemini-2.5-flash") => Resources.ModelTierGemini15,
                var id when id.StartsWith("gemini-2.5-pro") => Resources.ModelTierGeminiPro,
                var id when id.StartsWith("deepseek-chat") => Resources.ModelTierChat,
                var id when id.StartsWith("deepseek-reasoner") => Resources.ModelTierReasoner,
                var id when id.StartsWith("claude-opus") => Resources.ModelTierOpus,
                var id when id.StartsWith("claude-sonnet") => Resources.ModelTierSonnet,
                var id when id.StartsWith("claude-3-7-sonnet") => Resources.ModelTierSonnet,
                var id when id.StartsWith("claude-3-5-haiku") => Resources.ModelTierHaiku,
                var id when id.StartsWith("o1-") => Resources.ModelTierO1,
                _ => Resources.ModelTierOther,
            };

            return $"{model.EngineName} / {tier}";
        }

        Vector4 GetColor(string engineName)
        {
            return engineName.ToLowerInvariant() switch
            {
                "openai" => new Vector4(0.5f, 0.75f, 1f, 1f),
                "gemini" => new Vector4(0.85f, 0.6f, 1f, 1f),
                "deepseek" => new Vector4(0.6f, 1f, 0.6f, 1f),
                "ollama" => new Vector4(1f, 1f, 0.6f, 1f),
                "claude" => new Vector4(1f, 0.78f, 0.55f, 1f),
                _ => new Vector4(1f, 1f, 1f, 1f),
            };
        }

        var changed = false;
        if (sortedModels.Count == 0)
        {
            ImGui.TextColored(
                new Vector4(1f, 0.6f, 0.6f, 1f),
                Resources.NoModelsAvailable);
            if (currentLabel.Length == 0)
            {
                return false;
            }
        }
        else
        {
            using var combo = ImRaii.Combo(label, currentLabel);
            if (combo)
            {
                string? lastGroup = null;

                for (var i = 0; i < sortedModels.Count; i++)
                {
                    var model = sortedModels[i];
                    var group = GetEngineTierGroup(model);

                    if (group != lastGroup)
                    {
                        ImGui.Separator();
                        ImGui.TextDisabled(group);
                        lastGroup = group;
                    }

                    var isSelected = i == currentIndex;
                    var labelText = LabelFor(model);
                    using var optionId = ImRaii.PushId(i);

                    ImGui.PushStyleColor(
                        ImGuiCol.Text,
                        GetColor(model.EngineName));

                    if (ImGui.Selectable(labelText, isSelected))
                    {
                        modelId = model.Id;
                        selectedModel = model;
                        changed = true;
                    }

                    if (ImGui.IsItemHovered() &&
                        tooltips?.TryGetValue(model.Id, out var tip) == true)
                    {
                        ImGui.SetTooltip(tip);
                    }

                    ImGui.PopStyleColor();

                    if (isSelected)
                    {
                        ImGui.SetItemDefaultFocus();
                    }
                }
            }
        }

        ImGui.TextColored(
            new Vector4(1f, 1f, 0.6f, 1f),
            string.Format(
                Resources.ModelIdLabel,
                modelId?.Trim()));
        return changed;
    }

    private static int BuildDefaultSort(LlmTextModel model)
    {
        return model.Id switch
        {
            var id when id.StartsWith("gpt-4o") => 0,
            var id when id.StartsWith("gpt-4") => 1,
            var id when id.StartsWith("gpt-3.5") => 2,
            var id when id.StartsWith("gemini-2.5-flash") &&
                !id.StartsWith("gemini-2.5-flash-lite") => 0,
            var id when id.StartsWith("gemini-2.5-flash-lite") => 1,
            var id when id.StartsWith("gemini-2.5-pro") => 2,
            var id when id.StartsWith("deepseek-chat") => 0,
            var id when id.StartsWith("deepseek-reasoner") => 1,
            var id when id.StartsWith("claude-3-5-haiku") => 0,
            var id when id.StartsWith("claude-sonnet") => 1,
            var id when id.StartsWith("claude-3-7-sonnet") => 1,
            var id when id.StartsWith("claude-opus") => 2,
            var id when id.StartsWith("o1-") => 3,
            _ => 999,
        };
    }
}
