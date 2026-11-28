// <copyright file="StringArrayDataPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers persistence-sensitive <see cref="StringArrayDatas" /> behavior so
///     the canonical DB-first contract can evolve additively without losing the
///     structured payload fields needed by future schema-driven runtimes.
/// </summary>
public class StringArrayDataPersistenceTests
{
    /// <summary>
    ///     Ensures the canonical structured payload fields round-trip through
    ///     the EF migration schema.
    /// </summary>
    [Fact]
    public void StringArrayDatas_PersistsCanonicalPayloadFields()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var row = new StringArrayDatas(
                type: "Hud",
                size: 3,
                rawData: [0x01, 0x02, 0x03],
                formattedRawData: null,
                originalLang: "en",
                originalStrings: "{\"0\":\"Duty List\"}",
                translationLang: "pt",
                translatedStrings: "{\"0\":\"Lista de Missões\"}",
                translatedStringsWithPayloads: null,
                translationEngine: 0,
                gameVersion: "7.3",
                createdAt: DateTime.UtcNow,
                updatedAt: DateTime.UtcNow)
            {
                ContextKey = "Hud:DutyList",
                SchemaVersion = 1,
                SourceContentHash = "hash-123",
                OriginalStructuredPayload = "{\"slots\":{\"0\":\"Duty List\"}}",
                TranslatedStructuredPayload = "{\"slots\":{\"0\":\"Lista de Missões\"}}",
            };

            using (var context = new EchoglossianDbContext(configDir))
            {
                context.StringArrayDatas.Add(row);
                context.SaveChanges();
            }

            using var validationContext = new EchoglossianDbContext(configDir);
            var saved = Assert.Single(validationContext.StringArrayDatas);

