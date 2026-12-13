// <copyright file="TranslationFailurePersistenceWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Data.Common;

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.Persistence;

using FluentAssertions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

using Xunit;

namespace Echoglossian.Tests.Persistence;

/// <summary>
///     Verifies committed publication and shutdown behavior for exact
///     translation-failure persistence.
/// </summary>
public sealed class TranslationFailurePersistenceWriterTests
{
    /// <summary>
    ///     Ensures the persistent cache projection is published only after the
    ///     database transaction commits.
    /// </summary>
    [Fact]
    public async Task TryPersist_PublishesPersistentFailureOnlyAfterCommit()
    {
        var gate = new CommitGateInterceptor();
        await this.WithWriterAsync(gate, async (writer, _, _) =>
        {
            writer.TryPersist(
                    "Persistent failure",
                    "en",
                    "pt-BR",
                    2,
                    "google-v2-no-translation",
                    "test",
                    out var completion)
                .Should()
                .Be(PersistenceAdmissionStatus.Accepted);

            try
            {
                await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                TranslationFailureCacheManager.ContainsPersistent(
                        "Persistent failure",
                        "en",
                        "pt-BR",
                        2)
                    .Should()
                    .BeFalse();
                gate.ReleaseCommit.SetResult(true);
                (await completion).Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded);
                TranslationFailureCacheManager.ContainsPersistent(
                        "Persistent failure",
                        "en",
                        "pt-BR",
                        2)
                    .Should()
                    .BeTrue();
            }
            finally
            {
                gate.ReleaseCommit.TrySetResult(true);
            }
        });
    }

    /// <summary>
    ///     Ensures an observation admitted after the same identity was claimed
    ///     runs in the next transaction and updates the committed row.
    /// </summary>
    [Fact]
    public async Task TryPersist_OverlappingIdentityPreservesBothObservations()
    {
        var gate = new CommitGateInterceptor();
        await this.WithWriterAsync(gate, async (writer, factory, _) =>
        {
            writer.TryPersist(
                    "Overlapping failure",
                    "en",
                    "pt-BR",
                    2,
                    "google-v2-no-translation",
                    "first",
                    out var firstCompletion)
                .Should()
                .Be(PersistenceAdmissionStatus.Accepted);

            try
            {
                await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                writer.TryPersist(
                        "Overlapping failure",
                        "en",
                        "pt-BR",
                        2,
                        "google-v2-provider-error",
                        "second",
                        out var secondCompletion)
                    .Should()
                    .Be(PersistenceAdmissionStatus.Accepted);

                gate.ReleaseCommit.SetResult(true);
                (await firstCompletion).Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded);
                (await secondCompletion).Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded);

                await using var context = await factory.CreateDbContextAsync();
                var stored = await context.TranslationFailures.SingleAsync();
                stored.FailureCount.Should().Be(2);
                stored.FirstSeenOrigin.Should().Be("first");
                stored.LastSeenOrigin.Should().Be("second");
                stored.FailureReason.Should().Be("google-v2-provider-error");
            }
            finally
            {
                gate.ReleaseCommit.TrySetResult(true);
            }
        });
    }

    /// <summary>
    ///     Ensures a write accepted before retirement may drain while late
    ///     persistent and transient cache publication stays disabled.
    /// </summary>
    [Fact]
    public async Task DisablePublication_AcceptedWriteDrainsWithoutLatePublication()
    {
        var gate = new CommitGateInterceptor();
        await this.WithWriterAsync(gate, async (writer, factory, _) =>
        {
            writer.TryPersist(
                    "Shutdown failure",
                    "en",
                    "pt-BR",
                    2,
                    "google-v2-no-translation",
                    "test",
                    out var completion)
                .Should()
                .Be(PersistenceAdmissionStatus.Accepted);

            try
            {
                await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                writer.DisablePublication();
                TranslationFailureCacheManager.Clear();
                gate.ReleaseCommit.SetResult(true);

                (await completion).Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded);
                await using var context = await factory.CreateDbContextAsync();
                (await context.TranslationFailures.CountAsync())
                    .Should()
                    .Be(1);
                TranslationFailureCacheManager.Contains(
                        "Shutdown failure",
                        "en",
                        "pt-BR",
                        2)
                    .Should()
                    .BeFalse();
            }
            finally
            {
                gate.ReleaseCommit.TrySetResult(true);
            }
        });
    }

    /// <summary>
    ///     Ensures retired writers reject new work without repopulating the
    ///     runtime-only failure projection.
    /// </summary>
    [Fact]
    public async Task DisablePublication_NewWriteIsRejectedWithoutTransientEntry()
    {
        await this.WithWriterAsync(null, async (writer, _, _) =>
        {
            writer.DisablePublication();
            writer.TryPersist(
                    "Rejected failure",
                    "en",
                    "pt-BR",
                    2,
                    "google-v2-no-translation",
                    "test",
                    out var completion)
                .Should()
                .Be(PersistenceAdmissionStatus.RejectedShutdown);
            (await completion).Status.Should().Be(
                PersistenceCompletionStatus.Rejected);
            TranslationFailureCacheManager.Contains(
                    "Rejected failure",
                    "en",
                    "pt-BR",
                    2)
                .Should()
                .BeFalse();
        });
    }

    private async Task WithWriterAsync(
        DbTransactionInterceptor? interceptor,
        Func<TranslationFailurePersistenceWriter,
            IDbContextFactory<EchoglossianDbContext>, string, Task> action)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        IDbContextFactory<EchoglossianDbContext> factory = interceptor is null
            ? new EchoglossianDbContextRuntimeFactory(directory)
            : new TestFactory(
                Path.Combine(directory, "Echoglossian.db"),
                interceptor);
        await using var coordinator = new PersistenceCoordinator(factory);
        try
        {
            if (interceptor is CommitGateInterceptor gate)
            {
                gate.Enabled = false;
            }

            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }

            if (interceptor is CommitGateInterceptor enabledGate)
            {
                enabledGate.Enabled = true;
            }

            TranslationFailureCacheManager.Clear();
            await action(
                new TranslationFailurePersistenceWriter(coordinator),
                factory,
                directory);
        }
        finally
        {
            TranslationFailureCacheManager.Clear();
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    private sealed class TestFactory : IDbContextFactory<EchoglossianDbContext>
    {
        private readonly DbContextOptions<EchoglossianDbContext> options;

        internal TestFactory(
            string path,
            DbTransactionInterceptor interceptor)
        {
            this.options = new DbContextOptionsBuilder<EchoglossianDbContext>()
                .UseSqlite($"Data Source={path}")
                .AddInterceptors(interceptor)
                .Options;
        }

        public EchoglossianDbContext CreateDbContext()
        {
            return new EchoglossianDbContext(this.options);
        }

        public Task<EchoglossianDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(this.CreateDbContext());
        }
    }

    private sealed class CommitGateInterceptor : DbTransactionInterceptor
    {
        internal bool Enabled { get; set; }

        internal TaskCompletionSource<bool> CommitEntered { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<bool> ReleaseCommit { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult>
            TransactionCommittingAsync(
                DbTransaction transaction,
                TransactionEventData eventData,
                InterceptionResult result,
                CancellationToken cancellationToken = default)
        {
            if (!this.Enabled)
            {
                return result;
            }

            this.CommitEntered.TrySetResult(true);
            await this.ReleaseCommit.Task.WaitAsync(cancellationToken);
            return result;
        }
    }
}
