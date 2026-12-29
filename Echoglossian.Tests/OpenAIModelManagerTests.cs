// <copyright file="OpenAIModelManagerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.Persistence;
using Echoglossian.Translators.Capabilities;
using Echoglossian.Translators.OpenAI;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers provider-scoped state retained by the shared OpenAI-family model
///     manager.
/// </summary>
[Collection(CapabilityRuntimeCollection.Name)]
public class OpenAIModelManagerTests
{
    /// <summary>
    ///     Ensures successful model discovery promotes known family defaults
    ///     to exact-model capability overlays.
    /// </summary>
    [Fact]
    public async Task ApplyRefreshSuccess_WithKnownFamilyModel_PromotesExactModelOverlay()
    {
        await this.WithTemporaryConfigurationDirectoryAsync(async _ =>
        {
            OpenAIModelManager.ResetAllForTesting();

            await OpenAIModelManager.ApplyRefreshSuccessAsync(
                "OpenAI",
                new DateTime(2026, 8, 12, 12, 0, 0, DateTimeKind.Utc),
                "OpenAI",
                "https://api.openai.com/v1",
                [
                    new LlmTextModel(
                        "gpt-5.6-terra",
                        "GPT-5.6 Terra",
                        true,
                        false,
                        false,
                        false,
                        false,
                        "OpenAI"),
                ]);

            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should()
                .Contain(rule => rule.MatchValue == "gpt-5.6-terra");
        });
    }

    /// <summary>
    ///     Ensures official OpenAI and custom OpenAI-compatible model lists do
    ///     not overwrite each other inside the shared manager.
    /// </summary>
    [Fact]
    public async Task ApplyRefreshSuccess_WithDifferentProviders_KeepsListsIsolated()
    {
        OpenAIModelManager.ResetAllForTesting();

        await OpenAIModelManager.ApplyRefreshSuccessAsync(
            "OpenAI",
            new DateTime(2026, 7, 10, 15, 0, 0, DateTimeKind.Utc),
            "OpenAI",
            "https://api.openai.com/v1",
            new[]
            {
                new LlmTextModel(
                    "gpt-4o-mini",
                    "GPT-4o mini",
                    true,
                    false,
                    false,
                    true,
                    true,
                    "OpenAI"),
            });
        await OpenAIModelManager.ApplyRefreshSuccessAsync(
            "OpenAI-Compatible",
            new DateTime(2026, 7, 10, 15, 1, 0, DateTimeKind.Utc),
            "OpenAI-Compatible",
            "https://example.test/v1",
            new[]
            {
                new LlmTextModel(
                    "llama-3.3-70b",
                    "Llama 3.3 70B",
                    true,
                    false,
                    false,
                    false,
                    false,
                    "OpenAI-Compatible"),
            });

        OpenAIModelManager.GetCurrentModelList("OpenAI")
            .Select(model => model.Id)
            .Should()
            .Equal("gpt-4o-mini");
        OpenAIModelManager.GetCurrentModelList("OpenAI-Compatible")
            .Select(model => model.Id)
            .Should()
            .Equal("llama-3.3-70b");
        OpenAIModelManager.GetRefreshSnapshot("OpenAI").LastRefreshUrl.Should().Be("https://api.openai.com/v1");
        OpenAIModelManager.GetRefreshSnapshot("OpenAI-Compatible").LastRefreshUrl.Should().BeNull();
    }

    /// <summary>
    ///     Ensures resetting one provider profile does not discard another
    ///     provider's retained live model list.
    /// </summary>
    [Fact]
    public async Task ResetToDefault_WithSpecificProvider_LeavesOtherProviderStateIntact()
    {
        OpenAIModelManager.ResetAllForTesting();

        await OpenAIModelManager.ApplyRefreshSuccessAsync(
            "OpenAI",
            new DateTime(2026, 7, 10, 15, 2, 0, DateTimeKind.Utc),
            "OpenAI",
            "https://api.openai.com/v1",
            new[]
            {
                new LlmTextModel(
                    "gpt-4.1-mini",
                    "GPT-4.1 mini",
                    true,
                    false,
                    false,
                    true,
                    true,
                    "OpenAI"),
            });
        await OpenAIModelManager.ApplyRefreshSuccessAsync(
            "OpenAI-Compatible",
            new DateTime(2026, 7, 10, 15, 3, 0, DateTimeKind.Utc),
            "OpenAI-Compatible",
            "https://example.test/v1",
            new[]
            {
                new LlmTextModel(
                    "qwen-72b",
                    "Qwen 72B",
                    true,
                    false,
                    false,
                    false,
                    false,
                    "OpenAI-Compatible"),
            });

        OpenAIModelManager.ResetToDefault("OpenAI-Compatible");

        OpenAIModelManager.GetCurrentModelList("OpenAI")
            .Select(model => model.Id)
            .Should()
            .Equal("gpt-4.1-mini");
        OpenAIModelManager.GetCurrentModelList("OpenAI-Compatible")
            .Should()
            .BeEquivalentTo(OpenAITextModelDefaults.PredefinedModels);
    }

    /// <summary>
    ///     Runs an action with an isolated persisted capability database.
    /// </summary>
    /// <param name="action">The action that exercises the model manager.</param>
    private async Task WithTemporaryConfigurationDirectoryAsync(
        Func<string, Task> action)
    {
        var configDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var originalConfigDirectory = Echoglossian.ConfigDirectory;
        Directory.CreateDirectory(configDir);
        Echoglossian.ConfigDirectory = configDir;
        LlmCapabilityCacheManager.Clear();
        var factory = new EchoglossianDbContextRuntimeFactory(configDir);
        await using var coordinator = new PersistenceCoordinator(factory);
        var writer = new LlmCapabilityPersistenceWriter(coordinator);

        try
        {
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }

            LlmCapabilityPersistenceRuntime.Register(writer);
            await writer.PreloadAsync();
            await action(configDir);
        }
        finally
        {
            LlmCapabilityPersistenceRuntime.Unregister(writer);
            LlmCapabilityCacheManager.Clear();
            Echoglossian.ConfigDirectory = originalConfigDirectory;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(configDir, recursive: true);
        }
    }
}
