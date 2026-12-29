// <copyright file="StructuredDialogueOpenAiToolHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text.Json;
using Echoglossian.PluginUI.Helpers;
using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the shared OpenAI-family helper introduced for the first live
///     structured dialogue path.
/// </summary>
public class StructuredDialogueOpenAiToolHelperTests
{
    /// <summary>Checks payload size against the former rendered prompt plus the full request, with no history.</summary>
    [Theory]
    [InlineData(Echoglossian.PromptType.ChatGPT)]
    [InlineData(Echoglossian.PromptType.Ollama)]
    [InlineData(Echoglossian.PromptType.LmStudio)]
    public void BuiltInPrompt_ZeroTurns_SendsCurrentTextOnceAndPreservesGlossary(Echoglossian.PromptType type)
    {
        const string source = "Welcome to the Manderville Gold Saucer!";
        var request = StructuredDialogueTranslationRequestBuilder.Build(
            source, "en", "pt-BR", TranslationSurfaceGroup.Dialogue,
            new DialogueTranslationContext("Talk", "session", "Attendant", [], "npc", "female",
                MetadataProvenance: "LiveActorFallback", MetadataConfidenceTier: 0),
            [new StructuredDialogueGlossaryEntry("Gold Saucer", "Manderville Gold Saucer", "Place")]);
        var template = PromptTemplateManager.GetDefaultPrompt(type);
        var previous = PromptTemplateManager.RenderPrompt(template, source, "en", "pt-BR") + JsonSerializer.Serialize(request);
        var instructions = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(template, request);
        var payload = StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(request);

        Assert.True(instructions.Length + payload.Length < previous.Length);
        Assert.DoesNotContain(source, instructions);
        Assert.Contains("from en to pt-BR", instructions);
        Assert.DoesNotContain(":null", payload);
        using var document = JsonDocument.Parse(payload);
        var json = document.RootElement;
        Assert.Equal(source, json.GetProperty("text_original").GetString());
        Assert.Equal("Attendant", json.GetProperty("speaker_original").GetString());
        Assert.Equal(0, json.GetProperty("dialogue_context").GetArrayLength());
        var metadata = json.GetProperty("metadata");
        Assert.False(metadata.TryGetProperty("speaker_original", out _));
        Assert.Equal("female", metadata.GetProperty("speaker_gender_hint").GetString());
        Assert.Equal(0, metadata.GetProperty("metadata_confidence_tier").GetInt32());
        Assert.Equal("Manderville Gold Saucer", json.GetProperty("glossary")[0].GetProperty("target_text").GetString());
        Assert.Equal("Place", json.GetProperty("glossary")[0].GetProperty("comment").GetString());
        Assert.Equal("Attendant", request.Metadata.SpeakerOriginal);
    }

    /// <summary>A single edit to the built-in instructions makes the saved template user-owned.</summary>
    [Fact]
    public void BuiltInPrompt_ExtraInstructionPreservesOriginalFormatting()
    {
        const string line = "Stay close.";
        var template = PromptTemplateManager.DefaultPrompt.ReplaceLineEndings("\n") + "\nUse the formal register.";
        var request = StructuredDialogueTranslationRequestBuilder.Build(line, "en", "pt-BR", TranslationSurfaceGroup.Dialogue);
        Assert.Equal(PromptTemplateManager.RenderPrompt(template, line, "en", "pt-BR"),
            StructuredDialogueOpenAiToolHelper.RenderBasePrompt(template, request));
    }

    /// <summary>Preserves the custom prompt, literal source placeholders, Unicode and prior turn boundaries.</summary>
    [Fact]
    public void CustomPrompt_CurrentLineAndHistory_RoundTripAsUnicode()
    {
        const string source = "「こんにちは」\n{targetLanguage} \"hi\"";
        var request = StructuredDialogueTranslationRequestBuilder.Build(
            source, "ja", "en", TranslationSurfaceGroup.Dialogue,
            new DialogueTranslationContext("Talk", "session", "受付", [
                new DialogueTranslationTurn("案内人", "次の方。", DateTime.UnixEpoch)]));
        var instructions = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(
            "Custom {sourceLanguage}/{targetLanguage} [{text}]", request);
        var payload = StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(request);

        Assert.Equal($"Custom ja/en [{source}]", instructions);
        Assert.Contains("こんにちは", payload);
        using var document = JsonDocument.Parse(payload);
        var json = document.RootElement;
        Assert.Equal(source, json.GetProperty("text_original").GetString());
        Assert.Equal("受付", json.GetProperty("speaker_original").GetString());
        var prior = json.GetProperty("dialogue_context")[0];
        Assert.Equal("案内人", prior.GetProperty("speaker_original").GetString());
        Assert.Equal("次の方。", prior.GetProperty("text_original").GetString());
    }

    /// <summary>
    ///     Ensures the helper exposes a stable tool schema with the expected
    ///     required JSON fields.
    /// </summary>
    [Fact]
    public void BuildFunctionParametersSchemaJson_ShouldRequireStructuredFields()
    {
        var schemaJson =
            StructuredDialogueOpenAiToolHelper.BuildFunctionParametersSchemaJson();

        schemaJson.Should().Contain("\"additionalProperties\": false");
        schemaJson.Should().Contain("\"speaker_translated\"");
        schemaJson.Should().Contain("\"text_translated\"");
        schemaJson.Should().Contain("\"required\"");
    }

    /// <summary>
    ///     Ensures the helper prompt includes both the legacy prompt text and
    ///     the serialized structured request payload.
    /// </summary>
    [Fact]
    public void BuildUserPrompt_ShouldEmbedLegacyPromptAndRequestJson()
    {
        StructuredDialogueTranslationRequest request =
            StructuredDialogueTranslationRequestBuilder.Build(
                "Stay close.",
                "English",
                "Portuguese",
                TranslationSurfaceGroup.Dialogue,
                new DialogueTranslationContext(
                    "Talk",
                    "krile-session",
                    "Krile",
                    [
                        new DialogueTranslationTurn(
                            "Krile",
                            "Stay close.",
                            new DateTime(2026, 5, 15, 19, 0, 0, DateTimeKind.Utc)),
                    ]));

        var prompt = StructuredDialogueOpenAiToolHelper.BuildUserPrompt(
            "Translate this line naturally.",
            request);

        prompt.Should().Contain("Translate this line naturally.");
        prompt.Should().Contain("Structured dialogue request JSON:");
        prompt.Should().Contain("\"speaker_original\":\"Krile\"");
        prompt.Should().Contain("\"text_original\":\"Stay close.\"");
        prompt.Should().Contain("Return the result by calling the translation tool.");
    }
}
