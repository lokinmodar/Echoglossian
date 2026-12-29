// <copyright file="ModelDiscoveryDiagnosticsTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using Echoglossian.PluginUI.EngineConfigUI;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.Claude;
using Echoglossian.Translators.DeepSeek;
using Echoglossian.Translators.LmStudio;
using Echoglossian.Translators.Ollama;
using Echoglossian.Translators.OpenAI;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks that provider initialization and model discovery publish only safe diagnostics.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class ModelDiscoveryDiagnosticsTests
{
    // An invalid port guarantees failure during URI construction, before any network activity.
    private const string InvalidEndpoint = "https://user:password@private.invalid:broken/v1?token=private#fragment";

    /// <summary>A malformed endpoint or a catalog-supplied model cannot inject data into startup logs.</summary>
    [Fact]
    public void ChatGptInitialization_InvalidEndpoint_LogsOnlyProviderAndFailureKind()
    {
        var log = new CapturingPluginLog();
        _ = new ChatGPTTranslator(log, new Config
        {
            ChatGPTBaseUrl = InvalidEndpoint,
            ChatGptApiKey = "synthetic-key",
            OpenAILlmModel = "private-model\r\nforged=true",
        });

        Assert.Equal("Failed to initialize GPT ChatClient (UriFormatException).", Assert.Single(log.ErrorMessages));
        Assert.DoesNotContain(log.DebugMessages, message =>
            message.Contains("private", StringComparison.Ordinal) ||
            message.Contains("forged", StringComparison.Ordinal) ||
            message.Contains("synthetic-key", StringComparison.Ordinal));
    }

    /// <summary>Caller mistakes keep the plugin's fixed messages and hide private URLs and exception details.</summary>
    [Theory]
    [InlineData("", "Missing API key.")]
    [InlineData("synthetic", "UriFormatException")]
    public async Task OpenAiRefresh_InvalidConfiguration_KeepsOnlySafeFailureDetail(string key, string expected)
    {
        const string provider = "OpenAI-Compatible";
        OpenAIModelManager.ResetAllForTesting();
        try
        {
            Assert.False(await OpenAIModelManager.RefreshAsync(key, InvalidEndpoint, provider));
            var snapshot = OpenAIModelManager.GetRefreshSnapshot(provider);
            Assert.False(snapshot.LastRefreshSucceeded);
            Assert.Null(snapshot.LastRefreshUrl);
            Assert.Equal(expected, snapshot.LastRefreshFailureDetail);
        }
        finally
        {
            OpenAIModelManager.ResetAllForTesting();
        }
    }

    /// <summary>Rejects unsafe endpoints before appending a discovery route or sending credentials.</summary>
    /// <param name="component">The component that makes the URL unsuitable as an API root.</param>
    [Theory]
    [InlineData("query")]
    [InlineData("credentials")]
    [InlineData("fragment")]
    [InlineData("scheme")]
    [InlineData("relative")]
    public async Task Discovery_InvalidApiRoot_RejectsBeforeTransportAndRestoresDefaults(string component)
    {
        const string provider = "OpenAI-Compatible";
        var endpoint = component switch
        {
            "query" => "https://example.invalid/v1?token=private",
            "credentials" => "https://user:private@example.invalid/v1",
            "fragment" => "https://example.invalid/v1#private",
            "scheme" => "ftp://example.invalid/private",
            "relative" => "private/v1",
            _ => throw new ArgumentOutOfRangeException(nameof(component)),
        };
        var original = Echoglossian.PluginLog;
        var log = new CapturingPluginLog();
        Echoglossian.PluginLog = log;
        OpenAIModelManager.ResetAllForTesting();
        try
        {
            // The shared HTTP clients propagate cancellation if reached. A cancelled
            // send also prevents network access if validation regresses.
            var noNetwork = new CancellationToken(canceled: true);
            Assert.False(await OpenAIModelManager.RefreshAsync("synthetic", endpoint, provider, noNetwork));
            var snapshot = OpenAIModelManager.GetRefreshSnapshot(provider);
            Assert.Equal("UriFormatException", snapshot.LastRefreshFailureDetail);
            Assert.Null(snapshot.LastRefreshUrl);
            Assert.Same(OpenAITextModelDefaults.PredefinedModels, OpenAIModelManager.GetCurrentModelList(provider));

            await ClaudeModelManager.RefreshAsync("synthetic", endpoint, noNetwork);
            Assert.Same(ClaudeTextModelDefaults.PredefinedModels, ClaudeModelManager.CurrentModelList);

            Assert.Throws<UriFormatException>(() => DeepSeekModelManager.BuildModelsEndpoint(endpoint));
            await DeepSeekModelManager.RefreshAsync("synthetic", endpoint, noNetwork);
            Assert.Same(DeepSeekTextModelDefaults.PredefinedModels, DeepSeekModelManager.CurrentModelList);

            await LmStudioModelManager.RefreshAsync(endpoint, "synthetic", noNetwork);
            Assert.Same(LmStudioTextModelDefaults.PredefinedModels, LmStudioModelManager.CurrentModelList);
            Assert.Contains("[LmStudioModelManager] Failed to fetch models: UriFormatException", log.WarningMessages);

            using var handler = new OllamaTransportTests.RecordingHandler(
                _ => OllamaTransportTests.Reply(200, """{"models":[{"name":"installed:7b"}]}"""));
            using var transport = new HttpClient(handler);
            await OllamaModelManager.RefreshAsync("http://localhost:11434/prefix/", transport, CancellationToken.None);
            Assert.Equal("installed:7b", Assert.Single(OllamaModelManager.CurrentModelList).Id);
            await OllamaModelManager.RefreshAsync(endpoint, transport, CancellationToken.None);
            await OllamaModelManager.RefreshSelectedModelAsync(endpoint, "installed:7b", CancellationToken.None, transport);
            Assert.Equal("/prefix/api/tags", Assert.Single(handler.Paths));
            Assert.Same(OllamaTextModelDefaults.PredefinedModels, OllamaModelManager.CurrentModelList);
            Assert.Null(OllamaModelManager.GetTooltips());
            Assert.Contains("[OllamaModelManager] Failed to fetch model list (UriFormatException).", log.WarningMessages);
            Assert.DoesNotContain(log.WarningMessages, message => message.Contains("private", StringComparison.Ordinal));
        }
        finally
        {
            OpenAIModelManager.ResetAllForTesting();
            ClaudeModelManager.ResetToDefault();
            DeepSeekModelManager.ResetToDefault();
            LmStudioModelManager.ResetToDefault();
            OllamaModelManager.ResetToDefault();
            Echoglossian.PluginLog = original;
        }
    }

    /// <summary>LM Studio logs the exception type and the refresh observer retains the numeric status only.</summary>
    [Fact]
    public async Task DiscoveryFailures_KeepStatusAndKindWithoutPrivateMessages()
    {
        var original = Echoglossian.PluginLog;
        var log = new CapturingPluginLog();
        Echoglossian.PluginLog = log;
        try
        {
            await LmStudioModelManager.RefreshAsync(InvalidEndpoint);
            LiveModelRefreshCoordinator.ReportUnexpectedExceptionToRuntimeLog(
                new HttpRequestException("Private response with a token", new Exception("private detail"), HttpStatusCode.Forbidden));

            Assert.Equal("[LmStudioModelManager] Failed to fetch models: UriFormatException", Assert.Single(log.WarningMessages));
            Assert.Equal("[LiveModelRefresh] Unexpected live model refresh failure: HTTP 403", Assert.Single(log.ErrorMessages));
        }
        finally
        {
            Echoglossian.PluginLog = original;
        }
    }
}
