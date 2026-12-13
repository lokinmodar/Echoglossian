// <copyright file="UiSurfacePersistenceWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Game.Gui.NamePlate;
using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Echoglossian.Tests.Persistence;

/// <summary>
///     Checks DB-7B UI-surface requests against real SQLite and the production
///     coordinator.
/// </summary>
public sealed class UiSurfacePersistenceWriterTests
{
    private static readonly TranslationReuseScope Scope = new(
        "en",
        "pt-BR",
        0,
        true);

    /// <summary>Startup preload publishes all three committed projections.</summary>
    [Fact]
    public async Task PreloadPublishesToastNamePlateAndContextMenuRows()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.SeedAsync();

        await harness.Writer.PreloadAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(ToastMessageCacheManager.IsPreloaded);
        Assert.True(NamePlateCacheManager.IsPreloaded);
        Assert.True(ContextMenuTextCacheManager.IsPreloaded);
        Assert.NotNull(ToastMessageCacheManager.TryFindMatch(ToastRow(), Scope));
        Assert.NotNull(NamePlateCacheManager.TryFindMatch(
            NamePlateKind.EventObject,
            "Treasure Coffer",
            Scope));
        Assert.NotNull(ContextMenuTextCacheManager.TryFindMatch(
            ContextMenuRow(),
            Scope));
    }

    /// <summary>Writes publish cache rows only after their SQLite commit.</summary>
    [Fact]
    public async Task WritesPersistAndPublishAllThreeDomains()
    {
        await using var harness = await Harness.CreateAsync();

        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistToastAsync(ToastRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistNamePlateAsync(NamePlateRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistContextMenuAsync(ContextMenuRow())).Status);

        await using var verification = await harness.Factory.CreateDbContextAsync();
        Assert.Single(await verification.ToastMessage.AsNoTracking().ToListAsync());
        Assert.Single(await verification.NamePlateMessages.AsNoTracking().ToListAsync());
        Assert.Single(await verification.ContextMenuTexts.AsNoTracking().ToListAsync());
        Assert.NotNull(ToastMessageCacheManager.TryFindMatch(ToastRow(), Scope));
        Assert.NotNull(NamePlateCacheManager.TryFindMatch(
            NamePlateKind.EventObject,
            "Treasure Coffer",
            Scope));
        Assert.NotNull(ContextMenuTextCacheManager.TryFindMatch(
            ContextMenuRow(),
            Scope));
    }

    /// <summary>
    ///     Cache identities preserve the historical case-insensitive language
    ///     matching contract without weakening content identity.
    /// </summary>
    [Fact]
    public async Task CacheKeysMatchLanguageCodesCaseInsensitively()
    {
        await using var harness = await Harness.CreateAsync();
        var toast = ToastRow();
        toast.OriginalLang = "EN";
        toast.TranslationLang = "pt-br";
        var namePlate = NamePlateRow();
        namePlate.OriginalLang = "EN";
        namePlate.TranslationLang = "pt-br";
        var contextMenu = ContextMenuRow();
        contextMenu.OriginalLang = "EN";
        contextMenu.TranslationLang = "pt-br";

        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistToastAsync(toast)).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistNamePlateAsync(namePlate)).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistContextMenuAsync(contextMenu)).Status);

        Assert.NotNull(ToastMessageCacheManager.TryFindMatch(ToastRow(), Scope));
        Assert.NotNull(NamePlateCacheManager.TryFindMatch(
            NamePlateKind.EventObject,
            "Treasure Coffer",
            Scope));
        Assert.NotNull(ContextMenuTextCacheManager.TryFindMatch(
            ContextMenuRow(),
            Scope));

        var contentCaseVariant = ContextMenuRow();
        contentCaseVariant.AddonName = "contextmenu";
        Assert.Null(ContextMenuTextCacheManager.TryFindMatch(
            contentCaseVariant,
            Scope));
    }

    /// <summary>Equivalent rows do not emit a second database mutation.</summary>
    [Fact]
    public async Task EquivalentWritesAreUnchanged()
    {
        await using var harness = await Harness.CreateAsync();

        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistToastAsync(ToastRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Unchanged,
            (await harness.Writer.PersistToastAsync(ToastRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistNamePlateAsync(NamePlateRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Unchanged,
            (await harness.Writer.PersistNamePlateAsync(NamePlateRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await harness.Writer.PersistContextMenuAsync(ContextMenuRow())).Status);
        Assert.Equal(
            PersistenceCompletionStatus.Unchanged,
            (await harness.Writer.PersistContextMenuAsync(ContextMenuRow())).Status);
    }

    private static ToastMessage ToastRow()
    {
        return new ToastMessage(
            "NonError",
            "Duty commenced",
            "en",
            "Missao iniciada",
            "pt-BR",
            0,
            DateTime.UtcNow,
            DateTime.UtcNow);
    }

    private static NamePlateMessage NamePlateRow()
    {
        return new NamePlateMessage(
            (int)NamePlateKind.EventObject,
            "Treasure Coffer",
            "en",
            "Cofre do Tesouro",
            "pt-BR",
            0,
            DateTime.UtcNow,
            DateTime.UtcNow);
    }

    private static ContextMenuText ContextMenuRow()
    {
        return new ContextMenuText
        {
            AddonName = "ContextMenu",
            OriginalTextsAsText = "[\"Dismiss\"]",
            OriginalLang = "en",
            TranslatedTextsAsText = "[\"Dispensar\"]",
            TranslationLang = "pt-BR",
            TranslationEngine = 0,
            GameVersion = "test-version",
            SourceContentHash = "test-hash",
            CreatedDate = DateTime.UtcNow,
            UpdatedDate = DateTime.UtcNow,
        };
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly string directory;

        private Harness(string directory, Factory factory)
        {
            this.directory = directory;
            this.Factory = factory;
            this.Coordinator = new PersistenceCoordinator(factory);
            this.Writer = new UiSurfacePersistenceWriter(this.Coordinator);
        }

        internal Factory Factory { get; }

        internal PersistenceCoordinator Coordinator { get; }

        internal UiSurfacePersistenceWriter Writer { get; }

        internal static async Task<Harness> CreateAsync()
        {
            ToastMessageCacheManager.Clear();
            NamePlateCacheManager.Clear();
            ContextMenuTextCacheManager.Clear();
            var directory = Path.Combine(
                Path.GetTempPath(),
                "EchoglossianTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var factory = new Factory(Path.Combine(directory, "test.db"));
            await using var context = await factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            return new Harness(directory, factory);
        }

        internal async Task SeedAsync()
        {
            await using var context = await this.Factory.CreateDbContextAsync();
            context.ToastMessage.Add(ToastRow());
            context.NamePlateMessages.Add(NamePlateRow());
            context.ContextMenuTexts.Add(ContextMenuRow());
            await context.SaveChangesAsync();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            this.Writer.DisablePublication();
            await this.Coordinator.DisposeAsync();
            ToastMessageCacheManager.Clear();
            NamePlateCacheManager.Clear();
            ContextMenuTextCacheManager.Clear();
            SqliteConnection.ClearAllPools();
            Directory.Delete(this.directory, recursive: true);
        }
    }

    internal sealed class Factory : IDbContextFactory<EchoglossianDbContext>
    {
        private readonly DbContextOptions<EchoglossianDbContext> options;

        internal Factory(string path)
        {
            this.options = new DbContextOptionsBuilder<EchoglossianDbContext>()
                .UseSqlite("Data Source=" + path)
                .Options;
        }

        /// <inheritdoc />
        public EchoglossianDbContext CreateDbContext()
        {
            throw new InvalidOperationException("Synchronous fallback is forbidden.");
        }

        /// <inheritdoc />
        public Task<EchoglossianDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EchoglossianDbContext(this.options));
        }
    }
}
