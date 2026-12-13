// <copyright file="LlmCapabilityPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;
using Echoglossian.Translators.Capabilities;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers persistence and in-memory hydration of LLM capability overlays.
/// </summary>
[Collection(CapabilityRuntimeCollection.Name)]
public class LlmCapabilityPersistenceTests
{
    /// <summary>
    ///     Ensures an exact-model capability rule survives persistence and is
    ///     available through the DB-free runtime cache.
    /// </summary>
    [Fact]
    public async Task UpsertRule_ThenReload_PreservesExactModelLookup()
    {
        var configDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(configDir);
            await using var coordinator = new PersistenceCoordinator(factory);
            var writer = new LlmCapabilityPersistenceWriter(coordinator);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }

            await writer.PreloadAsync();
            var rule = LlmModelCapabilityRule.CreateExactModel(
                "ChatGPT",
                "OpenAI",
                "https://api.openai.com/v1",
                "gpt-5.6-terra",
                LlmCapabilityParameterName.Temperature,
                LlmCapabilitySupportState.Unsupported,
                omitWhenDefaultOnly: true,
                source: "Observed400",
                reason: "provider rejected non-default temperature");
            (await writer.PersistRulesAsync([rule])).Status.Should().Be(
                PersistenceCompletionStatus.Succeeded);
            writer.TryRecordObservation(
                new LlmModelCapabilityObservation
                {
                    Engine = "ChatGPT",
                    ProviderScope = "OpenAI",
                    EndpointScope = "https://api.openai.com/v1",
                    ModelId = "gpt-5.6-terra",
                    ParameterName = "Temperature",
                    StatusCode = 400,
                    ProviderErrorCode = "unsupported_parameter",
                    MessageExcerpt = "temperature is unsupported",
                },
                out var observationCompletion);
            (await observationCompletion).Status.Should().Be(
                PersistenceCompletionStatus.Succeeded);

            LlmCapabilityCacheManager.Clear();
            await writer.PreloadAsync();

            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should()
                .ContainSingle(rule => rule.MatchValue == "gpt-5.6-terra");
            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should()
                .NotBeOfType<List<LlmCapabilityRuleDefinition>>();

            await using (var context = await factory.CreateDbContextAsync())
            {
                (await context.LlmModelCapabilityObservations.ToListAsync())
                    .Should()
                    .ContainSingle();
            }

            writer.DisablePublication();
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(configDir, recursive: true);
        }
    }
}
