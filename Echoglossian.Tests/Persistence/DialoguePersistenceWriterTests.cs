// <copyright file="DialoguePersistenceWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Data.Common;

using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Echoglossian.Tests.Persistence;

/// <summary>Checks dialogue persistence against real SQLite and the production coordinator.</summary>
public sealed class DialoguePersistenceWriterTests
{
  private static readonly TranslationReuseScope Scope = new("en", "pt", 0, true);

  /// <summary>A committed database read publishes a detached read-through projection.</summary>
  [Fact]
  public async Task ReadPublishesDetachedCacheProjection()
  {
    var counter = new SelectCounter();
    await using var harness = await Harness.CreateAsync(counter);
    await harness.SeedAsync(Row());

    var first = await harness.Writer.FindAsync(
        Lookup(),
        Scope,
        CancellationToken.None);
    Assert.NotNull(first);
    var readsAfterFirst = counter.Selects;

    first!.TranslatedTalkMessage = "caller mutation";
    var second = await harness.Writer.FindAsync(
        Lookup(),
        Scope,
        CancellationToken.None);

    Assert.Equal("translated", second!.TranslatedTalkMessage);
    Assert.Equal(readsAfterFirst, counter.Selects);
  }

  /// <summary>Pending writes snapshot callers and publish only after the SQLite commit.</summary>
  [Fact]
  public async Task WriteSnapshotsCallerAndPublishesOnlyAfterCommit()
  {
    var gate = new CommitGate();
    await using var harness = await Harness.CreateAsync(gate);
    gate.Enabled = true;
    var row = Row();
    var completion = harness.Writer.PersistAsync(
        row,
        Scope,
        upsert: false,
        CancellationToken.None);
    try
    {
      await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
      row.TranslatedTalkMessage = "caller mutation";
      Assert.Null(harness.Writer.TryFindCached(Lookup(), Scope));
      Assert.False(completion.IsCompleted);

      gate.Release.TrySetResult(true);
      Assert.Equal(
          PersistenceCompletionStatus.Succeeded,
          (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
      Assert.Equal(
          "translated",
          harness.Writer.TryFindCached(Lookup(), Scope)!.TranslatedTalkMessage);
      Assert.Equal("translated", (await harness.StoredAsync()).Single().TranslatedTalkMessage);
    }
    finally
    {
      gate.Release.TrySetResult(true);
    }
  }

  /// <summary>An equivalent exact-engine upsert emits no UPDATE and keeps its timestamp.</summary>
  [Fact]
  public async Task EquivalentUpsertEmitsNoUpdate()
  {
    var counter = new UpdateCounter();
    await using var harness = await Harness.CreateAsync(counter);
    await harness.SeedAsync(Row());
    var before = (await harness.StoredAsync()).Single();

    var result = await harness.Writer.PersistAsync(
        Row(),
        Scope,
        upsert: true,
        CancellationToken.None);

    Assert.Equal(PersistenceCompletionStatus.Unchanged, result.Status);
    var after = (await harness.StoredAsync()).Single();
    Assert.Equal(before.UpdatedDate, after.UpdatedDate);
    Assert.Equal(0, counter.Updates);
  }

  /// <summary>
  ///     A committed upsert refreshes both strict and engine-compatible cache
  ///     projections for the same dialogue identity.
  /// </summary>
  /// <param name="cachedRequiresMatchingEngine">
  ///     Whether the projection populated before the upsert is engine-strict.
  /// </param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task UpsertRefreshesAlternateEngineScopeCache(
      bool cachedRequiresMatchingEngine)
  {
    await using var harness = await Harness.CreateAsync();
    await harness.SeedAsync(Row());
    var cachedScope = Scope with
    {
      RequireMatchingEngine = cachedRequiresMatchingEngine,
    };
    var upsertScope = Scope with
    {
      RequireMatchingEngine = !cachedRequiresMatchingEngine,
    };
    var cached = await harness.Writer.FindAsync(
        Lookup(),
        cachedScope,
        CancellationToken.None);
    Assert.Equal("translated", cached!.TranslatedTalkMessage);

    var result = await harness.Writer.PersistAsync(
        Row("updated translation"),
        upsertScope,
        upsert: true,
        CancellationToken.None);

    Assert.Equal(PersistenceCompletionStatus.Succeeded, result.Status);
    Assert.Equal(
        "updated translation",
        harness.Writer.TryFindCached(Lookup(), cachedScope)!.TranslatedTalkMessage);
  }

  /// <summary>
  ///     Cancellation after admission reaches the scheduled transaction so it
  ///     rolls back without publishing or committing caller-cancelled data.
  /// </summary>
  [Fact]
  public async Task CallerCancellationRollsBackScheduledWrite()
  {
    var gate = new CommitGate();
    await using var harness = await Harness.CreateAsync(gate);
    gate.Enabled = true;
    using var cancellation = new CancellationTokenSource();
    var completion = harness.Writer.PersistAsync(
        Row(),
        Scope,
        upsert: false,
        cancellation.Token);

    await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    cancellation.Cancel();

    Assert.Equal(
        PersistenceCompletionStatus.Cancelled,
        (await completion).Status);
    harness.Coordinator.StopAccepting();
    await harness.Coordinator.CompleteAsync();
    Assert.Empty(await harness.StoredAsync());
    Assert.Null(harness.Writer.TryFindCached(Lookup(), Scope));
  }

  /// <summary>
  ///     A token cancelled before admission cannot enqueue or replace a write.
  /// </summary>
  [Fact]
  public async Task PreCancelledWriteIsNotAdmitted()
  {
    await using var harness = await Harness.CreateAsync();
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(
        async () => await harness.Writer.PersistAsync(
            Row(),
            Scope,
            upsert: false,
            cancellation.Token));

    Assert.Empty(await harness.StoredAsync());
    Assert.Null(harness.Writer.TryFindCached(Lookup(), Scope));
  }

  /// <summary>Runtime retirement drains an accepted write without publishing late cache state.</summary>
  [Fact]
  public async Task ShutdownDrainDoesNotPublishLateCacheState()
  {
    var gate = new CommitGate();
    await using var harness = await Harness.CreateAsync(gate);
    gate.Enabled = true;
    var completion = harness.Writer.PersistAsync(
        Row(),
        Scope,
        upsert: false,
        CancellationToken.None);
    try
    {
      await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
      harness.Writer.DisablePublication();
      harness.Coordinator.StopAccepting();
      gate.Release.TrySetResult(true);
      await harness.Coordinator.CompleteAsync();

      Assert.Equal(PersistenceCompletionStatus.Succeeded, (await completion).Status);
      Assert.Single(await harness.StoredAsync());
      Assert.Null(harness.Writer.TryFindCached(Lookup(), Scope));
    }
    finally
    {
      gate.Release.TrySetResult(true);
    }
  }

  private static TalkMessage Lookup() => new(
      "Alphinaud",
      "original",
      "en",
      "en",
      null,
      null,
      "pt",
      0,
      null,
      null,
      null);

  private static TalkMessage Row(string translatedText = "translated") => new(
      "Alphinaud",
      "original",
      "en",
      "en",
      "Alphinaud",
      translatedText,
      "pt",
      0,
      null,
      new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
      new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

  /// <summary>Owns an isolated SQLite database and production persistence workers.</summary>
  private sealed class Harness : IAsyncDisposable
  {
    private readonly string directory;
    private readonly Factory factory;

    private Harness(string directory, Factory factory)
    {
      this.directory = directory;
      this.factory = factory;
      this.Coordinator = new PersistenceCoordinator(factory);
      this.Writer = new DialoguePersistenceWriter(this.Coordinator);
    }

    internal PersistenceCoordinator Coordinator { get; }

    internal DialoguePersistenceWriter Writer { get; }

    internal static async Task<Harness> CreateAsync(IInterceptor? interceptor = null)
    {
      var directory = Path.Combine(
          Path.GetTempPath(),
          "EchoglossianTests",
          Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(directory);
      var factory = new Factory(Path.Combine(directory, "test.db"), interceptor);
      await using var context = await factory.CreateDbContextAsync();
      await context.Database.MigrateAsync();
      return new Harness(directory, factory);
    }

    internal async Task SeedAsync(TalkMessage row)
    {
      await using var context = await this.factory.CreateDbContextAsync();
      context.TalkMessage.Add(row);
      await context.SaveChangesAsync();
    }

    internal async Task<List<TalkMessage>> StoredAsync()
    {
      await using var context = await this.factory.CreateDbContextAsync();
      return await context.TalkMessage.AsNoTracking().ToListAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
      this.Writer.DisablePublication();
      await this.Coordinator.DisposeAsync();
      SqliteConnection.ClearAllPools();
      Directory.Delete(this.directory, recursive: true);
    }
  }

  /// <summary>Rejects synchronous context creation for coordinator-owned work.</summary>
  private sealed class Factory : IDbContextFactory<EchoglossianDbContext>
  {
    private readonly DbContextOptions<EchoglossianDbContext> options;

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
    public EchoglossianDbContext CreateDbContext() =>
        throw new InvalidOperationException("Synchronous fallback is forbidden.");

    /// <inheritdoc />
    public Task<EchoglossianDbContext> CreateDbContextAsync(
        CancellationToken cancellationToken = default)
    {
      cancellationToken.ThrowIfCancellationRequested();
      return Task.FromResult(new EchoglossianDbContext(this.options));
    }
  }

  /// <summary>Pauses the real SQLite commit.</summary>
  private sealed class CommitGate : DbTransactionInterceptor
  {
    internal bool Enabled { get; set; }

    internal TaskCompletionSource<bool> Entered { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal TaskCompletionSource<bool> Release { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
      if (this.Enabled)
      {
        this.Entered.TrySetResult(true);
        await this.Release.Task.WaitAsync(cancellationToken);
      }

      return result;
    }
  }

  /// <summary>Counts SQL SELECT commands after fixture setup.</summary>
  private sealed class SelectCounter : DbCommandInterceptor
  {
    internal int Selects { get; private set; }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
      if (command.CommandText.TrimStart().StartsWith(
              "SELECT",
              StringComparison.OrdinalIgnoreCase))
      {
        this.Selects++;
      }

      return ValueTask.FromResult(result);
    }
  }

  /// <summary>Counts SQL UPDATE commands.</summary>
  private sealed class UpdateCounter : DbCommandInterceptor
  {
    internal int Updates { get; private set; }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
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
