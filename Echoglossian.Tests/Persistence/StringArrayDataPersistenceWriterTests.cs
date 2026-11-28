// <copyright file="StringArrayDataPersistenceWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Data.Common;
using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Echoglossian.Tests.Persistence;

/// <summary>
///     Checks managed StringArrayData requests against real SQLite and the
///     production coordinator.
/// </summary>
public sealed class StringArrayDataPersistenceWriterTests
{
    private static readonly TranslationReuseScope Scope =
        new("en", "pt-BR", 0, true);

    /// <summary>Preload publishes only the committed database projection.</summary>
    [Fact]
    public async Task PreloadPublishesCommittedRows()
    {
        await using var harness = await Harness.CreateAsync();
        await harness.SeedAsync(Row());
        Assert.False(StringArrayDataCacheManager.IsPreloaded);

        harness.Writer.TryLoadAll(out var completion);

        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await completion).Status);
        Assert.True(StringArrayDataCacheManager.IsPreloaded);
        Assert.Equal("translated", GetTranslatedText(FindCached(Row())));
    }

    /// <summary>A cache miss publishes the asynchronously loaded committed row.</summary>
    [Fact]
    public async Task FindPublishesCommittedRow()
    {
        await using var harness = await Harness.CreateAsync();
        var row = Row();
        await harness.SeedAsync(row);

        harness.Writer.TryFind(row, Scope, out var completion);

        var result = await completion;
        Assert.Equal(PersistenceCompletionStatus.Succeeded, result.Status);
        Assert.NotNull(result.Value);
        Assert.Equal("translated", GetTranslatedText(FindCached(row)));
    }

    /// <summary>
    ///     Snapshots isolate pending writes and publication waits for the actual
    ///     SQLite commit.
    /// </summary>
    [Fact]
    public async Task WritePublishesOnlyAfterCommitAndCapturesCaller()
    {
        var gate = new CommitGate();
        await using var harness = await Harness.CreateAsync(gate);
        gate.Enabled = true;
        var row = Row();
        harness.Writer.TryPersist(row, out var completion);

        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            row.TranslatedStructuredPayload = null;
            Assert.False(completion.IsCompleted);
            Assert.Null(FindCached(Row()));

            gate.Release.TrySetResult(true);
            Assert.Equal(
                PersistenceCompletionStatus.Succeeded,
                (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            var stored = Assert.Single(await harness.StoredAsync());
            Assert.Equal("translated", GetTranslatedText(stored));
            Assert.Equal(stored.Id, FindCached(Row())?.Id);
        }
        finally
        {
            gate.Release.TrySetResult(true);
        }
    }

    /// <summary>An unchanged payload leaves its timestamp and SQL UPDATE count unchanged.</summary>
    [Fact]
    public async Task EquivalentWriteEmitsNoUpdate()
    {
        var counter = new UpdateCounter();
        await using var harness = await Harness.CreateAsync(counter);
        harness.Writer.TryPersist(Row(), out var first);
        Assert.Equal(
            PersistenceCompletionStatus.Succeeded,
            (await first).Status);
        var before = Assert.Single(await harness.StoredAsync());

        harness.Writer.TryPersist(Row(), out var second);

        Assert.Equal(
            PersistenceCompletionStatus.Unchanged,
            (await second).Status);
        var after = Assert.Single(await harness.StoredAsync());
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(before.UpdatedAt, after.UpdatedAt);
        Assert.Equal(0, counter.Updates);
    }

    /// <summary>A failed SQLite commit publishes no cache entry.</summary>
    [Fact]
    public async Task FailedCommitDoesNotPublish()
    {
        var gate = new CommitGate { ThrowOnCommit = true };
        await using var harness = await Harness.CreateAsync(gate);
        gate.Enabled = true;
        harness.Writer.TryPersist(Row(), out var completion);

        Assert.Equal(
            PersistenceCompletionStatus.Failed,
            (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
        Assert.Empty(await harness.StoredAsync());
        Assert.Null(FindCached(Row()));
    }

    /// <summary>Accepted writes drain after retirement without late publication.</summary>
    [Fact]
    public async Task ShutdownDrainsAcceptedWriteWithoutPublication()
    {
        var gate = new CommitGate();
        await using var harness = await Harness.CreateAsync(gate);
        gate.Enabled = true;
        harness.Writer.TryPersist(Row(), out var completion);

        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            harness.Writer.DisablePublication();
            harness.Coordinator.StopAccepting();
            gate.Release.TrySetResult(true);
            await harness.Coordinator.CompleteAsync();

            Assert.Equal(
                PersistenceCompletionStatus.Succeeded,
                (await completion).Status);
            Assert.Single(await harness.StoredAsync());
            Assert.Null(FindCached(Row()));
        }
        finally
        {
            gate.Release.TrySetResult(true);
        }
    }

    /// <summary>Creates one complete canonical row.</summary>
    /// <returns>The canonical row.</returns>
    private static StringArrayDatas Row()
    {
        var original = new StringArrayStructuredPayload
        {
            Type = "Character",
            ContextKey = "Character:Profile",
            SchemaVersion = 1,
        };
        original.Slots[0] = new StringArrayStructuredSlot
        {
            SemanticKey = "name",
            OriginalText = "original",
            IsVisible = true,
            IsTranslatable = true,
        };
        var translated = new StringArrayStructuredPayload
        {
            Type = "Character",
            ContextKey = "Character:Profile",
            SchemaVersion = 1,
        };
        translated.Slots[0] = new StringArrayStructuredSlot
        {
            SemanticKey = "name",
            OriginalText = "original",
            TranslatedText = "translated",
            IsVisible = true,
            IsTranslatable = true,
        };
        return StringArrayDataPersistenceHelper.CreateCanonicalRow(
            "Character",
            "en",
            "pt-BR",
            0,
            "7.3",
            original,
            translated);
    }

    /// <summary>Finds one row in the current cache generation.</summary>
    /// <param name="probe">The canonical lookup probe.</param>
    /// <returns>The cached row, or <see langword="null" />.</returns>
    private static StringArrayDatas? FindCached(StringArrayDatas probe)
    {
        return StringArrayDataCacheManager.TryFindCanonicalMatch(
            probe.Type!,
            probe.ContextKey!,
            Scope,
            probe.GameVersion,
            probe.SourceContentHash!);
    }

    /// <summary>Reads the first translated slot from one row.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The translated text, or <see langword="null" />.</returns>
    private static string? GetTranslatedText(StringArrayDatas? row)
    {
        return row?.TranslatedStructuredPayload == null
            ? null
            : StringArrayStructuredPayload.Deserialize(
                row.TranslatedStructuredPayload)?.Slots[0].TranslatedText;
    }

    /// <summary>Owns an isolated SQLite database and production workers.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly string directory;
        private readonly Factory factory;

        private Harness(string directory, Factory factory)
        {
            this.directory = directory;
            this.factory = factory;
            this.Coordinator = new PersistenceCoordinator(factory);
            this.Writer = new StringArrayDataPersistenceWriter(this.Coordinator);
        }

        /// <summary>Gets the production coordinator.</summary>
        internal PersistenceCoordinator Coordinator { get; }

        /// <summary>Gets the production domain adapter.</summary>
        internal StringArrayDataPersistenceWriter Writer { get; }

        /// <summary>Creates the migrated fixture.</summary>
        /// <param name="interceptor">The optional database interceptor.</param>
        /// <returns>The fixture.</returns>
        internal static async Task<Harness> CreateAsync(
            IInterceptor? interceptor = null)
        {
            StringArrayDataCacheManager.Clear();
            var directory = Path.Combine(
                Path.GetTempPath(),
                "EchoglossianTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var factory = new Factory(
                Path.Combine(directory, "test.db"),
                interceptor);
            await using var context = await factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            return new Harness(directory, factory);
        }

        /// <summary>Seeds committed data without cache publication.</summary>
        /// <param name="row">The row.</param>
        /// <returns>A task completed after commit.</returns>
        internal async Task SeedAsync(StringArrayDatas row)
        {
            await using var context = await this.factory.CreateDbContextAsync();
            context.StringArrayDatas.Add(row);
            await context.SaveChangesAsync();
        }

        /// <summary>Reads detached committed rows.</summary>
        /// <returns>The stored rows.</returns>
        internal async Task<List<StringArrayDatas>> StoredAsync()
        {
            await using var context = await this.factory.CreateDbContextAsync();
            return await context.StringArrayDatas.AsNoTracking().ToListAsync();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            this.Writer.DisablePublication();
            await this.Coordinator.DisposeAsync();
            StringArrayDataCacheManager.Clear();
            SqliteConnection.ClearAllPools();
            Directory.Delete(this.directory, recursive: true);
        }
    }

    /// <summary>Rejects synchronous factory use.</summary>
    private sealed class Factory : IDbContextFactory<EchoglossianDbContext>
    {
        private readonly DbContextOptions<EchoglossianDbContext> options;

        /// <summary>Captures SQLite options and interception.</summary>
        /// <param name="path">The database path.</param>
        /// <param name="interceptor">The optional interceptor.</param>
        internal Factory(string path, IInterceptor? interceptor)
        {
            var builder = new DbContextOptionsBuilder<EchoglossianDbContext>()
                .UseSqlite("Data Source=" + path);
            if (interceptor != null)
            {
                builder.AddInterceptors(interceptor);
            }

            this.options = builder.Options;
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

    /// <summary>Pauses or fails the actual database commit.</summary>
    private sealed class CommitGate : DbTransactionInterceptor
    {
        /// <summary>Gets or sets whether commits are intercepted.</summary>
        internal bool Enabled { get; set; }

        /// <summary>Gets or sets whether the intercepted commit fails.</summary>
        internal bool ThrowOnCommit { get; set; }

        /// <summary>Gets the signal that commit was reached.</summary>
        internal TaskCompletionSource<bool> Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets the gate releasing commit.</summary>
        internal TaskCompletionSource<bool> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public override async ValueTask<InterceptionResult>
            TransactionCommittingAsync(
                DbTransaction transaction,
                TransactionEventData eventData,
                InterceptionResult result,
                CancellationToken cancellationToken = default)
        {
            if (this.Enabled)
            {
                this.Entered.TrySetResult(true);
                if (this.ThrowOnCommit)
                {
                    throw new InvalidOperationException("Injected commit failure.");
                }

                await this.Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    /// <summary>Counts SQL UPDATE commands.</summary>
    private sealed class UpdateCounter : DbCommandInterceptor
    {
        /// <summary>Gets the observed UPDATE count.</summary>
        internal int Updates { get; private set; }

        /// <inheritdoc />
        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith(
                    "UPDATE",
                    StringComparison.OrdinalIgnoreCase))
            {
                this.Updates++;
            }

            return ValueTask.FromResult(result);
        }
    }
}
