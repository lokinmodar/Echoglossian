// <copyright file="OpenAiCompatibleTranslationClient.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.ClientModel;
using System.ClientModel.Primitives;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.Helpers;
using Newtonsoft.Json.Linq;
using OpenAI;
using OpenAI.Chat;

namespace Echoglossian.Translators.OpenAI;

/// <summary>Issues typed Chat Completions with the structured format supported by each compatible endpoint.</summary>
internal sealed class OpenAiCompatibleTranslationClient
{
    private readonly ChatClient client;
    private readonly HttpClient transport;
    private readonly LlmCapabilityScope scope;
    private readonly float temperature;
    private readonly IPluginLog log;
    private volatile bool structuredFormatRejected;

    /// <summary>Creates a client for one resolved provider and model.</summary>
    internal OpenAiCompatibleTranslationClient(HttpClient transport, string? apiKey, LlmCapabilityScope scope, float temperature, IPluginLog log)
    {
        this.transport = transport;
        this.client = CreateClient(transport, scope.ModelId, apiKey);
        this.scope = scope;
        this.temperature = temperature;
        this.log = log;
    }

    /// <summary>Creates a reusable SDK client that preserves the configured URL and transport headers.</summary>
    internal static ChatClient CreateClient(HttpClient transport, string model, string? apiKey)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(transport.BaseAddress!.AbsoluteUri.TrimEnd('/')),
            Transport = new HttpClientPipelineTransport(transport),
            RetryPolicy = new ClientRetryPolicy(0),
        };
#pragma warning disable OPENAI001 // The SDK exposes custom authentication policies for unauthenticated local servers.
        return string.IsNullOrWhiteSpace(apiKey)
            ? new ChatClient(model, new AnonymousAuthenticationPolicy(), options)
            : new ChatClient(model, new ApiKeyCredential(apiKey), options);
