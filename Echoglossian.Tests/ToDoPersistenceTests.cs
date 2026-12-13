// <copyright file="ToDoPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;
using System.Runtime.CompilerServices;

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.LanguagesHandling;
using Echoglossian.Persistence;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the dedicated ToDo persistence contract.
/// </summary>
public sealed class ToDoPersistenceTests
{
    /// <summary>
    ///     Ensures the dedicated writer inserts one identity row and updates
    ///     that row rather than creating a duplicate.
    /// </summary>
    [Fact]
    public async Task InsertToDoTextData_InsertsThenUpdatesDedicatedRow()
    {
        var configDir = CreateTempConfigDirectory();
        await using var coordinator = new PersistenceCoordinator(
            new EchoglossianDbContextRuntimeFactory(configDir));
        var previousConfigDirectory = PluginEntry.ConfigDirectory;
        PluginEntry.ConfigDirectory = configDir + Path.DirectorySeparatorChar;
        var plugin = CreateFormattingPlugin(new Config
        {
            Lang = 28,
            ChosenTransEngine = 0,
            TranslateAlreadyTranslatedTexts = true,
        });
        AttachCoordinator(plugin, coordinator);
        var originalTexts = JsonConvert.SerializeObject(
            new[] { "Halatali", "Clear the Hall of the Cesti: 0/1" });

        try
        {
            await using (var context = new EchoglossianDbContext(configDir))
            {
                await context.Database.MigrateAsync();
            }

            var row = new ToDoText
            {
                AddonName = "ToDo",
                OriginalTextsAsText = originalTexts,
                OriginalLang = "en",
                TranslatedTextsAsText = JsonConvert.SerializeObject(
                    new[] { "Halatali", "Limpe o Hall of the Cesti: 0/1" }),
                TranslationLang = "pt-BR",
                TranslationEngine = 0,
                GameVersion = "test-version",
                SourceContentHash = "todo-write-hash",
                CreatedDate = DateTime.UtcNow,
                UpdatedDate = DateTime.UtcNow,
            };

            Assert.Equal(
                PersistenceCompletionStatus.Succeeded,
                (await plugin.PersistToDoTextAsync(row)).Status);

            row.Id = 0;
            row.TranslatedTextsAsText = JsonConvert.SerializeObject(
                new[] { "Halatali", "Conclua o Hall of the Cesti: 0/1" });
            Assert.Equal(
                PersistenceCompletionStatus.Succeeded,
                (await plugin.PersistToDoTextAsync(row)).Status);

            await using var verification = new EchoglossianDbContext(configDir);
            var persisted = Assert.Single(await verification.ToDoTexts
                .AsNoTracking()
                .ToListAsync());
            Assert.Equal(row.TranslatedTextsAsText, persisted.TranslatedTextsAsText);
        }
        finally
        {
            PluginEntry.ConfigDirectory = previousConfigDirectory;
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures a ToDo payload reuses its dedicated persisted row.
    /// </summary>
    [Fact]
    public async Task FindToDoText_ReusesExclusiveToDoRow()
    {
        var configDir = CreateTempConfigDirectory();
        await using var coordinator = new PersistenceCoordinator(
            new EchoglossianDbContextRuntimeFactory(configDir));
        var previousConfigDirectory = PluginEntry.ConfigDirectory;
        PluginEntry.ConfigDirectory = configDir + Path.DirectorySeparatorChar;
        var plugin = CreateFormattingPlugin(new Config
        {
            Lang = 28,
            ChosenTransEngine = 0,
            TranslateAlreadyTranslatedTexts = true,
        });

        AttachCoordinator(plugin, coordinator);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
                context.Add(new ToDoText
                {
                    AddonName = "ToDo",
                    OriginalTextsAsText = JsonConvert.SerializeObject(new[] { "Halatali", "Clear the Hall of the Cesti: 0/1", "???" }),
                    OriginalLang = "en",
                    TranslatedTextsAsText = JsonConvert.SerializeObject(new[] { "Halatali", "Limpe o Hall of the Cesti: 0/1", "???" }),
                    TranslationLang = "pt-BR",
                    TranslationEngine = 0,
                    GameVersion = "test-version",
                    SourceContentHash = "todo-hash",
                    CreatedDate = DateTime.UtcNow,
                    UpdatedDate = DateTime.UtcNow,
                });
                context.SaveChanges();
            }

            Assert.NotNull(await plugin.FindToDoTextAsync(new ToDoText
            {
                AddonName = "ToDo",
                OriginalTextsAsText = JsonConvert.SerializeObject(new[] { "Halatali", "Clear the Hall of the Cesti: 0/1", "???" }),
                OriginalLang = "en",
                TranslatedTextsAsText = string.Empty,
                TranslationLang = "pt-BR",
                TranslationEngine = 0,
                GameVersion = "test-version",
                SourceContentHash = "todo-hash",
                CreatedDate = DateTime.UtcNow,
                UpdatedDate = DateTime.UtcNow,
            }));
        }
        finally
        {
            PluginEntry.ConfigDirectory = previousConfigDirectory;
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>Wires an isolated coordinator into the test instance.</summary>
    private static void AttachCoordinator(PluginEntry plugin, PersistenceCoordinator coordinator)
    {
        typeof(PluginEntry).GetField("persistenceCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(plugin, coordinator);
    }

    /// <summary>
    ///     Creates an isolated temporary configuration directory.
    /// </summary>
    /// <returns>The created configuration directory path.</returns>
    private static string CreateTempConfigDirectory()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);
        return configDir;
    }

    /// <summary>
    ///     Creates the minimal plugin instance required by database lookups.
    /// </summary>
    /// <param name="config">The configuration to assign to the plugin.</param>
    /// <returns>The formatting-only plugin instance.</returns>
    private static PluginEntry CreateFormattingPlugin(Config config)
    {
        var plugin = (PluginEntry)RuntimeHelpers.GetUninitializedObject(
            typeof(PluginEntry));
        var languages = new Dictionary<int, LanguageInfo>
        {
            [28] = new LanguageInfo(
                "pt-BR",
                "Portuguese",
                string.Empty,
                string.Empty,
                []),
        };

        SetPrivateField(plugin, "configuration", config);
        SetPrivateField(plugin, "languagesDictionary", languages);
        return plugin;
    }

    /// <summary>
    ///     Sets one private plugin field for an isolated formatting test.
    /// </summary>
    /// <param name="plugin">The plugin instance to update.</param>
    /// <param name="fieldName">The private field name.</param>
    /// <param name="value">The field value.</param>
    private static void SetPrivateField(
        PluginEntry plugin,
        string fieldName,
        object value)
    {
        var field = typeof(PluginEntry).GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(plugin, value);
    }

    /// <summary>
    ///     Deletes an isolated temporary directory when it is no longer used.
    /// </summary>
    /// <param name="path">The directory path to delete.</param>
    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup for temporary SQLite files.
        }
    }
}
