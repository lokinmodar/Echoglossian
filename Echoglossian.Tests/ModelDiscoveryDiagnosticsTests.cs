// <copyright file="ModelDiscoveryDiagnosticsTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Net;
using Echoglossian.PluginUI.EngineConfigUI;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.Translators;
using Echoglossian.Translators.LmStudio;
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
