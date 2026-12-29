// <copyright file="LlmCapabilityObservationWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.EFCoreSqlite;
using Echoglossian.Persistence;
using Echoglossian.Translators.Capabilities;

using FluentAssertions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;

using Xunit;

using System.Data.Common;

namespace Echoglossian.Tests.Persistence;

/// <summary>Verifies the coordinator-backed capability observation adapter.</summary>
[Collection(global::Echoglossian.Tests.CapabilityRuntimeCollection.Name)]
public sealed class LlmCapabilityObservationWriterTests
{
    /// <summary>An exact restriction survives discovery in the same batch, a later refresh and cache reload.</summary>
    [Theory]
    [InlineData("Observed400")]
    [InlineData("ManualPromotion")]
    public async Task PersistRulesAsync_DiscoveryPreservesExplicitEffortRestrictions(string source)
    {
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            await writer.PreloadAsync();
            var scope = new LlmCapabilityScope(Echoglossian.TransEngines.ChatGPT, "OpenAI", "https://api.openai.com/v1", "gpt-6.2-sol");
            var config = new Config();
            config.SetReasoningEffort(scope, "low");
            var refresh = CreateEffortRule("LiveRefresh", LlmCapabilitySupportState.Supported);
            var restriction = CreateEffortRule(source, LlmCapabilitySupportState.Unsupported);

            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await writer.PersistRulesAsync([refresh])).Status);
            Assert.Equal("low", config.GetReasoningEffort(scope));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await writer.PersistRulesAsync([restriction, refresh])).Status);
            Assert.Null(config.GetReasoningEffort(scope));
            Assert.Equal(PersistenceCompletionStatus.Unchanged, (await writer.PersistRulesAsync([refresh])).Status);

            await using var context = await factory.CreateDbContextAsync();
            var persisted = await context.LlmModelCapabilityRules.SingleAsync();
            Assert.Equal(source, persisted.Source);
            Assert.Equal(nameof(LlmCapabilitySupportState.Unsupported), persisted.SupportState);
            LlmCapabilityCacheManager.Clear();
            await writer.PreloadAsync();
            Assert.Null(config.GetReasoningEffort(scope));
            Assert.Equal("low", config.GetSavedReasoningEffort(scope));
        });
    }

    /// <summary>A model-list refresh queued before the writer claims a rejection must not replace it.</summary>
    [Fact]
    public async Task PersistRulesAsync_PendingRejectionSurvivesDiscoveryOfTheSameModel()
    {
        var dequeued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            await writer.PreloadAsync();
            var rejection = writer.PersistRulesAsync([CreateEffortRule("Observed400", LlmCapabilitySupportState.Unsupported)]);
            Task<PersistenceWriteResult> refresh;
            try
            {
                await dequeued.Task.WaitAsync(TimeSpan.FromSeconds(5));
                refresh = writer.PersistRulesAsync([CreateEffortRule("LiveRefresh", LlmCapabilitySupportState.Supported)]);
            }
            finally
            {
                release.TrySetResult();
            }

            await Task.WhenAll(rejection, refresh).WaitAsync(TimeSpan.FromSeconds(5));
            await using var context = await factory.CreateDbContextAsync();
            Assert.Equal("Observed400", (await context.LlmModelCapabilityRules.SingleAsync()).Source);
            Assert.Equal(LlmCapabilitySupportState.Unsupported, Assert.Single(LlmCapabilityCacheManager.GetRuleDefinitions()).SupportState);
        }, writeDequeuedBeforeClaimAsync: async () =>
        {
            dequeued.TrySetResult();
            await release.Task;
        });
    }

    /// <summary>Ensures all seven identity fields are inserted as one row.</summary>
    [Fact]
    public async Task RecordAsync_NewIdentity_InsertsOneObservation()
    {
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            writer.TryRecordObservation(CreateObservation(), out var completion);
            (await completion).Status.Should().Be(PersistenceCompletionStatus.Succeeded);
            await using var context = await factory.CreateDbContextAsync();
            var row = await context.LlmModelCapabilityObservations.SingleAsync();
            row.Engine.Should().Be("ChatGPT"); row.ProviderScope.Should().Be("OpenAI");
            row.EndpointScope.Should().Be("https://api.openai.com/v1"); row.ModelId.Should().Be("gpt-test");
            row.ParameterName.Should().Be("Temperature"); row.StatusCode.Should().Be(400); row.MessageExcerpt.Should().Be("unsupported temperature");
        });
    }

    /// <summary>Ensures a matching identity updates only mutable observation fields.</summary>
    [Fact]
    public async Task RecordAsync_ExistingIdentity_UpdatesOnlyErrorCodeAndObservedTime()
    {
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            var first = CreateObservation(); first.ObservedAtUtc = DateTime.UnixEpoch;
            writer.TryRecordObservation(first, out var initial); await initial;
            var replacement = CreateObservation(); replacement.ProviderErrorCode = "new-code"; replacement.ObservedAtUtc = DateTime.UnixEpoch.AddMinutes(1);
            writer.TryRecordObservation(replacement, out var completion); await completion;
            await using var context = await factory.CreateDbContextAsync();
            var row = await context.LlmModelCapabilityObservations.SingleAsync();
            row.Engine.Should().Be(first.Engine); row.ProviderScope.Should().Be(first.ProviderScope);
            row.EndpointScope.Should().Be(first.EndpointScope); row.ModelId.Should().Be(first.ModelId);
            row.ParameterName.Should().Be(first.ParameterName); row.StatusCode.Should().Be(first.StatusCode);
            row.MessageExcerpt.Should().Be(first.MessageExcerpt); row.Id.Should().BeGreaterThan(0);
            row.ProviderErrorCode.Should().Be("new-code"); row.ObservedAtUtc.Should().Be(replacement.ObservedAtUtc);
        });
    }

    /// <summary>Ensures equivalent writes do not add duplicate rows.</summary>
    [Fact]
    public async Task RecordAsync_RepeatedPendingIdentity_CoalescesToLatestObservation()
    {
        var dequeued = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            var first = CreateObservation(); first.ObservedAtUtc = DateTime.UnixEpoch;
            var latest = CreateObservation(); latest.ProviderErrorCode = "latest"; latest.ObservedAtUtc = DateTime.UnixEpoch.AddMinutes(1);
            writer.TryRecordObservation(first, out var one).Should().Be(PersistenceAdmissionStatus.Accepted);
            await dequeued.Task;
            writer.TryRecordObservation(latest, out var two).Should().Be(PersistenceAdmissionStatus.Replaced);
            ReferenceEquals(one, two).Should().BeTrue(); release.SetResult(true);
            await Task.WhenAll(one, two);
            await using var context = await factory.CreateDbContextAsync();
            (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(1);
            var row = await context.LlmModelCapabilityObservations.SingleAsync(); row.ProviderErrorCode.Should().Be("latest"); row.ObservedAtUtc.Should().Be(latest.ObservedAtUtc);
        }, writeDequeuedBeforeClaimAsync: async () => { dequeued.SetResult(true); await release.Task; });
    }

    /// <summary>Ensures a matching write admitted during batch collection executes in the following batch.</summary>
    [Fact]
    public async Task RecordAsync_SameIdentityDuringBatchCollection_DoesNotInsertDuplicateRows()
    {
        var collecting = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCollection = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            var first = CreateObservation();
            first.ObservedAtUtc = DateTime.UnixEpoch;
            var latest = CreateObservation();
            latest.ProviderErrorCode = "latest";
            latest.ObservedAtUtc = DateTime.UnixEpoch.AddMinutes(1);

            writer.TryRecordObservation(first, out var one).Should().Be(PersistenceAdmissionStatus.Accepted);
            await collecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            writer.TryRecordObservation(latest, out var two).Should().Be(PersistenceAdmissionStatus.Accepted);
            ReferenceEquals(one, two).Should().BeFalse();
            releaseCollection.SetResult(true);

            await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(5));
            await using var context = await factory.CreateDbContextAsync();
            (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(1);
            var row = await context.LlmModelCapabilityObservations.SingleAsync();
            row.ProviderErrorCode.Should().Be("latest");
            row.ObservedAtUtc.Should().Be(latest.ObservedAtUtc);
        }, delayAsync: async (_, cancellationToken) =>
        {
            collecting.TrySetResult(true);
            await releaseCollection.Task.WaitAsync(cancellationToken);
        });
    }

    /// <summary>
    ///     Ensures overlapping rule batches reuse a tracked insert when they
    ///     are collected into the same coordinator transaction.
    /// </summary>
    [Fact]
    public async Task PersistRulesAsync_OverlappingBatches_DoNotInsertDuplicateRows()
    {
        var collecting = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCollection = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            await writer.PreloadAsync();
            var firstRule = CreateRule(
                "gpt-overlap",
                LlmCapabilitySupportState.Supported,
                "initial");
            var otherRule = CreateRule(
                "gpt-other",
                LlmCapabilitySupportState.Supported,
                "other");
            var latestRule = CreateRule(
                "gpt-overlap",
                LlmCapabilitySupportState.Unsupported,
                "latest");

            var first = writer.PersistRulesAsync([firstRule, otherRule]);
            await collecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var latest = writer.PersistRulesAsync([latestRule]);
            releaseCollection.SetResult(true);

            var results = await Task.WhenAll(first, latest)
                .WaitAsync(TimeSpan.FromSeconds(5));
            results.Should().OnlyContain(result =>
                result.Status == PersistenceCompletionStatus.Succeeded ||
                result.Status == PersistenceCompletionStatus.Unchanged);
            await using var context = await factory.CreateDbContextAsync();
            (await context.LlmModelCapabilityRules.CountAsync())
                .Should()
                .Be(2);
            var persisted = await context.LlmModelCapabilityRules
                .SingleAsync(rule => rule.MatchValue == "gpt-overlap");
            persisted.SupportState.Should().Be(
                LlmCapabilitySupportState.Unsupported.ToString());
            persisted.Reason.Should().Be("latest");
        }, delayAsync: async (_, cancellationToken) =>
        {
            collecting.TrySetResult(true);
            await releaseCollection.Task.WaitAsync(cancellationToken);
        });
    }

    /// <summary>
    ///     Ensures a new cache generation can be rehydrated by the same
    ///     process-lifetime writer after a live configuration refresh.
    /// </summary>
    [Fact]
    public async Task PreloadAsync_AfterCacheClear_RehydratesNewGeneration()
    {
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            await writer.PreloadAsync();
            await writer.PersistRulesAsync([
                CreateRule(
                    "gpt-refresh",
                    LlmCapabilitySupportState.Supported,
                    "persisted"),
            ]);

            LlmCapabilityCacheManager.Clear();
            LlmCapabilityCacheManager.IsPreloaded.Should().BeFalse();

            await writer.PreloadAsync();

            LlmCapabilityCacheManager.IsPreloaded.Should().BeTrue();
            LlmCapabilityCacheManager.GetRuleDefinitions().Should().ContainSingle(
                rule => rule.MatchValue == "gpt-refresh");
        });
    }

    /// <summary>Ensures a model refresh keeps waiting across resets until the current read publishes.</summary>
    [Fact]
    public async Task PersistRulesAsync_ResetDuringPreload_WaitsForCurrentProjection()
    {
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            LlmCapabilityCacheManager.Clear();
            var staleRevision = LlmCapabilityCacheManager.Revision;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var pending = writer.PersistRulesAsync(
                [CreateRule("gpt-waiting", LlmCapabilitySupportState.Supported, "refresh")],
                cancellation.Token);

            LlmCapabilityCacheManager.Clear();
            LlmCapabilityCacheManager.PublishPreloaded([], [], staleRevision);

            LlmCapabilityCacheManager.IsPreloaded.Should().BeFalse();
            pending.IsCompleted.Should().BeFalse();

            await writer.PreloadAsync().WaitAsync(cancellation.Token);
            (await pending.WaitAsync(cancellation.Token)).Status
                .Should().Be(PersistenceCompletionStatus.Succeeded);
            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should().ContainSingle(rule => rule.MatchValue == "gpt-waiting");
        });
    }

    /// <summary>Ensures writer retirement releases callers that are still waiting after a reset.</summary>
    [Fact]
    public async Task WaitUntilPreloadedAsync_ResetThenRetire_CancelsPendingWait()
    {
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            LlmCapabilityCacheManager.Clear();
            var pending = writer.WaitUntilPreloadedAsync(CancellationToken.None);

            LlmCapabilityCacheManager.Clear();
            writer.DisablePublication();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        });
    }

    /// <summary>Ensures a write admitted before reset joins the projection loaded before its commit.</summary>
    /// <param name="persistRule">Whether to write a rule instead of an observation.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersistAsync_ResetAndPreloadBeforeCommit_PublishesCommittedWrite(bool persistRule)
    {
        var dequeued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            await writer.PreloadAsync();
            Task<PersistenceWriteResult> completion;
            if (persistRule)
            {
                completion = writer.PersistRulesAsync(
                    [CreateRule("gpt-reset", LlmCapabilitySupportState.Unsupported, "persisted")]);
            }
            else
            {
                writer.TryRecordObservation(CreateObservation(), out completion)
                    .Should().Be(PersistenceAdmissionStatus.Accepted);
            }

            try
            {
                await dequeued.Task.WaitAsync(TimeSpan.FromSeconds(5));
                LlmCapabilityCacheManager.Clear();
                await writer.PreloadAsync().WaitAsync(TimeSpan.FromSeconds(5));

                LlmCapabilityCacheManager.IsPreloaded.Should().BeTrue();
                LlmCapabilityCacheManager.GetRuleDefinitions().Should().BeEmpty();
                LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
            }
            finally
            {
                release.TrySetResult();
            }

            (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status
                .Should().Be(PersistenceCompletionStatus.Succeeded);
            if (persistRule)
            {
                LlmCapabilityCacheManager.GetRuleDefinitions()
                    .Should().ContainSingle(rule =>
                        rule.MatchValue == "gpt-reset" &&
                        rule.SupportState == LlmCapabilitySupportState.Unsupported);
            }
            else
            {
                LlmCapabilityCacheManager.GetObservationDefinitions()
                    .Should().ContainSingle(row => row.ModelId == "gpt-test");
            }
        }, writeDequeuedBeforeClaimAsync: async () =>
        {
            dequeued.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
        });
    }

    /// <summary>Ensures an older read cannot overwrite a commit when it publishes later.</summary>
    [Fact]
    public async Task PreloadAsync_PublishesReadAfterCommit_RejectsStaleSnapshot()
    {
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            LlmCapabilityCacheManager.Clear();
            var staleRevision = LlmCapabilityCacheManager.Revision;
            writer.TryRecordObservation(CreateObservation(), out var completion)
                .Should().Be(PersistenceAdmissionStatus.Accepted);
            (await completion).Status.Should().Be(PersistenceCompletionStatus.Succeeded);

            LlmCapabilityCacheManager.PublishPreloaded([], [], staleRevision);

            LlmCapabilityCacheManager.IsPreloaded.Should().BeFalse();
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();

            await writer.PreloadAsync();
            LlmCapabilityCacheManager.IsPreloaded.Should().BeTrue();
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();
        });
    }

    /// <summary>
    ///     Ensures caller cancellation after admission does not abort a rule
    ///     commit already owned by the shared persistence coordinator.
    /// </summary>
    [Fact]
    public async Task PersistRulesAsync_AcceptedWriteDrainsAfterCallerCancellation()
    {
        var gate = new CommitGateInterceptor { Enabled = true };
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            await writer.PreloadAsync();
            using var cancellation = new CancellationTokenSource();
            var completion = writer.PersistRulesAsync(
                [
                    CreateRule(
                        "gpt-cancelled-caller",
                        LlmCapabilitySupportState.Supported,
                        "accepted"),
                ],
                cancellation.Token);

            try
            {
                await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                cancellation.Cancel();
                gate.ReleaseCommit.SetResult(true);

                (await completion).Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded);
                await using var context = await factory.CreateDbContextAsync();
                (await context.LlmModelCapabilityRules.CountAsync())
                    .Should()
                    .Be(1);
                LlmCapabilityCacheManager.GetRuleDefinitions()
                    .Should()
                    .ContainSingle(rule =>
                        rule.MatchValue == "gpt-cancelled-caller");
            }
            finally
            {
                gate.ReleaseCommit.TrySetResult(true);
            }
        }, interceptor: gate);
    }

    /// <summary>Ensures committed writes publish the cache projection.</summary>
    [Fact]
    public async Task RecordAsync_DoesNotPublishBeforeCommit()
    {
        var gate = new CommitGateInterceptor { Enabled = true };
        await this.WithWriterAsync(async (writer, _, _) =>
        {
            LlmCapabilityCacheManager.Clear();
            writer.TryRecordObservation(CreateObservation(), out var completion);
            await gate.CommitEntered.Task;
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
            completion.IsCompleted.Should().BeFalse(); gate.ReleaseCommit.SetResult(true);
            await completion;
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();
        }, interceptor: gate);
    }

    /// <summary>Ensures disabling publication prevents late projection publication.</summary>
    [Fact]
    public async Task RecordAsync_FailedCommit_DoesNotPublish()
    {
        var gate = new CommitGateInterceptor { Enabled = true, ThrowOnCommit = true };
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            LlmCapabilityCacheManager.Clear(); writer.TryRecordObservation(CreateObservation(), out var completion);
            var result = await completion; result.Status.Should().Be(PersistenceCompletionStatus.Failed);
            await using var context = await factory.CreateDbContextAsync();
            (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(0);
            LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
        }, interceptor: gate);
    }

    /// <summary>Ensures an unrelated unregister cannot disable the live writer.</summary>
    [Fact]
    public async Task Unregister_WrongWriter_DoesNotDisableRegisteredWriter()
    {
        await this.WithWriterAsync(async (writerA, factory, _) =>
        {
            await using var otherCoordinator = new PersistenceCoordinator(factory);
            var writerB = new LlmCapabilityPersistenceWriter(otherCoordinator);
            LlmCapabilityPersistenceRuntime.Register(writerA);
            try
            {
                LlmCapabilityPersistenceRuntime.Unregister(writerB);
                LlmCapabilityPersistenceRuntime.TryRecordObservation(CreateObservation(), out var completion);
                await completion;
                LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();
                LlmCapabilityPersistenceRuntime.Unregister(writerA);
                LlmCapabilityPersistenceRuntime.Register(writerB);
                LlmCapabilityCacheManager.Clear();
                LlmCapabilityPersistenceRuntime.TryRecordObservation(CreateObservation(), out completion);
                await completion;
                LlmCapabilityCacheManager.GetObservationDefinitions().Should().ContainSingle();
            }
            finally
            {
                LlmCapabilityPersistenceRuntime.Unregister(writerA);
                LlmCapabilityPersistenceRuntime.Unregister(writerB);
            }
        });
    }

    /// <summary>Ensures a correctly unregistered accepted write cannot publish late.</summary>
    [Fact]
    public async Task Unregister_CorrectWriter_BlocksPublicationAfterCommit()
    {
        var gate = new CommitGateInterceptor { Enabled = true };
        await this.WithWriterAsync(async (writer, factory, _) =>
        {
            LlmCapabilityCacheManager.Clear();
            LlmCapabilityPersistenceRuntime.Register(writer);
            try
            {
                LlmCapabilityPersistenceRuntime.TryRecordObservation(CreateObservation(), out var completion);
                await gate.CommitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                LlmCapabilityPersistenceRuntime.Unregister(writer);
                gate.ReleaseCommit.SetResult(true);
                var result = await completion;
                result.Status.Should().Be(
                    PersistenceCompletionStatus.Succeeded,
                    result.Error?.ToString());
                await using var context = await factory.CreateDbContextAsync();
                (await context.LlmModelCapabilityObservations.CountAsync()).Should().Be(1);
                LlmCapabilityCacheManager.GetObservationDefinitions().Should().BeEmpty();
            }
            finally
            {
                gate.ReleaseCommit.TrySetResult(true);
                LlmCapabilityPersistenceRuntime.Unregister(writer);
            }
        }, interceptor: gate);
    }

    private static LlmModelCapabilityObservation CreateObservation() => new()
    { Engine = "ChatGPT", ProviderScope = "OpenAI", EndpointScope = "https://api.openai.com/v1", ModelId = "gpt-test", ParameterName = "Temperature", StatusCode = 400, ProviderErrorCode = "unsupported_parameter", MessageExcerpt = "unsupported temperature" };

    /// <summary>Creates competing evidence for one model and one effort parameter.</summary>
    private static LlmModelCapabilityRule CreateEffortRule(string source, LlmCapabilitySupportState state)
    {
        return LlmModelCapabilityRule.CreateExactModel(
            "ChatGPT", "OpenAI", "https://api.openai.com/v1", "gpt-6.2-sol",
            LlmCapabilityParameterName.ReasoningEffort, state, source: source);
    }

    private static LlmModelCapabilityRule CreateRule(
        string modelId,
        LlmCapabilitySupportState supportState,
        string reason)
    {
        return LlmModelCapabilityRule.CreateExactModel(
            "ChatGPT",
            "OpenAI",
            "https://api.openai.com/v1",
            modelId,
            LlmCapabilityParameterName.Temperature,
            supportState,
            source: "Test",
            reason: reason);
    }

    private async Task WithWriterAsync(
        Func<LlmCapabilityPersistenceWriter, IDbContextFactory<EchoglossianDbContext>, string, Task> action,
        DbTransactionInterceptor? interceptor = null,
        Func<Task>? writeDequeuedBeforeClaimAsync = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        IDbContextFactory<EchoglossianDbContext> factory = interceptor is null
            ? new EchoglossianDbContextRuntimeFactory(directory)
            : new TestFactory(Path.Combine(directory, "Echoglossian.db"), interceptor);
        await using var coordinator = new PersistenceCoordinator(
            factory,
            delayAsync: delayAsync,
            writeDequeuedBeforeClaimAsync: writeDequeuedBeforeClaimAsync);
        try
        {
            if (interceptor is CommitGateInterceptor gate) { gate.Enabled = false; }
            await using (var context = await factory.CreateDbContextAsync()) { await context.Database.MigrateAsync(); }
            if (interceptor is CommitGateInterceptor enabledGate) { enabledGate.Enabled = true; }
            await action(new LlmCapabilityPersistenceWriter(coordinator), factory, directory);
        }
        finally { LlmCapabilityCacheManager.Clear(); SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    private sealed class TestFactory : IDbContextFactory<EchoglossianDbContext>
    {
        private readonly DbContextOptions<EchoglossianDbContext> options;
        internal TestFactory(string path, DbTransactionInterceptor interceptor) => this.options = new DbContextOptionsBuilder<EchoglossianDbContext>().UseSqlite($"Data Source={path}").AddInterceptors(interceptor).Options;
        public EchoglossianDbContext CreateDbContext() => new(this.options);
        public Task<EchoglossianDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) => Task.FromResult(this.CreateDbContext());
    }

    private sealed class CommitGateInterceptor : DbTransactionInterceptor
    {
        internal bool ThrowOnCommit { get; init; }
        internal bool Enabled { get; set; }
        internal TaskCompletionSource<bool> CommitEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource<bool> ReleaseCommit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!this.Enabled) { return result; }
            this.CommitEntered.TrySetResult(true);
            if (this.ThrowOnCommit) { throw new InvalidOperationException("commit failed"); }
            await this.ReleaseCommit.Task.WaitAsync(cancellationToken); return result;
        }
    }
}