#pragma warning restore OPENAI001
    }

    /// <summary>Requests a plain translation using the effective temperature policy.</summary>
    internal async Task<string> TranslateAsync(string prompt)
    {
        var options = this.CreateOptions(out _);
        var completion = await this.CompleteAsync(prompt, options).ConfigureAwait(false);
        return completion.Content.FirstOrDefault()?.Text?.Trim().Trim('"') ?? string.Empty;
    }

    /// <summary>Recovers from an incompatible structured response using the provider's plain HTTP contract once.</summary>
    internal async Task<string> TranslatePlainFallbackAsync(string prompt)
    {
        var request = new Dictionary<string, object>
        {
            ["model"] = this.scope.ModelId,
            ["messages"] = new[] { new { role = "user", content = prompt } },
        };
        var sent = LlmCapabilityRequestPayloadSanitizer.TryAddTemperature(request, this.scope, this.temperature);
        using var content = System.Net.Http.Json.JsonContent.Create(request);
        using var response = await this.transport.PostAsync(
            this.scope.EndpointScope + "/chat/completions", content).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && sent)
        {
            await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(
                this.scope, LlmCapabilityParameterName.Temperature, (int)response.StatusCode, json).ConfigureAwait(false);
        }

        response.EnsureSuccessStatusCode();
        var text = JObject.Parse(json)["choices"]?.First?["message"]?["content"];
        return text?.Type == JTokenType.String ? text.ToString().Trim().Trim('"') : string.Empty;
    }

    /// <summary>Returns null when a plain text fallback can recover a rejected format or invalid translation.</summary>
    internal async Task<StructuredDialogueTranslationResponse?> TryTranslateStructuredAsync(
        string promptTemplate, string sourceText, string sourceLanguage, string targetLanguage, DialogueTranslationContext context)
    {
        if (context.Mode == StructuredDialogueMode.Auto && this.structuredFormatRejected)
        {
            return null;
        }

        var glossary = context.Glossary ?? StructuredDialogueGlossaryStore.GetEntries(sourceLanguage, targetLanguage);
        var request = StructuredDialogueTranslationRequestBuilder.Build(sourceText, sourceLanguage, targetLanguage,
            TranslationSurfaceGroup.Dialogue, context, glossary);
        var basePrompt = StructuredDialogueOpenAiToolHelper.RenderBasePrompt(promptTemplate, request);
        var options = this.CreateOptions(out var temperatureDecision);
        var schemaName = StructuredDialogueOpenAiToolHelper.ToolFunctionName;
        var schema = BinaryData.FromString(StructuredDialogueOpenAiToolHelper.BuildFunctionParametersSchemaJson());
        string prompt;
        if (this.scope.Engine == Echoglossian.TransEngines.OpenRouter)
        {
            options.Tools.Add(ChatTool.CreateFunctionTool(schemaName, StructuredDialogueOpenAiToolHelper.ToolFunctionDescription, schema, true));
            options.ToolChoice = ChatToolChoice.CreateFunctionChoice(schemaName);
            prompt = StructuredDialogueOpenAiToolHelper.BuildUserPrompt(basePrompt, request);
        }
        else
        {
            // DeepSeek's stable endpoint accepts JSON output. Strict tools require its beta endpoint.
            options.ResponseFormat = this.scope.Engine == Echoglossian.TransEngines.DeepSeek
                ? ChatResponseFormat.CreateJsonObjectFormat()
                : ChatResponseFormat.CreateJsonSchemaFormat(schemaName, schema, jsonSchemaIsStrict: true);
            prompt = $"{basePrompt}\n\nReturn a JSON object with string fields speaker_translated (empty when absent) and text_translated.\n\n" +
                StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(request);
        }

        var capability = StructuredDialogueCapabilityHelper.GetPreferredCapability(this.scope.Engine);
        var usedGlossary = glossary.Count > 0;
        string[] decisions = [temperatureDecision];
        PluginRuntimeLog.Debug(this.log, StructuredDialogueDiagnosticsHelper.FormatStructuredStartMessage(
            this.scope, "chat/completions", capability, context.SessionNamespace, context.PriorTurns.Count, glossary.Count,
            !string.IsNullOrWhiteSpace(context.SpeakerName), !string.IsNullOrWhiteSpace(context.AddresseeHint),
            prompt.Length, null, prompt, sourceText, decisions));

        string? raw = null;
        int? status = null;
        string reason;
        var routedProvider = this.scope.Engine == Echoglossian.TransEngines.OpenRouter;
        try
        {
            var completion = await this.CompleteAsync(prompt, options).ConfigureAwait(false);
            raw = completion.ToolCalls.FirstOrDefault(call => call.FunctionName == schemaName)?.FunctionArguments?.ToString()
                ?? completion.Content.FirstOrDefault()?.Text;
            var validated = StructuredDialogueTranslationResponseValidator.ParseAndValidate(raw);
            if (validated.IsValid && validated.Response is { } response &&
                TranslationResultGuard.IsPersistableTranslation(response.TextTranslated))
            {
                var translated = response.TextTranslated.Trim();
                if (context.Mode == StructuredDialogueMode.Structured)
                {
                    this.structuredFormatRejected = false;
                }

                TranslatorMetricsCollector.RecordStructuredAttempt((int)this.scope.Engine, true, usedGlossary);
                PluginRuntimeLog.Debug(this.log, StructuredDialogueDiagnosticsHelper.FormatStructuredSuccessMessage(
                    this.scope, "chat/completions", capability, usedGlossary, raw!.Length, translated.Length, raw, translated));
                return response with { TextTranslated = translated };
            }

            reason = validated.FailureReason ?? "non-persistable-structured-result";
        }
        catch (ClientResultException ex) when (IsUnsupportedFormat(ex) ||
            (routedProvider && ex.Status == 404 &&
             ex.Message.Contains("no endpoints found that support tool use", StringComparison.OrdinalIgnoreCase)))
        {
            // OpenRouter can select a different upstream for the next request to this model.
            if (!routedProvider && context.Mode == StructuredDialogueMode.Auto)
            {
                this.structuredFormatRejected = true;
            }

            reason = "unsupported-structured-format";
            status = ex.Status;
        }

        TranslatorMetricsCollector.RecordStructuredAttempt((int)this.scope.Engine, false, usedGlossary, reason);
        PluginRuntimeLog.Debug(this.log, StructuredDialogueDiagnosticsHelper.FormatStructuredFallbackMessage(
            this.scope.ProviderScope, this.scope.ModelId, capability, status.HasValue ? "exception" : "validation", reason,
            status, raw, this.scope.EndpointScope, "chat/completions", decisions, usedGlossary,
            willRetryAsText: context.Mode == StructuredDialogueMode.Auto));
        return null;
    }

    /// <summary>Identifies provider rejections specific to the structured request.</summary>
    internal static bool IsUnsupportedFormat(ClientResultException error)
    {
        if (error.Status is not (400 or 422))
        {
            return false;
        }

        var detail = error.Message;
        var namesFormat = detail.Contains("function tools", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("tool_choice", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("tools", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("response_format", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("json_schema", StringComparison.OrdinalIgnoreCase);
        return namesFormat && (detail.Contains("support", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("conflict", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
            detail.Contains("not allowed", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Applies only supported generation parameters and formats the diagnostic decision.</summary>
    private ChatCompletionOptions CreateOptions(out string decisionText)
    {
        var options = new ChatCompletionOptions();
        var send = LlmCapabilityPolicyService.TryResolveTemperature(this.scope, this.temperature, out var value, out var decision);
        if (send)
        {
            options.Temperature = value;
        }

        decisionText = StructuredDialogueCapabilityDecisionLogFormatter.Format(LlmCapabilityParameterName.Temperature,
            decision, send ? StructuredDialogueCapabilityEmissionMode.SentConfigured :
            decision.OmitWhenDefaultOnly ? StructuredDialogueCapabilityEmissionMode.OmittedDefaultOnly :
            decision.SupportState == LlmCapabilitySupportState.Unsupported ? StructuredDialogueCapabilityEmissionMode.OmittedUnsupported :
            StructuredDialogueCapabilityEmissionMode.OmittedUnknown);
        return options;
    }

    /// <summary>Dispatches once and records provider evidence when a supplied temperature fails.</summary>
    private async Task<ChatCompletion> CompleteAsync(string prompt, ChatCompletionOptions options)
    {
        try
        {
            return (await this.client.CompleteChatAsync([ChatMessage.CreateUserMessage(prompt)], options).ConfigureAwait(false)).Value;
        }
        catch (ClientResultException ex) when (options.Temperature.HasValue)
        {
            await LlmCapabilityPolicyService.LearnFromProviderFailureAsync(this.scope, LlmCapabilityParameterName.Temperature,
                ex.Status, ex.GetRawResponse()?.Content?.ToString() ?? ex.Message).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Forwards local unauthenticated requests without adding a credential.</summary>
    private sealed class AnonymousAuthenticationPolicy : AuthenticationPolicy
    {
        /// <inheritdoc/>
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ProcessNext(message, pipeline, currentIndex);
        }

        /// <inheritdoc/>
        public override ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            return ProcessNextAsync(message, pipeline, currentIndex);
        }
    }
}