            Assert.Equal("Hud:DutyList", saved.ContextKey);
            Assert.Equal(1, saved.SchemaVersion);
            Assert.Equal("hash-123", saved.SourceContentHash);
            Assert.Equal(
                "{\"slots\":{\"0\":\"Duty List\"}}",
                saved.OriginalStructuredPayload);
            Assert.Equal(
                "{\"slots\":{\"0\":\"Lista de Missões\"}}",
                saved.TranslatedStructuredPayload);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures different canonical contexts for the same string-array type
    ///     are preserved as distinct rows.
    /// </summary>
    [Fact]
    public async Task InsertStringArrayData_PreservesDistinctCanonicalContexts()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var first = CreateCanonicalRow(
                type: "Character",
                contextKey: "Character:Profile",
                sourceHash: "hash-a",
                translatedPayload: "{\"slots\":{\"0\":\"Perfil\"}}");
            var second = CreateCanonicalRow(
                type: "Character",
                contextKey: "Character:Status",
                sourceHash: "hash-b",
                translatedPayload: "{\"slots\":{\"0\":\"Status\"}}");

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, first);
            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, second);

            using var validationContext = new EchoglossianDbContext(configDir);
            var rows = validationContext.StringArrayDatas
                .Where(row =>
                    row.Type == "Character" &&
                    row.TranslationLang == "pt" &&
                    row.TranslationEngine == 0 &&
                    row.GameVersion == "7.3")
                .OrderBy(row => row.ContextKey)
                .ToList();

            Assert.Equal(2, rows.Count);
            Assert.Equal("Character:Profile", rows[0].ContextKey);
            Assert.Equal("Character:Status", rows[1].ContextKey);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an exact canonical match updates the existing row instead of
    ///     inserting a duplicate.
    /// </summary>
    [Fact]
    public async Task InsertStringArrayData_UpdatesExactCanonicalMatch()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var original = CreateCanonicalRow(
                type: "MainCommand",
                contextKey: "MainCommand:Root",
                sourceHash: "hash-root",
                translatedPayload: "{\"slots\":{\"0\":\"Menu Principal\"}}");
            var updated = CreateCanonicalRow(
                type: "MainCommand",
                contextKey: "MainCommand:Root",
                sourceHash: "hash-root",
                translatedPayload: "{\"slots\":{\"0\":\"Comando Principal\"}}");

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, original);
            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, updated);

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.StringArrayDatas);

            Assert.Equal("MainCommand:Root", row.ContextKey);
            Assert.Equal(
                "{\"slots\":{\"0\":\"Comando Principal\"}}",
                row.TranslatedStructuredPayload);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures a version-agnostic canonical row is reused when the runtime
    ///     later supplies a concrete game version for the same payload.
    /// </summary>
    [Fact]
    public async Task InsertStringArrayData_ReusesVersionAgnosticCanonicalMatch()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var original = CreateCanonicalRow(
                type: "MainCommand",
                contextKey: "MainCommand:Root",
                sourceHash: "hash-root",
                translatedPayload: "{\"slots\":{\"0\":\"Menu Principal\"}}");
            original.GameVersion = null;

            var updated = CreateCanonicalRow(
                type: "MainCommand",
                contextKey: "MainCommand:Root",
                sourceHash: "hash-root",
                translatedPayload: "{\"slots\":{\"0\":\"Comando Principal\"}}");

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, original);
            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, updated);

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.StringArrayDatas);

            Assert.Null(row.GameVersion);
            Assert.Equal(
                "{\"slots\":{\"0\":\"Comando Principal\"}}",
                row.TranslatedStructuredPayload);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures canonical rows with identical content identity remain
    ///     separated by normalized source language.
    /// </summary>
    [Fact]
    public async Task InsertStringArrayData_PreservesDistinctCanonicalSources()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var english = CreateCanonicalRow(
                "MainCommand",
                "MainCommand:Root",
                "same-hash",
                "{\"slots\":{\"0\":\"English translation\"}}",
                originalLang: "en");
            var german = CreateCanonicalRow(
                "MainCommand",
                "MainCommand:Root",
                "same-hash",
                "{\"slots\":{\"0\":\"German translation\"}}",
                originalLang: "de");

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, english);
            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, german);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.StringArrayDatas.Count());

            var englishMatch = await StringArrayDataPersistenceHelper.FindStringArrayDataAsync(
                configDir,
                english);
            var germanMatch = await StringArrayDataPersistenceHelper.FindStringArrayDataAsync(
                configDir,
                german);
            Assert.Equal("en", englishMatch?.OriginalLang);
            Assert.Equal("de", germanMatch?.OriginalLang);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures canonical identity cannot be persisted or read without a
    ///     source language.
    /// </summary>
    [Fact]
    public async Task CanonicalStringArrayData_RejectsMissingSourceLanguage()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var row = CreateCanonicalRow(
                "MainCommand",
                "MainCommand:Root",
                "same-hash",
                "{\"slots\":{\"0\":\"Translation\"}}");
            row.OriginalLang = null;

            Assert.Equal(
                "Invalid data.",
                await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(
                    configDir,
                    row));
            Assert.Null(await StringArrayDataPersistenceHelper.FindStringArrayDataAsync(
                configDir,
                row));

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Empty(validationContext.StringArrayDatas);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures canonical StringArrayData fallback reads honor the requested
    ///     engine reuse policy while writes retain exact-engine history.
    /// </summary>
    [Fact]
    public async Task CanonicalStringArrayData_AppliesEngineReusePolicy()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var stored = CreateCanonicalRow(
                "MainCommand",
                "MainCommand:Root",
                "same-hash",
                "{\"slots\":{\"0\":\"Translation\"}}",
                translationEngine: 7);
            var probe = CreateCanonicalRow(
                "MainCommand",
                "MainCommand:Root",
                "same-hash",
                "{\"slots\":{\"0\":\"Translation\"}}",
                translationEngine: 0);
            var compatibleScope = new TranslationReuseScope("en", "pt", 0, false);
            var strictScope = new TranslationReuseScope("en", "pt", 0, true);

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, stored);

            Assert.Equal(
                7,
                (await StringArrayDataPersistenceHelper.FindStringArrayDataAsync(
                    configDir,
                    probe,
                    compatibleScope))?.TranslationEngine);
            Assert.Null(await StringArrayDataPersistenceHelper.FindStringArrayDataAsync(
                configDir,
                probe,
                strictScope));

            await StringArrayDataPersistenceHelper.InsertStringArrayDataAsync(configDir, probe);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.StringArrayDatas.Count());
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Creates a canonical string-array row for persistence tests.
    /// </summary>
    /// <param name="type">The string-array type.</param>
    /// <param name="contextKey">The canonical context key.</param>
    /// <param name="sourceHash">The stable source-content hash.</param>
    /// <param name="translatedPayload">The translated structured payload.</param>
    /// <param name="translationEngine">The translation-engine identity.</param>
    /// <returns>The canonical row.</returns>
    private static StringArrayDatas CreateCanonicalRow(
        string type,
        string contextKey,
        string sourceHash,
        string translatedPayload,
        string originalLang = "en",
        int? translationEngine = 0)
    {
        return new StringArrayDatas(
            type: type,
            size: 1,
            rawData: [0x01, 0x02],
            formattedRawData: "0102",
            originalLang: originalLang,
            originalStrings: "{\"0\":\"Profile\"}",
            translationLang: "pt",
            translatedStrings: "{\"0\":\"Perfil\"}",
            translatedStringsWithPayloads: null,
            translationEngine: translationEngine,
            gameVersion: "7.3",
            createdAt: DateTime.UtcNow,
            updatedAt: DateTime.UtcNow)
        {
            ContextKey = contextKey,
            SchemaVersion = 1,
            SourceContentHash = sourceHash,
            OriginalStructuredPayload = "{\"slots\":{\"0\":\"Profile\"}}",
            TranslatedStructuredPayload = translatedPayload,
        };
    }

    /// <summary>
    ///     Deletes a temporary test directory when possible.
    /// </summary>
    /// <param name="path">The path to delete.</param>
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
        catch (IOException)
        {
            // Best effort cleanup for transient SQLite file locks during tests.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort cleanup for transient SQLite file locks during tests.
        }
    }
}
