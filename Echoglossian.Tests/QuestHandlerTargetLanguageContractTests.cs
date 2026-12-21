// <copyright file="QuestHandlerTargetLanguageContractTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO;

using Echoglossian.LanguagesHandling;
using Echoglossian.NativeUI.AddonHandlers.Quest;
using Echoglossian.NativeUI.Helpers;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Verifies quest-family consumers project canonical <see cref="QuestPlate" />
///     rows with the normalized configured target language instead of raw
///     provider aliases.
/// </summary>
public sealed class QuestHandlerTargetLanguageContractTests
{
    /// <summary>
    ///     Ensures ToDoList projects canonical quest lookups with the
    ///     normalized configured target language.
    /// </summary>
    [Fact]
    public void ToDoList_uses_normalized_configured_target_language_for_canonical_quest_lookup()
    {
        AssertCanonicalQuestProjectionUsesNormalizedTargetLanguage(
            Path.Combine(
                "NativeUI",
                "AddonHandlers",
                "Quest",
                "ToDoListHandler.cs"));
    }

    /// <summary>
    ///     Ensures ScenarioTree projects canonical quest lookups with the
    ///     normalized configured target language.
    /// </summary>
    [Fact]
    public void ScenarioTree_uses_normalized_configured_target_language_for_canonical_quest_lookup()
    {
        var previousManager = PluginEntry.DManager;
        var previousLanguages = PluginEntry.LangDict;
        try
        {
            PluginEntry.DManager = QuestAddonHandlerLifecycleTests.CreateDataManager();
            PluginEntry.LangDict = new Dictionary<int, LanguageInfo>
            {
                [28] = new("pt", "Portuguese", string.Empty, string.Empty, []),
            };
            var progress = new QuestProgressSnapshot(
                69966, 3, "A Past, Not Yet Come to Pass", "quest/044/AktKme112_04430", [],
                [new QuestProgressEntry(default, default, "SEQ_00", "The current summary.")], [], "source-hash");
            var row = QuestCanonicalData.Create(progress, "test-version")
                .ToQuestPlate("en", "pt-BR", 4, DateTime.UtcNow);
            row.TranslatedQuestName = "Um passado que ainda não se concretizou.";
            var cache = new QuestPlateRuntimeCache();
            var scope = new TranslationReuseScope("en", "pt-BR", 4, true);
            Assert.True(cache.Publish(QuestPlateRuntimeCache.CreateKey(row, scope), cache.Generation, row));

            var dependencies = QuestAddonHandlerLifecycleTests.CreateDependencies(
                findQuestPlateCacheFirst: (probe, source) =>
                {
                    Assert.Equal("en", source.PersistenceCode);
                    Assert.Equal("pt-BR", probe.TranslationLang);
                    Assert.Equal(4, probe.TranslationEngine);
                    return cache.TryGet(probe, scope, out var cached) ? cached : null;
                });
            dependencies.Config.Lang = 28;
            dependencies.Config.ChosenTransEngine = 4;
            var handler = new ScenarioTreeHandler(dependencies);
            var language = new SourceClientLanguage("en", "en");

            var result = handler.FindScenarioTreeQuestPlate(progress, language);

            Assert.Equal("Um passado que ainda não se concretizou.", result?.TranslatedQuestName);
            Assert.Null(handler.FindScenarioTreeQuestPlate(progress with { QuestId = 69967 }, language));
            Assert.Null(handler.FindScenarioTreeQuestPlate(progress with { ContentHash = "changed" }, language));
        }
        finally
        {
            PluginEntry.LangDict = previousLanguages;
            PluginEntry.DManager = previousManager;
        }
    }

    /// <summary>
    ///     Verifies one quest handler source file keeps canonical quest
    ///     projection on the normalized configured target language.
    /// </summary>
    /// <param name="relativePath">The handler source path relative to repo root.</param>
    private static void AssertCanonicalQuestProjectionUsesNormalizedTargetLanguage(
        string relativePath)
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(root.FullName, relativePath));
        var toQuestPlateCall = source.IndexOf(
            "var questPlate = questCanonicalData.ToQuestPlate(",
            StringComparison.Ordinal);

        Assert.True(toQuestPlateCall >= 0);

        var findQuestPlateCall = source.IndexOf(
            "this.FindQuestPlateCacheFirst(",
            toQuestPlateCall,
            StringComparison.Ordinal);
        if (findQuestPlateCall < 0)
        {
            findQuestPlateCall = source.IndexOf(
                "this.FindQuestPlate(questPlate);",
                toQuestPlateCall,
                StringComparison.Ordinal);
        }

        Assert.True(findQuestPlateCall > toQuestPlateCall);

        var snippet = source.Substring(
            toQuestPlateCall,
            findQuestPlateCall - toQuestPlateCall);

        Assert.Contains(
            "RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(this.Config.Lang)",
            snippet);
        Assert.DoesNotContain("LangDict[LanguageInt].Code", snippet);
    }

    /// <summary>
    ///     Finds the repository root from the test output directory.
    /// </summary>
    /// <returns>The repository root directory.</returns>
    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }
}
