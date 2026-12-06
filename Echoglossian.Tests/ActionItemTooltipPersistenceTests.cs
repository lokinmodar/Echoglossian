// <copyright file="ActionItemTooltipPersistenceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;

using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers persistence-sensitive action/item tooltip behavior so canonical
///     tooltip rows can evolve without losing DB-first lookup semantics.
/// </summary>
public class ActionItemTooltipPersistenceTests
{
    /// <summary>
    ///     Ensures an untranslated regional target alias cannot replace a
    ///     complete canonical action translation already cached for the same
    ///     effective target language.
    /// </summary>
    [Fact]
    public void ActionTooltipCache_UpdateIncompleteTargetAlias_PreservesCompleteTranslation()
    {
        ActionTooltipCacheManager.Clear();

        try
        {
            var originalPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15989,
                IconId = 1,
                Name = "Cascade",
                Description = "Delivers an attack.",
            };
            var translatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15989,
                IconId = 1,
                Name = "Cascade",
                Description = "Delivers an attack.",
                TranslatedName = "Cascata",
                TranslatedDescription = "Executa um ataque.",
            };

            ActionTooltipCacheManager.Update(
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            ActionTooltipCacheManager.Update(
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            var found = ActionTooltipCacheManager.TryFindTranslatedText(
                new TranslationReuseScope("en", "pt-BR", 0, true),
                "7.3",
                "Cascade",
                out var translatedText);

            Assert.True(found);
            Assert.Equal("Cascata", translatedText);
        }
        finally
        {
            ActionTooltipCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures normalized target aliases update one canonical action row
    ///     without erasing its completed translation.
    /// </summary>
    [Fact]
    public async Task InsertActionTooltip_ReusesCompatibleTargetAlias()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15989,
                IconId = 1,
                Name = "Cascade",
                Description = "Delivers an attack.",
            };
            var translatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15989,
                IconId = 1,
                Name = "Cascade",
                Description = "Delivers an attack.",
                TranslatedName = "Cascata",
                TranslatedDescription = "Executa um ataque.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ActionTooltip);
            Assert.Equal("Cascata", row.TranslatedActionName);
            Assert.Equal(
                "Executa um ataque.",
                row.TranslatedActionDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an untranslated regional target alias cannot replace a
    ///     complete canonical item translation already cached for the same
    ///     effective target language.
    /// </summary>
    [Fact]
    public void ItemTooltipCache_UpdateIncompleteTargetAlias_PreservesCompleteTranslation()
    {
        ItemTooltipCacheManager.Clear();

        try
        {
            var originalPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var translatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
                TranslatedDescription = "Um vegetal folhoso.",
            };
            var completeRow = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en",
                "pt",
                0,
                "7.3",
                originalPayload,
                translatedPayload);

            ItemTooltipCacheManager.Update(completeRow);
            ItemTooltipCacheManager.Update(
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            var row = ItemTooltipCacheManager.TryFindCanonicalMatch(
                originalPayload.ItemId,
                new TranslationReuseScope("en", "pt-BR", 0, true),
                "7.3",
                completeRow.SourceContentHash!);

            Assert.NotNull(row);
            Assert.Equal("Verduras de Gysahl", row.TranslatedItemName);
            Assert.Equal("Um vegetal folhoso.", row.TranslatedItemDescription);
        }
        finally
        {
            ItemTooltipCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures normalized target aliases update one canonical item row
    ///     without erasing its completed translation.
    /// </summary>
    [Fact]
    public async Task InsertItemTooltip_ReusesCompatibleTargetAlias()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var translatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
                TranslatedDescription = "Um vegetal folhoso.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ItemTooltip);
            Assert.Equal("Verduras de Gysahl", row.TranslatedItemName);
            Assert.Equal("Um vegetal folhoso.", row.TranslatedItemDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an untranslated regional target alias cannot replace a
    ///     complete canonical trait translation already cached for the same
    ///     effective target language.
    /// </summary>
    [Fact]
    public void TraitCache_UpdateIncompleteTargetAlias_PreservesCompleteTranslation()
    {
        TraitCacheManager.Clear();

        try
        {
            var originalPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
            };
            var translatedPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
                TranslatedName = "Moinho Aprimorado",
                TranslatedDescription = "Aprimora o Moinho.",
            };
            var completeRow = TraitPersistenceHelper.CreateCanonicalRow(
                "en",
                "pt",
                0,
                "7.3",
                originalPayload,
                translatedPayload);

            TraitCacheManager.Update(completeRow);
            TraitCacheManager.Update(
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            var row = TraitCacheManager.TryFindCanonicalMatch(
                originalPayload.TraitId,
                new TranslationReuseScope("en", "pt-BR", 0, true),
                "7.3",
                completeRow.SourceContentHash!);

            Assert.NotNull(row);
            Assert.Equal("Moinho Aprimorado", row.TranslatedTraitName);
            Assert.Equal("Aprimora o Moinho.", row.TranslatedTraitDescription);
        }
        finally
        {
            TraitCacheManager.Clear();
        }
    }

    /// <summary>
    ///     Ensures normalized target aliases update one canonical trait row
    ///     without erasing its completed translation.
    /// </summary>
    [Fact]
    public async Task InsertTrait_ReusesCompatibleTargetAlias()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
            };
            var translatedPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
                TranslatedName = "Moinho Aprimorado",
                TranslatedDescription = "Aprimora o Moinho.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt-BR",
                    0,
                    "7.3",
                    originalPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.Traits);
            Assert.Equal("Moinho Aprimorado", row.TranslatedTraitName);
            Assert.Equal("Aprimora o Moinho.", row.TranslatedTraitDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures distinct action variants for the same action id are preserved
    ///     when their source payload hash differs.
    /// </summary>
    [Fact]
    public async Task InsertActionTooltip_PreservesDistinctSourceHashes()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var firstPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Original description A",
            };
            var secondPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Original description B",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    firstPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    secondPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var rows = validationContext.ActionTooltip
                .Where(row => row.ActionId == 15998)
                .ToList();

            Assert.Equal(2, rows.Count);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an exact action canonical match updates in place.
    /// </summary>
    [Fact]
    public async Task InsertActionTooltip_UpdatesExactCanonicalMatch()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
            };
            var translatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
                TranslatedName = "Passo Técnico",
            };
            var updatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
                TranslatedName = "Passo Técnico",
                TranslatedDescription = "Comece a dançar.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ActionTooltip);

            Assert.Equal("Passo Técnico", row.TranslatedActionName);
            Assert.Equal("Comece a dançar.", row.TranslatedActionDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures a version-agnostic action-tooltip row is reused when a
    ///     later write includes the current game version.
    /// </summary>
    [Fact]
    public async Task InsertActionTooltip_ReusesVersionAgnosticCanonicalMatch()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
            };
            var translatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
                TranslatedName = "Passo Técnico",
            };
            var updatedPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
                TranslatedName = "Passo Técnico",
                TranslatedDescription = "Comece a dançar.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    null,
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ActionTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ActionTooltip);

            Assert.Null(row.GameVersion);
            Assert.Equal("Comece a dançar.", row.TranslatedActionDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures unresolved sheet sentinels do not leak into persisted action
    ///     tooltip identity, source hashes, or canonical payload JSON.
    /// </summary>
    [Fact]
    public void CreateCanonicalRow_ActionTooltip_NormalizesInvalidSheetIdentity()
    {
        var originalPayload = new ActionTooltipCanonicalPayload
        {
            ActionId = 7535,
            IconId = 806,
            ActionCategoryId = 4,
            ClassJobId = uint.MaxValue,
            ClassJobCategoryId = 113,
            Name = "Reprisal",
            Description = "Reduces damage dealt by nearby enemies by 10%.",
        };
        var normalizedPayload = new ActionTooltipCanonicalPayload
        {
            ActionId = 7535,
            IconId = 806,
            ActionCategoryId = 4,
            ClassJobId = 0,
            ClassJobCategoryId = 113,
            Name = "Reprisal",
            Description = "Reduces damage dealt by nearby enemies by 10%.",
        };

        var row = ActionTooltipPersistenceHelper.CreateCanonicalRow(
            "en",
            "pt",
            0,
            "7.3",
            originalPayload);
        var serializedPayload = Assert.IsType<ActionTooltipCanonicalPayload>(
            ActionTooltipCanonicalPayload.Deserialize(row.CanonicalPayloadAsText));

        Assert.Equal((uint)0, row.ClassJobId);
        Assert.Equal((uint)0, serializedPayload.ClassJobId);
        Assert.Equal(
            normalizedPayload.ComputeSourceContentHash(),
            row.SourceContentHash);
    }

    /// <summary>
    ///     Ensures distinct item variants for the same item id are preserved
    ///     when their source payload hash differs.
    /// </summary>
    [Fact]
    public async Task InsertItemTooltip_PreservesDistinctSourceHashes()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var firstPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "Original description A",
            };
            var secondPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "Original description B",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    firstPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    secondPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var rows = validationContext.ItemTooltip
                .Where(row => row.ItemId == 4868)
                .ToList();

            Assert.Equal(2, rows.Count);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an exact item canonical match updates in place.
    /// </summary>
    [Fact]
    public async Task InsertItemTooltip_UpdatesExactCanonicalMatch()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var translatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
            };
            var updatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
                TranslatedDescription = "Um vegetal folhoso.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ItemTooltip);

            Assert.Equal("Verduras de Gysahl", row.TranslatedItemName);
            Assert.Equal("Um vegetal folhoso.", row.TranslatedItemDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures a version-agnostic item-tooltip row is reused when a later
    ///     write includes the current game version.
    /// </summary>
    [Fact]
    public async Task InsertItemTooltip_ReusesVersionAgnosticCanonicalMatch()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var translatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
            };
            var updatedPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
                TranslatedName = "Verduras de Gysahl",
                TranslatedDescription = "Um vegetal folhoso.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    null,
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                ItemTooltipPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.ItemTooltip);

            Assert.Null(row.GameVersion);
            Assert.Equal("Um vegetal folhoso.", row.TranslatedItemDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures unresolved sheet sentinels do not leak into persisted item
    ///     tooltip identity, source hashes, or canonical payload JSON.
    /// </summary>
    [Fact]
    public void CreateCanonicalRow_ItemTooltip_NormalizesInvalidSheetIdentity()
    {
        var originalPayload = new ItemTooltipCanonicalPayload
        {
            ItemId = 2000001,
            IconId = 1234,
            ItemActionId = uint.MaxValue,
            ItemUiCategoryId = uint.MaxValue,
            ClassJobCategoryId = uint.MaxValue,
            Name = "Aether Compass",
            Description = string.Empty,
        };
        var normalizedPayload = new ItemTooltipCanonicalPayload
        {
            ItemId = 2000001,
            IconId = 1234,
            ItemActionId = 0,
            ItemUiCategoryId = 0,
            ClassJobCategoryId = 0,
            Name = "Aether Compass",
            Description = string.Empty,
        };

        var row = ItemTooltipPersistenceHelper.CreateCanonicalRow(
            "en",
            "pt",
            0,
            "7.3",
            originalPayload);
        var serializedPayload = Assert.IsType<ItemTooltipCanonicalPayload>(
            ItemTooltipCanonicalPayload.Deserialize(row.CanonicalPayloadAsText));

        Assert.Equal((uint)0, row.ItemActionId);
        Assert.Equal((uint)0, row.ItemUiCategoryId);
        Assert.Equal((uint)0, row.ClassJobCategoryId);
        Assert.Equal((uint)0, serializedPayload.ItemActionId);
        Assert.Equal((uint)0, serializedPayload.ItemUiCategoryId);
        Assert.Equal((uint)0, serializedPayload.ClassJobCategoryId);
        Assert.Equal(
            normalizedPayload.ComputeSourceContentHash(),
            row.SourceContentHash);
    }

    /// <summary>
    ///     Ensures distinct trait variants for the same trait id are preserved
    ///     when their source payload hash differs.
    /// </summary>
    [Fact]
    public async Task InsertTrait_PreservesDistinctSourceHashes()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var firstPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Original description A",
            };
            var secondPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Original description B",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    firstPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    secondPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var rows = validationContext.Traits
                .Where(row => row.TraitId == 201)
                .ToList();

            Assert.Equal(2, rows.Count);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures an exact trait canonical match updates in place.
    /// </summary>
    [Fact]
    public async Task InsertTrait_UpdatesExactCanonicalMatch()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var originalPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
            };
            var translatedPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
                TranslatedName = "Moinho Aprimorado",
            };
            var updatedPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Upgrades Windmill.",
                TranslatedName = "Moinho Aprimorado",
                TranslatedDescription = "Aprimora o Moinho.",
            };

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    translatedPayload));
            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                TraitPersistenceHelper.CreateCanonicalRow(
                    "en",
                    "pt",
                    0,
                    "7.3",
                    originalPayload,
                    updatedPayload));

            using var validationContext = new EchoglossianDbContext(configDir);
            var row = Assert.Single(validationContext.Traits);

            Assert.Equal("Moinho Aprimorado", row.TranslatedTraitName);
            Assert.Equal("Aprimora o Moinho.", row.TranslatedTraitDescription);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures unresolved sheet sentinels do not leak into persisted trait
    ///     identity, source hashes, or canonical payload JSON.
    /// </summary>
    [Fact]
    public void CreateCanonicalRow_Trait_NormalizesInvalidSheetIdentity()
    {
        var originalPayload = new TraitCanonicalPayload
        {
            TraitId = 642,
            IconId = 1,
            ClassJobId = uint.MaxValue,
            ClassJobCategoryId = uint.MaxValue,
            Name = "Enhanced Second Wind",
            Description = "Increases the healing potency of Second Wind to 800.",
        };
        var normalizedPayload = new TraitCanonicalPayload
        {
            TraitId = 642,
            IconId = 1,
            ClassJobId = 0,
            ClassJobCategoryId = 0,
            Name = "Enhanced Second Wind",
            Description = "Increases the healing potency of Second Wind to 800.",
        };

        var row = TraitPersistenceHelper.CreateCanonicalRow(
            "en",
            "pt",
            0,
            "7.3",
            originalPayload);
        var serializedPayload = Assert.IsType<TraitCanonicalPayload>(
            TraitCanonicalPayload.Deserialize(row.CanonicalPayloadAsText));

        Assert.Equal((uint)0, row.ClassJobId);
        Assert.Equal((uint)0, row.ClassJobCategoryId);
        Assert.Equal((uint)0, serializedPayload.ClassJobId);
        Assert.Equal((uint)0, serializedPayload.ClassJobCategoryId);
        Assert.Equal(
            normalizedPayload.ComputeSourceContentHash(),
            row.SourceContentHash);
    }

    /// <summary>
    ///     Ensures canonical action, item, and trait rows with the same stable
    ///     identity remain separated by source language on write and read.
    /// </summary>
    [Fact]
    public async Task CanonicalTooltipPersistence_PreservesDistinctSourceLanguages()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var actionPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                IconId = 1,
                Name = "Technical Step",
                Description = "Begin dancing.",
            };
            var englishAction = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", actionPayload);
            var germanAction = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "de", "pt", 0, "7.3", actionPayload);

            var itemPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                IconId = 1,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var englishItem = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", itemPayload);
            var germanItem = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "de", "pt", 0, "7.3", itemPayload);

            var traitPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                IconId = 1,
                ClassJobId = 38,
                ClassJobCategoryId = 111,
                Name = "Enhanced Windmill",
                Description = "Increases potency.",
            };
            var englishTrait = TraitPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", traitPayload);
            var germanTrait = TraitPersistenceHelper.CreateCanonicalRow(
                "de", "pt", 0, "7.3", traitPayload);

            await CanonicalPersistenceFixture.UpsertAsync(configDir, englishAction);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, germanAction);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, englishItem);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, germanItem);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, englishTrait);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, germanTrait);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.ActionTooltip.Count());
            Assert.Equal(2, validationContext.ItemTooltip.Count());
            Assert.Equal(2, validationContext.Traits.Count());

            await using var lookupContext = new EchoglossianDbContext(configDir);
            Assert.Equal(
                "en",
                (await ActionTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    englishAction,
                    new TranslationReuseScope(englishAction.OriginalLang!, englishAction.TranslationLang!, englishAction.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
            Assert.Equal(
                "de",
                (await ActionTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    germanAction,
                    new TranslationReuseScope(germanAction.OriginalLang!, germanAction.TranslationLang!, germanAction.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
            Assert.Equal(
                "en",
                (await ItemTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    englishItem,
                    new TranslationReuseScope(englishItem.OriginalLang!, englishItem.TranslationLang!, englishItem.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
            Assert.Equal(
                "de",
                (await ItemTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    germanItem,
                    new TranslationReuseScope(germanItem.OriginalLang!, germanItem.TranslationLang!, germanItem.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
            Assert.Equal(
                "en",
                (await TraitPersistenceHelper.FindAsync(
                    lookupContext,
                    englishTrait,
                    new TranslationReuseScope(englishTrait.OriginalLang!, englishTrait.TranslationLang!, englishTrait.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
            Assert.Equal(
                "de",
                (await TraitPersistenceHelper.FindAsync(
                    lookupContext,
                    germanTrait,
                    new TranslationReuseScope(germanTrait.OriginalLang!, germanTrait.TranslationLang!, germanTrait.TranslationEngine, true),
                    CancellationToken.None))?.OriginalLang);
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures canonical tooltip fallback reads honor engine-compatible and
    ///     strict reuse scopes while writes retain exact-engine history.
    /// </summary>
    [Fact]
    public async Task CanonicalTooltipPersistence_AppliesEngineReusePolicy()
    {
        var configDir = CreateTempConfigDir();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var actionPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                Name = "Technical Step",
                Description = "Begin dancing.",
            };
            var itemPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var traitPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                Name = "Enhanced Windmill",
                Description = "Increases potency.",
            };
            var storedAction = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", actionPayload);
            var storedItem = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", itemPayload);
            var storedTrait = TraitPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", traitPayload);
            var actionProbe = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", actionPayload);
            var itemProbe = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", itemPayload);
            var traitProbe = TraitPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", traitPayload);
            var compatibleScope = new TranslationReuseScope("en", "pt", 0, false);
            var strictScope = new TranslationReuseScope("en", "pt", 0, true);

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                storedAction);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, storedItem);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, storedTrait);

            await using var lookupContext = new EchoglossianDbContext(configDir);
            Assert.Equal(
                7,
                (await ActionTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    actionProbe,
                    compatibleScope,
                    CancellationToken.None))?.TranslationEngine);
            Assert.Null(await ActionTooltipPersistenceHelper.FindAsync(
                lookupContext,
                actionProbe,
                strictScope,
                CancellationToken.None));
            Assert.Equal(
                7,
                (await ItemTooltipPersistenceHelper.FindAsync(
                    lookupContext,
                    itemProbe,
                    compatibleScope,
                    CancellationToken.None))?.TranslationEngine);
            Assert.Null(await ItemTooltipPersistenceHelper.FindAsync(
                lookupContext,
                itemProbe,
                strictScope,
                CancellationToken.None));
            Assert.Equal(
                7,
                (await TraitPersistenceHelper.FindAsync(
                    lookupContext,
                    traitProbe,
                    compatibleScope,
                    CancellationToken.None))?.TranslationEngine);
            Assert.Null(await TraitPersistenceHelper.FindAsync(
                lookupContext,
                traitProbe,
                strictScope,
                CancellationToken.None));

            await CanonicalPersistenceFixture.UpsertAsync(configDir, actionProbe);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, itemProbe);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, traitProbe);

            using var validationContext = new EchoglossianDbContext(configDir);
            Assert.Equal(2, validationContext.ActionTooltip.Count());
            Assert.Equal(2, validationContext.ItemTooltip.Count());
            Assert.Equal(2, validationContext.Traits.Count());
        }
        finally
        {
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Ensures live tooltip fallback reads pass their configured engine
    ///     reuse policy through to persistence.
    /// </summary>
    [Fact]
    public async Task LiveTooltipFallback_CompatiblePolicyReusesDifferentEngineRows()
    {
        var configDir = CreateTempConfigDir();
        ActionTooltipCacheManager.Clear();
        ItemTooltipCacheManager.Clear();
        TraitCacheManager.Clear();

        try
        {
            using (var context = new EchoglossianDbContext(configDir))
            {
                context.Database.Migrate();
            }

            var actionPayload = new ActionTooltipCanonicalPayload
            {
                ActionId = 15998,
                Name = "Technical Step",
                Description = "Begin dancing.",
            };
            var itemPayload = new ItemTooltipCanonicalPayload
            {
                ItemId = 4868,
                Name = "Gysahl Greens",
                Description = "A leafy vegetable.",
            };
            var traitPayload = new TraitCanonicalPayload
            {
                TraitId = 201,
                Name = "Enhanced Windmill",
                Description = "Increases potency.",
            };
            var storedAction = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", actionPayload);
            var storedItem = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", itemPayload);
            var storedTrait = TraitPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 7, "7.3", traitPayload);
            var actionProbe = ActionTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", actionPayload);
            var itemProbe = ItemTooltipPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", itemPayload);
            var traitProbe = TraitPersistenceHelper.CreateCanonicalRow(
                "en", "pt", 0, "7.3", traitPayload);

            await CanonicalPersistenceFixture.UpsertAsync(
                configDir,
                storedAction);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, storedItem);
            await CanonicalPersistenceFixture.UpsertAsync(configDir, storedTrait);

            await using var coordinator = new PersistenceCoordinator(
                new EchoglossianDbContextRuntimeFactory(configDir));
            var writer = new ActionItemTooltipPersistenceWriter(coordinator);
            var scope = new TranslationReuseScope("en", "pt", 0, false);

            _ = writer.TryFind(actionProbe, scope, out var action);
            _ = writer.TryFind(itemProbe, scope, out var item);
            _ = writer.TryFind(traitProbe, scope, out var trait);

            Assert.Equal(7, (await action).Value?.TranslationEngine);
            Assert.Equal(7, (await item).Value?.TranslationEngine);
            Assert.Equal(7, (await trait).Value?.TranslationEngine);
        }
        finally
        {
            ActionTooltipCacheManager.Clear();
            ItemTooltipCacheManager.Clear();
            TraitCacheManager.Clear();
            TryDeleteDirectory(configDir);
        }
    }

    /// <summary>
    ///     Creates a temporary config directory for persistence tests.
    /// </summary>
    /// <returns>The created directory path.</returns>
    private static string CreateTempConfigDir()
    {
        var configDir = Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDir);
        return configDir;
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
