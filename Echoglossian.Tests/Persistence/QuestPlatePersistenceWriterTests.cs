// <copyright file="QuestPlatePersistenceWriterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;
using Echoglossian.Properties;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Xunit;

namespace Echoglossian.Tests.Persistence;

/// <summary>
///     Verifies the coordinator-backed QuestPlate projection contract against
///     a real temporary SQLite database.
/// </summary>
public sealed class QuestPlatePersistenceWriterTests
{
    /// <summary>Checks that the detached journal projection can recover individual fields without changing stored rows on read.</summary>
    /// <param name="deepLNotice">Whether the stored failure is the multiline DeepL upgrade notice.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TryFind_LegacyProviderFailures_KeepValidRowsAndAllowRecovery(bool deepLNotice)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            var unavailable = deepLNotice
                ? "You're using an older version of DeepL. To continue using the app, please update to the latest version.\r\n" +
                  "Está a utilizar uma versão mais antiga do DeepL. Para continuar a utilizar a aplicação, atualize-a para a versão mais recente."
                : Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey;
            var plate = CreatePlate();
            plate.TranslatedQuestName = unavailable;
            plate.CanonicalRows.Add(new QuestPlateCanonicalRow(
                QuestPlateCanonicalRowSection.Summary, "SEQ_01", plate.OriginalQuestMessage!, 1, true, unavailable));
            plate.CanonicalRows.Add(new QuestPlateCanonicalRow(
                QuestPlateCanonicalRowSection.Objective, "TODO_01", "Talk to Krile.", 1, false, "Fale com Krile."));
            plate.UpdateFieldsAsText();
            var popup = new QuestPopupText
            {
                SurfaceName = "JournalAccept",
                OriginalTitle = "Quest original",
                OriginalBody = "Meet the guide.",
                OriginalLang = "en",
                TranslatedTitle = "Missão traduzida",
                TranslatedBody = "[Translation Error: HTTP 401]",
                TranslationLang = "pt-BR",
                TranslationEngine = 1,
                GameVersion = "7.4",
            };
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(plate);
                context.QuestPopupTexts.Add(popup);
                await context.SaveChangesAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);
            var probe = CreatePlate();
            Assert.Equal(PersistenceAdmissionStatus.Accepted,
                writer.TryFind(probe, scope, PersistencePriority.Interactive, out var read));
            var projection = (await read.WaitAsync(TimeSpan.FromSeconds(5))).Value;
            Assert.NotNull(projection);
            Assert.Null(projection.TranslatedQuestName);
            Assert.False(projection.TryGetTranslatedSummaryText("SEQ_01", plate.OriginalQuestMessage, out _));
            Assert.True(cache.TryGet(probe, scope, out var cached));
            cached.UpdateFieldsFromText();
            Assert.True(string.IsNullOrEmpty(cached.TranslatedQuestMessage));
            Assert.Equal("Fale com Krile.", cached.TranslatedObjectiveRowsByKey["TODO_01"]);

            await using (var context = await factory.CreateDbContextAsync())
            {
                var projectedPopup = await Echoglossian.ReadQuestPopupAsync(context, popup, scope, CancellationToken.None);
                Assert.NotNull(projectedPopup);
                Assert.Equal("Missão traduzida", projectedPopup.TranslatedTitle);
                Assert.Null(projectedPopup.TranslatedBody);
                var stored = await context.QuestPlate.AsNoTracking().SingleAsync();
                Assert.Equal(unavailable, stored.TranslatedQuestName);
                Assert.Equal(unavailable, stored.TranslatedQuestMessage);
                Assert.Equal(popup.TranslatedBody, (await context.QuestPopupTexts.SingleAsync()).TranslatedBody);
            }

            projection.TranslatedQuestName = "Título recuperado";
            _ = writer.TryPersist(projection, scope, PersistencePriority.Interactive, out var write);
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.True(cache.TryGet(probe, scope, out var repaired));
            Assert.Equal("Título recuperado", repaired.TranslatedQuestName);
            Assert.True(string.IsNullOrEmpty(repaired.TranslatedQuestMessage));
            Assert.Equal("Fale com Krile.", repaired.TranslatedObjectiveRowsByKey["TODO_01"]);

            // Inspect SQLite before the later body repair can hide a failed merge.
            await using (var context = await factory.CreateDbContextAsync())
            {
                var stored = await context.QuestPlate.AsNoTracking().SingleAsync();
                Assert.Equal("Título recuperado", stored.TranslatedQuestName);
                Assert.True(string.IsNullOrEmpty(stored.TranslatedQuestMessage));
                stored.UpdateFieldsFromText();
                Assert.Null(Assert.Single(stored.CanonicalRows, row => row.RowKey == "SEQ_01").TranslatedText);
                Assert.Equal("Fale com Krile.", stored.TranslatedObjectiveRowsByKey["TODO_01"]);
            }

            var acceptance = CreatePlate();
            acceptance.TranslatedQuestName = repaired.TranslatedQuestName;
            acceptance.TranslatedQuestMessage = "Descrição recuperada.";
            _ = writer.TryPersist(acceptance, scope, PersistencePriority.Interactive, out var bodyWrite);
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await bodyWrite.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.True(cache.TryGet(probe, scope, out var completed));
            Assert.Equal("Descrição recuperada.", completed.TranslatedQuestMessage);

            await using var reopened = await factory.CreateDbContextAsync();
            var persisted = await reopened.QuestPlate.AsNoTracking().SingleAsync();
            Assert.Equal("Descrição recuperada.", persisted.TranslatedQuestMessage);
            persisted.UpdateFieldsFromText();
            Assert.Equal("Descrição recuperada.", persisted.TranslatedSummaryRowsByKey["SEQ_01"]);
            Assert.Equal("Título recuperado", persisted.TranslatedQuestName);
            Assert.Equal("Fale com Krile.", persisted.TranslatedObjectiveRowsByKey["TODO_01"]);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Checks the stored row before a read projection can hide provider failures.</summary>
    /// <param name="merge">Whether a valid title and sequence already exist.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TryPersist_MixedProviderResults_WritesOnlyValidTranslations(bool merge)
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                if (merge)
                {
                    var stored = CreatePlate();
                    stored.CanonicalRows.Add(new QuestPlateCanonicalRow(
                        QuestPlateCanonicalRowSection.Summary, "SEQ_01", stored.OriginalQuestMessage!, 1, true, "Mensagem traduzida"));
                    stored.UpdateFieldsAsText();
                    context.QuestPlate.Add(stored);
                    await context.SaveChangesAsync();
                }
            }

            var unavailable = Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey;
            var incoming = CreatePlate();
            incoming.TranslatedQuestName = unavailable;
            incoming.CanonicalRows.Add(new QuestPlateCanonicalRow(
                QuestPlateCanonicalRowSection.Summary, "SEQ_01", incoming.OriginalQuestMessage!, 1, true, "[Translation Error: HTTP 401]"));
            incoming.CanonicalRows.Add(new QuestPlateCanonicalRow(
                QuestPlateCanonicalRowSection.Objective, "TODO_01", "Talk to Krile.", 1, false, "Fale com Krile."));
            incoming.UpdateFieldsAsText();
            if (merge)
            {
                // Exercise the serialized payload that the merge reloads.
                incoming.CanonicalRows.Clear();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);
            _ = writer.TryPersist(incoming, scope, PersistencePriority.Interactive, out var write);
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.Equal(unavailable, incoming.TranslatedQuestName);

            await using var verification = await factory.CreateDbContextAsync();
            var persisted = await verification.QuestPlate.AsNoTracking().SingleAsync();
            Assert.Equal(merge ? "Missão traduzida" : null, persisted.TranslatedQuestName);
            Assert.Equal(merge ? "Mensagem traduzida" : string.Empty, persisted.TranslatedQuestMessage);
            persisted.UpdateFieldsFromText();
            var sequence = Assert.Single(persisted.CanonicalRows, row => row.RowKey == "SEQ_01");
            Assert.Equal(merge ? "Mensagem traduzida" : null, sequence.TranslatedText);
            Assert.Equal("Fale com Krile.", persisted.TranslatedObjectiveRowsByKey["TODO_01"]);
            Assert.True(cache.TryGet(incoming, scope, out var cached));
            Assert.Equal(persisted.TranslatedQuestName, cached.TranslatedQuestName);
            Assert.Equal(persisted.TranslatedQuestMessage, cached.TranslatedQuestMessage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Protects an existing SEQ from mismatched, redundant or failed popup writes.</summary>
    /// <param name="sameSource">Whether the incoming body belongs to the current step.</param>
    /// <param name="validStored">Whether the stored SEQ is already translated.</param>
    /// <param name="validIncoming">Whether the incoming body is a usable translation.</param>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void MergeQuestPlateValues_FlatBody_ProtectsUnrelatedOrValidSequence(
        bool sameSource, bool validStored, bool validIncoming)
    {
        var target = CreatePlate();
        var original = target.OriginalQuestMessage!;
        var existing = validStored ? "Descrição válida." : "[Translation Error: HTTP 401]";
        target.CanonicalRows.Add(new QuestPlateCanonicalRow(
            QuestPlateCanonicalRowSection.Summary, "SEQ_01", original, 1, true, existing));
        target.UpdateFieldsAsText();
        var incoming = CreatePlate();
        incoming.OriginalQuestMessage = sameSource ? original : "A different stage.";
        incoming.TranslatedQuestMessage = validIncoming ? "Outra descrição." : "[Translation Error: HTTP 403]";

        Echoglossian.MergeQuestPlateValues(target, incoming);
        target.UpdateFieldsAsText();
        target.UpdateFieldsFromText();

        Assert.Equal(original, target.OriginalQuestMessage);
        Assert.Equal(existing, target.TranslatedQuestMessage);
        Assert.Equal(existing, Assert.Single(target.CanonicalRows).TranslatedText);
    }

    /// <summary>Checks serialized text and row-key maps used by older quest records.</summary>
    [Fact]
    public void SelectForRead_LegacyMaps_DiscardsOnlyProviderErrors()
    {
        var plate = CreatePlate();
        plate.TranslatedSummariesAsText = """{"First":"[Translation Error: HTTP 401]","Second":"Segundo"}""";
        plate.TranslatedObjectiveRowsByKeyAsText = """{"TODO_01":"[Translation Error: HTTP 402]","TODO_02":"Fale com Krile."}""";
        var projection = QuestPlatePersistencePolicy.SelectForRead(
            [plate], CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));

        Assert.NotNull(projection);
        projection.UpdateFieldsFromText();
        Assert.Equal("Segundo", Assert.Single(projection.TranslatedSummaries).Value);
        Assert.Equal("Fale com Krile.", Assert.Single(projection.TranslatedObjectiveRowsByKey).Value);
        Assert.Equal("Missão traduzida", projection.TranslatedQuestName);
    }

    /// <summary>
    ///     Ensures a cache miss schedules one asynchronous lookup and publishes
    ///     its immutable projection only after the read completes.
    /// </summary>
    [Fact]
    public async Task TryFind_CacheMiss_PublishesOnlyAfterAsyncReadCompletes()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(CreatePlate());
                await context.SaveChangesAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var probe = CreatePlate();
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);

            Assert.False(cache.TryGet(probe, scope, out _));
            Assert.Equal(
                PersistenceAdmissionStatus.Accepted,
                writer.TryFind(probe, scope, PersistencePriority.Background, out var completion));

            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.True(cache.TryGet(probe, scope, out var projection));
            Assert.Equal("Missão traduzida", projection.TranslatedQuestName);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures a same-key request joins the cache-owned operation instead
    ///     of admitting a second coordinator query.
    /// </summary>
    [Fact]
    public void TryFind_SameCanonicalKey_JoinsExistingOperation()
    {
        var cache = new QuestPlateRuntimeCache();
        var key = QuestPlateRuntimeCache.CreateKey(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));
        var first = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(cache.TryRegister(key, first.Task));
        Assert.False(cache.TryRegister(key, Task.FromResult(default(QuestPlateRuntimeResult))));
        Assert.True(cache.TryGetCompletion(key, out var completion));
        Assert.Same(first.Task, completion);
    }

    /// <summary>
    ///     Ensures an upsert claimed while a same-key read is queued remains
    ///     the key owner until its committed terminal result, rather than being
    ///     discarded as an ordinary read join.
    /// </summary>
    [Fact]
    public void RuntimeCache_ReadThenWrite_ClaimsOneDeferredWriteUntilTerminalCommit()
    {
        var cache = new QuestPlateRuntimeCache();
        var key = QuestPlateRuntimeCache.CreateKey(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));
        var read = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(cache.TryRegister(key, read, out var generation));
        Assert.True(cache.TryRegisterWriteOrJoin(key, write, out var writeGeneration, out var joined, out var readCompletion));
        Assert.Equal(generation, writeGeneration);
        Assert.Null(joined);
        Assert.Same(read.Task, readCompletion);

        Assert.True(cache.Complete(key, generation, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, null)));
        Assert.True(cache.TryPromoteDeferredWrite(key, generation, write));
        Assert.True(cache.Complete(key, generation, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, CreatePlate())));
        Assert.True(cache.TryGet(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true), out var projection));
        Assert.Equal("Missão traduzida", projection.TranslatedQuestName);
    }

    /// <summary>
    ///     Ensures a deferred write remains owned after its read terminal
    ///     cooldown expires, so a competing lookup cannot evict it before the
    ///     deferred coordinator write is promoted and completed.
    /// </summary>
    [Fact]
    public async Task RuntimeCache_DeferredWrite_SurvivesReadCooldownUntilPromotion()
    {
        var now = DateTimeOffset.UnixEpoch;
        var cache = new QuestPlateRuntimeCache(() => now, TimeSpan.FromSeconds(1));
        var key = QuestPlateRuntimeCache.CreateKey(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));
        var read = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(cache.TryRegister(key, read, out var generation));
        Assert.True(cache.TryRegisterWriteOrJoin(key, write, out _, out var joinedWrite, out var readCompletion));
        Assert.Null(joinedWrite);
        Assert.Same(read.Task, readCompletion);
        Assert.True(cache.Complete(key, generation, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, null)));

        now = now.AddSeconds(1);
        var competingLookup = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.False(cache.TryRegisterOrJoin(key, competingLookup, out _, out var joinedLookup));
        Assert.Same(read.Task, joinedLookup);
        var competingWrite = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.False(cache.TryRegisterWriteOrJoin(key, competingWrite, out _, out var joinedDeferredWrite, out _));
        Assert.Same(write.Task, joinedDeferredWrite);

        Assert.True(cache.TryPromoteDeferredWrite(key, generation, write));
        var committed = CreatePlate();
        Assert.True(cache.Complete(key, generation, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, committed)));
        Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.Task).Status);
        Assert.True(cache.TryGet(committed, new TranslationReuseScope("en", "pt-BR", 1, true), out var projection));
        Assert.Equal(committed.TranslatedQuestName, projection.TranslatedQuestName);
    }

    /// <summary>
    ///     Ensures a commit-only legacy merge advances and publishes the
    ///     persisted timestamp instead of exposing an uncommitted projection.
    /// </summary>
    [Fact]
    public async Task TryPersist_IdenticalExistingRow_CommitsLegacyTimestampBeforeCachePublication()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            var stored = CreatePlate();
            stored.UpdatedDate = DateTime.UtcNow.AddDays(-1);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(stored);
                await context.SaveChangesAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var incoming = CreatePlate();
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);

            Assert.Equal(PersistenceAdmissionStatus.Accepted, writer.TryPersist(incoming, scope, PersistencePriority.Background, out var completion));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.True(cache.TryGet(incoming, scope, out var cached));
            Assert.True(cached.UpdatedDate > stored.UpdatedDate);
            await using var verification = await factory.CreateDbContextAsync();
            var persisted = await verification.QuestPlate.SingleAsync();
            Assert.Equal(persisted.UpdatedDate, cached.UpdatedDate);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures a write arriving behind a same-key read is serialized through
    ///     the registry and persists its requested translation after the read's
    ///     terminal miss.
    /// </summary>
    [Fact]
    public async Task TryFind_ThenTryPersist_SameKey_CommitsDeferredUpsert()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var incoming = CreatePlate();
            incoming.TranslatedQuestMessage = "Persistida após leitura";
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);

            Assert.Equal(PersistenceAdmissionStatus.Accepted, writer.TryFind(incoming, scope, PersistencePriority.Background, out var read));
            Assert.Equal(PersistenceAdmissionStatus.Joined, writer.TryPersist(incoming, scope, PersistencePriority.Background, out var write));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await read.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            await using var verification = await factory.CreateDbContextAsync();
            Assert.Equal("Persistida após leitura", (await verification.QuestPlate.SingleAsync()).TranslatedQuestMessage);
            Assert.True(cache.TryGet(incoming, scope, out var cached));
            Assert.Equal("Persistida após leitura", cached.TranslatedQuestMessage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures a terminal empty operation blocks frame-style retry only until
    ///     the injected cooldown clock expires.
    /// </summary>
    [Fact]
    public void RuntimeCache_EmptyCompletion_AdmitsRetryAfterCooldown()
    {
        var now = DateTimeOffset.UnixEpoch;
        var cache = new QuestPlateRuntimeCache(() => now, TimeSpan.FromSeconds(1));
        var key = QuestPlateRuntimeCache.CreateKey(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));
        var first = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.True(cache.TryRegister(key, first, out var generation));
        Assert.True(cache.Complete(key, generation, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, null)));
        Assert.True(cache.TryGetCompletion(key, out _));

        now = now.AddSeconds(1);
        Assert.False(cache.TryGetCompletion(key, out _));
        Assert.True(cache.TryRegister(key, new TaskCompletionSource<QuestPlateRuntimeResult>(), out _));
    }

    /// <summary>
    ///     Ensures a generation replacement atomically rejects an old owner and
    ///     lets the replacement own the same key.
    /// </summary>
    [Fact]
    public void RuntimeCache_ReloadRace_DoesNotPublishOrBlockReplacement()
    {
        var cache = new QuestPlateRuntimeCache();
        var key = QuestPlateRuntimeCache.CreateKey(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true));
        var oldOwner = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(cache.TryRegister(key, oldOwner, out var oldGeneration));

        _ = cache.AdvanceGeneration();
        var replacement = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(cache.TryRegister(key, replacement, out var replacementGeneration));
        Assert.False(cache.Complete(key, oldGeneration, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, CreatePlate())));
        Assert.True(cache.Complete(key, replacementGeneration, new QuestPlateRuntimeResult(PersistenceCompletionStatus.Succeeded, CreatePlate())));
        Assert.True(cache.TryGet(CreatePlate(), new TranslationReuseScope("en", "pt-BR", 1, true), out _));
    }

    /// <summary>
    ///     Ensures the async read policy retains the legacy message fallback
    ///     exclusion for a row belonging to a different canonical QuestId.
    /// </summary>
    [Fact]
    public void SelectForRead_QuestIdMiss_DoesNotReuseDifferentQuestIdMessageRow()
    {
        var probe = CreatePlate();
        var other = CreatePlate();
        other.QuestId = "other";
        other.Id = 99;

        var selected = QuestPlatePersistencePolicy.SelectForRead(
            [other],
            probe,
            new TranslationReuseScope("en", "pt-BR", 1, true));

        Assert.Null(selected);
    }

    /// <summary>
    ///     Ensures the coordinator-backed write merges a later translation and
    ///     publishes the committed result to the shared projection.
    /// </summary>
    [Fact]
    public async Task TryPersist_ExistingRow_MergesAndPublishesAfterCommit()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(CreatePlate());
                await context.SaveChangesAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var incoming = CreatePlate();
            incoming.TranslatedQuestMessage = "Mensagem nova";
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);

            Assert.Equal(PersistenceAdmissionStatus.Accepted, writer.TryPersist(incoming, scope, PersistencePriority.Background, out var completion));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await completion.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.True(cache.TryGet(incoming, scope, out var cached));
            Assert.Equal("Mensagem nova", cached.TranslatedQuestMessage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    ///     Ensures a completed write releases ownership for a later field
    ///     update while retaining the committed projection for cache readers.
    /// </summary>
    [Fact]
    public async Task TryPersist_AfterCompletedWrite_PersistsLaterFieldUpdate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
            }
            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);
            var canonical = CreatePlate();
            canonical.TranslatedQuestName = null;
            canonical.TranslatedQuestMessage = null;
            Assert.Equal(PersistenceAdmissionStatus.Accepted, writer.TryPersist(canonical, scope, PersistencePriority.Background, out var first));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await first.WaitAsync(TimeSpan.FromSeconds(5))).Status);

            var later = CreatePlate();
            later.TranslatedQuestName = "Missão posterior";
            later.TranslatedQuestMessage = "Mensagem posterior";
            later.ObjectiveRowsByKey["TODO#0"] = "Objetivo original";
            later.SetTranslatedObjectiveText("TODO#0", "Objetivo original", "Objetivo posterior");
            later.SummaryRowsByKey["SEQ#0"] = "Resumo original";
            later.SetTranslatedSummaryText("SEQ#0", "Resumo original", "Resumo posterior");
            later.SystemRowsByKey["SYSTEM#0"] = "Sistema original";
            later.SetTranslatedSystemText("SYSTEM#0", "Sistema original", "Sistema posterior");
            Assert.Equal(PersistenceAdmissionStatus.Accepted, writer.TryPersist(later, scope, PersistencePriority.Background, out var second));
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await second.WaitAsync(TimeSpan.FromSeconds(5))).Status);

            await using var verification = await factory.CreateDbContextAsync();
            var persisted = await verification.QuestPlate.SingleAsync();
            persisted.UpdateFieldsFromText();
            Assert.Equal("Missão posterior", persisted.TranslatedQuestName);
            Assert.Equal("Mensagem posterior", persisted.TranslatedQuestMessage);
            Assert.Equal("Objetivo posterior", persisted.TranslatedObjectiveRowsByKey["TODO#0"]);
            Assert.Equal("Resumo posterior", persisted.TranslatedSummaryRowsByKey["SEQ#0"]);
            Assert.Equal("Sistema posterior", persisted.TranslatedSystemRowsByKey["SYSTEM#0"]);
            Assert.True(cache.TryGet(later, scope, out var cached));
            Assert.Equal("Mensagem posterior", cached.TranslatedQuestMessage);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies name fallback and cache invalidation across committed writes.</summary>
    [Fact]
    public async Task NameLookup_ReusesLegacyRowAndRefreshesAfterCanonicalCommit()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            var legacy = CreatePlate();
            legacy.QuestId = null;
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(legacy);
                await context.SaveChangesAsync();
            }

            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);
            var name = CreatePlate();
            name.OriginalQuestMessage = string.Empty;
            _ = writer.TryFind(name, scope, PersistencePriority.Interactive, out var full);
            Assert.Null((await full.WaitAsync(TimeSpan.FromSeconds(5))).Value);
            _ = writer.TryFind(name, scope, PersistencePriority.Interactive, out var byName, byName: true);
            Assert.Equal(legacy.Id, (await byName.WaitAsync(TimeSpan.FromSeconds(5))).Value?.Id);

            var canonical = CreatePlate();
            canonical.TranslatedQuestName = "Nome atualizado";
            _ = writer.TryPersist(canonical, scope, PersistencePriority.Interactive, out var write);
            Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.WaitAsync(TimeSpan.FromSeconds(5))).Status);
            Assert.False(cache.TryGet(name, scope, out _, byName: true));

            _ = writer.TryFind(name, scope, PersistencePriority.Interactive, out byName, byName: true);
            var refreshed = (await byName.WaitAsync(TimeSpan.FromSeconds(5))).Value;
            Assert.Equal(legacy.Id, refreshed?.Id);
            Assert.Equal("Nome atualizado", refreshed?.TranslatedQuestName);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Verifies a read queued before a write uses the revision at execution.</summary>
    [Fact]
    public async Task TryFind_WriteCommitsWhileReadIsQueued_PublishesFreshProjection()
    {
        var directory = Path.Combine(Path.GetTempPath(), "EchoglossianTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var factory = new EchoglossianDbContextRuntimeFactory(directory);
            var probe = CreatePlate();
            await using (var context = await factory.CreateDbContextAsync())
            {
                await context.Database.MigrateAsync();
                context.QuestPlate.Add(probe.Clone());
                await context.SaveChangesAsync();
            }

            var timeout = TimeSpan.FromSeconds(5);
            await using var coordinator = new PersistenceCoordinator(factory, CreateOptions());
            var cache = new QuestPlateRuntimeCache();
            var writer = new QuestPlatePersistenceWriter(coordinator, cache);
            var scope = new TranslationReuseScope("en", "pt-BR", 1, true);
            var readerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            try
            {
                Assert.Equal(PersistenceAdmissionStatus.Accepted, coordinator.TryScheduleRead(
                    new PersistenceWorkKey("test-reader", "hold"),
                    PersistencePriority.Interactive,
                    async (_, token) =>
                    {
                        readerStarted.SetResult();
                        await releaseReader.Task.WaitAsync(token);
                        return true;
                    },
                    publish: null,
                    out _));
                await readerStarted.Task.WaitAsync(timeout);

                Assert.Equal(PersistenceAdmissionStatus.Accepted,
                    writer.TryFind(probe, scope, PersistencePriority.Interactive, out var queuedRead));
                var otherQuest = CreatePlate();
                otherQuest.QuestId = "43";
                otherQuest.QuestName = "Other quest";
                otherQuest.SourceContentHash = "hash-43";
                Assert.Equal(PersistenceAdmissionStatus.Accepted,
                    writer.TryPersist(otherQuest, scope, PersistencePriority.Interactive, out var write));
                Assert.Equal(PersistenceCompletionStatus.Succeeded, (await write.WaitAsync(timeout)).Status);

                releaseReader.SetResult();
                var result = await queuedRead.WaitAsync(timeout);
                Assert.Equal(PersistenceCompletionStatus.Succeeded, result.Status);
                Assert.Equal(probe.TranslatedQuestName, result.Value?.TranslatedQuestName);
                Assert.True(cache.TryGet(probe, scope, out _));
            }
            finally
            {
                releaseReader.TrySetResult();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Creates a stable canonical QuestPlate fixture.</summary>
    /// <returns>The requested quest plate.</returns>
    private static QuestPlate CreatePlate()
    {
        return new QuestPlate(
            "Quest original",
            "Mensagem original",
            "en",
            "Missão traduzida",
            "Mensagem traduzida",
            "42",
            "pt-BR",
            1,
            DateTime.UtcNow,
            DateTime.UtcNow,
            "7.4")
        {
            SourceContentHash = "hash-42",
            QuestTextSheetName = "quest/042",
        };
    }

    /// <summary>Creates deterministic bounded coordinator options.</summary>
    /// <returns>The configured options.</returns>
    private static PersistenceCoordinatorOptions CreateOptions()
    {
        return new PersistenceCoordinatorOptions(8, 8, 1, 32, TimeSpan.FromMilliseconds(1), 1, [], 4, 1, TimeSpan.FromSeconds(5));
    }
}
