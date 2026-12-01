// <copyright file="MainCommandTextPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Covers persistence-sensitive MainCommand sheet behavior so the
///     sheet-backed canonical lookup stays stable while `_MainCommand` remains
///     on its working `GameWindow` runtime.
/// </summary>
public class MainCommandTextPersistenceTests
{
    /// <summary>
    ///     Ensures an untranslated regional target alias cannot replace a
    ///     complete reference-text translation already cached for the same
    ///     effective target language.
    /// </summary>
    [Fact]
    public void ReferenceTextCache_UpdateIncompleteTargetAlias_PreservesCompleteTranslation()
    {
        ReferenceTextCacheRegistry.MainCommandTexts.Clear();

        try
        {
            var originalPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var translatedPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
                TranslatedName = "Acoes e Caracteristicas",
                TranslatedDescription =
                    "Abre a janela de acoes e caracteristicas.",
            };

            ReferenceTextCacheRegistry.MainCommandTexts.Update(
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            ReferenceTextCacheRegistry.MainCommandTexts.Update(
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            var found = ReferenceTextCacheRegistry.MainCommandTexts
                .TryFindTranslatedText(
                    new TranslationReuseScope("en", "pt-BR", 0, true),
                    "7.3",
                    "Actions & Traits",
                    out var translatedText);

            Assert.True(found);
            Assert.Equal("Acoes e Caracteristicas", translatedText);
        }
        finally
        {
            ReferenceTextCacheRegistry.MainCommandTexts.Clear();
        }
    }

    /// <summary>
    ///     Ensures normalized target aliases update one canonical reference
    ///     row without erasing its completed translation.
    /// </summary>
    [Fact]
    public void InsertMainCommandText_ReusesCompatibleTargetAlias()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var translatedPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
                TranslatedName = "Acoes e Caracteristicas",
                TranslatedDescription =
                    "Abre a janela de acoes e caracteristicas.",
            };

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload),
                static context => context.MainCommandTexts);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload),
                static context => context.MainCommandTexts);

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.MainCommandTexts);
            Assert.Equal("Acoes e Caracteristicas", row.TranslatedName);
            Assert.Equal(
                "Abre a janela de acoes e caracteristicas.",
                row.TranslatedDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures negative sheet sentinels do not overflow persisted
    ///     <c>MainCommand.SortID</c> metadata.
    /// </summary>
    [Fact]
    public void NormalizeMainCommandSortId_ReturnsNullForNegativeSentinel()
    {
        Assert.Null(Echoglossian.NormalizeMainCommandSortId(-1));
        Assert.Equal((uint)0, Echoglossian.NormalizeMainCommandSortId(0));
        Assert.Equal((uint)40, Echoglossian.NormalizeMainCommandSortId(40));
    }

    /// <summary>
    ///     Ensures the runtime only persists positive <c>MainCommand.Unknown0</c>
    ///     values, matching the client-side usage contract.
    /// </summary>
    [Fact]
    public void NormalizeMainCommandUnknown0_ReturnsNullForZeroSentinel()
    {
        Assert.Null(Echoglossian.NormalizeMainCommandUnknown0(0));
        Assert.Equal((uint)9, Echoglossian.NormalizeMainCommandUnknown0(9));
    }

    /// <summary>
    ///     Ensures one exact MainCommand canonical match updates in place while
    ///     preserving sheet metadata.
    /// </summary>
    [Fact]
    public void InsertMainCommandText_UpdatesExactCanonicalMatchAndPreservesMetadata()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var firstTranslatedPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
                TranslatedName = "Acoes e Caracteristicas",
            };
            var updatedTranslatedPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
                TranslatedName = "Acoes e Caracteristicas",
                TranslatedDescription =
                    "Abre a janela de acoes e caracteristicas.",
            };

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    firstTranslatedPayload),
                static context => context.MainCommandTexts);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedTranslatedPayload),
                static context => context.MainCommandTexts);

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.MainCommandTexts);

            Assert.Equal((uint)12, row.MainCommandId);
            Assert.Equal((uint)1234, row.IconId);
            Assert.Equal((uint)7, row.CategoryId);
            Assert.Equal((uint)3, row.MainCommandCategoryId);
            Assert.Equal((uint)9, row.Unknown0);
            Assert.Equal((uint)40, row.SortId);
            Assert.Equal(
                "Acoes e Caracteristicas",
                row.TranslatedName);
            Assert.Equal(
                "Abre a janela de acoes e caracteristicas.",
                row.TranslatedDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures distinct MainCommand metadata variants for the same row id
    ///     are preserved when the source hash differs.
    /// </summary>
    [Fact]
    public void InsertMainCommandText_PreservesDistinctMetadataSensitiveHashes()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var firstPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var secondPayload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 8,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    firstPayload),
                static context => context.MainCommandTexts);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                CreateCanonicalMainCommandTextRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    secondPayload),
                static context => context.MainCommandTexts);

            using var validationContext = new EchoglossianDbContext(configDir);
            var rows = validationContext.MainCommandTexts
                .Where(row => row.ReferenceId == 12)
                .ToList();

            Assert.Equal(2, rows.Count);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures identical MainCommand canonical identity cannot update or
    ///     read across distinct source languages.
    /// </summary>
    [Fact]
    public void MainCommandTextPersistence_PreservesDistinctSourceLanguages()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var payload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var english = CreateCanonicalMainCommandTextRow(
                "en", "pt", 0, "7.3", payload);
            var german = CreateCanonicalMainCommandTextRow(
                "de", "pt", 0, "7.3", payload);

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                english,
                static context => context.MainCommandTexts);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                german,
                static context => context.MainCommandTexts);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.MainCommandTexts.Count());

            var englishMatch = ReferenceTextPersistenceHelper.FindReferenceText(
                configDir,
                english,
                static context => context.MainCommandTexts);
            var germanMatch = ReferenceTextPersistenceHelper.FindReferenceText(
                configDir,
                german,
                static context => context.MainCommandTexts);
            Assert.Equal("en", englishMatch?.OriginalLang);
            Assert.Equal("de", germanMatch?.OriginalLang);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures reference-text fallback reads honor the requested engine
    ///     reuse policy while writes retain exact-engine history.
    /// </summary>
    [Fact]
    public void MainCommandTextPersistence_AppliesEngineReusePolicy()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var payload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var stored = CreateCanonicalMainCommandTextRow(
                "en", "pt", 7, "7.3", payload);
            var probe = CreateCanonicalMainCommandTextRow(
                "en", "pt", 0, "7.3", payload);
            var compatibleScope = new TranslationReuseScope("en", "pt", 0, false);
            var strictScope = new TranslationReuseScope("en", "pt", 0, true);

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                stored,
                static context => context.MainCommandTexts);

            Assert.Equal(
                7,
                ReferenceTextPersistenceHelper.FindReferenceText(
                    configDir,
                    probe,
                    compatibleScope,
                    static context => context.MainCommandTexts)?.TranslationEngine);
            Assert.Null(ReferenceTextPersistenceHelper.FindReferenceText(
                configDir,
                probe,
                strictScope,
                static context => context.MainCommandTexts));

            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                probe,
                static context => context.MainCommandTexts);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.MainCommandTexts.Count());
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures the live reference-text fallback passes its configured
    ///     engine reuse policy through to persistence.
    /// </summary>
    [Fact]
    public void LiveReferenceTextFallback_CompatiblePolicyReusesDifferentEngineRow()
    {
        var configDir = CreateTempConfigDir();
        var previousConfigDirectory = PluginEntry.ConfigDirectory;
        PluginEntry.ConfigDirectory = configDir + Path.DirectorySeparatorChar;
        ReferenceTextCacheRegistry.MainCommandTexts.Clear();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var payload = new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            };
            var stored = CreateCanonicalMainCommandTextRow(
                "en", "pt", 7, "7.3", payload);
            var probe = CreateCanonicalMainCommandTextRow(
                "en", "pt", 0, "7.3", payload);
            ReferenceTextPersistenceHelper.InsertReferenceText(
                configDir,
                stored,
                static context => context.MainCommandTexts);

            var plugin = (PluginEntry)RuntimeHelpers.GetUninitializedObject(
                typeof(PluginEntry));
            var configurationField = typeof(PluginEntry).GetField(
                "configuration",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(configurationField);
            configurationField.SetValue(plugin, new Config
            {
                TranslateAlreadyTranslatedTexts = false,
            });
            var findMethod = typeof(PluginEntry).GetMethods(
                    BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(method =>
                    method.Name == "FindReferenceText" &&
                    method.IsGenericMethodDefinition &&
                    method.GetParameters().Length == 3)
                .MakeGenericMethod(typeof(MainCommandText));
            Func<EchoglossianDbContext, DbSet<MainCommandText>> setSelector =
                static context => context.MainCommandTexts;

            var row = Assert.IsType<MainCommandText>(findMethod.Invoke(
                plugin,
                [probe, ReferenceTextCacheRegistry.MainCommandTexts, setSelector]));

            Assert.Equal(7, row.TranslationEngine);
        }
        finally
        {
            ReferenceTextCacheRegistry.MainCommandTexts.Clear();
            PluginEntry.ConfigDirectory = previousConfigDirectory;
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures the specific MainCommand cache resolves exact translated and
    ///     canonical original text lookups.
    /// </summary>
    [Fact]
    public void MainCommandCacheStore_ResolvesForwardAndReverseLookups()
    {
        var cache = new ReferenceTextCacheStore<MainCommandText>(
            "MainCommandTextTestCache");
        var row = CreateCanonicalMainCommandTextRow(
            "en",
            "pt",
            0,
            "7.3",
            new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
            },
            new ReferenceTextCanonicalPayload
            {
                ReferenceId = 12,
                IconId = 1234,
                CategoryId = 7,
                MainCommandCategoryId = 3,
                Unknown0 = 9,
                SortId = 40,
                Name = "Actions & Traits",
                Description = "Open the actions and traits window.",
                TranslatedName = "Acoes e Caracteristicas",
                TranslatedDescription =
                    "Abre a janela de acoes e caracteristicas.",
            });

        cache.Update(row);
        var scope = new TranslationReuseScope("en", "pt", 0, true);
        var regionalScope = new TranslationReuseScope("en", "pt-BR", 0, true);

        Assert.True(
            cache.TryFindTranslatedText(
                scope,
                "7.3",
                "Actions & Traits",
                out var translatedText));
        Assert.Equal("Acoes e Caracteristicas", translatedText);

        Assert.True(
            cache.TryFindOriginalText(
                scope,
                "7.3",
                "Acoes e Caracteristicas",
                out var originalText));
        Assert.Equal("Actions & Traits", originalText);

        Assert.True(
            cache.TryFindTranslatedText(
                regionalScope,
                "7.3",
                "Actions & Traits",
                out var translatedRegionalText));
        Assert.Equal("Acoes e Caracteristicas", translatedRegionalText);

        Assert.True(
            cache.TryFindOriginalText(
                regionalScope,
                "7.3",
                "Acoes e Caracteristicas",
                out var originalRegionalText));
        Assert.Equal("Actions & Traits", originalRegionalText);
    }

    /// <summary>
    ///     Creates one canonical MainCommand row using the runtime's
    ///     metadata-sensitive hash semantics.
    /// </summary>
    /// <param name="originalLang">The language of the original payload.</param>
    /// <param name="translationLang">The target translation language.</param>
    /// <param name="translationEngine">The translation-engine identifier.</param>
    /// <param name="gameVersion">The game version associated with the payload.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated canonical payload, if any.</param>
    /// <returns>The canonical MainCommand row.</returns>
    private static MainCommandText CreateCanonicalMainCommandTextRow(
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        ReferenceTextCanonicalPayload originalPayload,
        ReferenceTextCanonicalPayload? translatedPayload = null)
    {
        var row = ReferenceTextPersistenceHelper.CreateCanonicalRow<MainCommandText>(
            originalLang,
            translationLang,
            translationEngine,
            gameVersion,
            originalPayload,
            translatedPayload);
        row.IconId = originalPayload.IconId;
        row.CategoryId = originalPayload.CategoryId;
        row.MainCommandCategoryId = originalPayload.MainCommandCategoryId;
        row.Unknown0 = originalPayload.Unknown0;
        row.SortId = originalPayload.SortId;
        row.SortOrder = originalPayload.SortOrder;
        row.SourceContentHash = ComputeMainCommandSourceContentHash(
            originalPayload);
        return row;
    }

    /// <summary>
    ///     Computes the metadata-sensitive MainCommand source hash.
    /// </summary>
    /// <param name="payload">The canonical source payload.</param>
    /// <returns>The stable source hash.</returns>
    private static string ComputeMainCommandSourceContentHash(
        ReferenceTextCanonicalPayload payload)
    {
        var builder = new StringBuilder();
        builder.Append(payload.SchemaVersion)
            .Append('|')
            .Append(payload.ReferenceId)
            .Append('|')
            .Append(payload.IconId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.CategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.MainCommandCategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Unknown0?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.SortId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.SortOrder?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Name)
            .Append('|')
            .Append(payload.Description ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes);
    }

    /// <summary>
    ///     Creates one temporary plugin config directory for SQLite tests.
    /// </summary>
    /// <returns>The temp directory path.</returns>
    private static string CreateTempConfigDir()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "EchoglossianTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>
    ///     Deletes one temporary test directory when it still exists.
    /// </summary>
    /// <param name="directory">The directory to delete.</param>
    private static void TryDeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
