// <copyright file="QuestPlatePersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;

using Microsoft.EntityFrameworkCore;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Schedules cache-first QuestPlate reads through the shared persistence
///     coordinator. Worker payloads are managed QuestPlate clones only.
/// </summary>
internal sealed class QuestPlatePersistenceWriter
{
    private const string ReadDomain = "quest-plate-read";
    private readonly IPersistenceCoordinator coordinator;
    private readonly QuestPlateRuntimeCache cache;
    private readonly CancellationTokenSource cancellation = new();
    private int publicationEnabled = 1;

    /// <summary>Initializes a new instance of the writer.</summary>
    /// <param name="coordinator">The shared process-lifetime coordinator.</param>
    /// <param name="cache">The shared committed projection registry.</param>
    internal QuestPlatePersistenceWriter(IPersistenceCoordinator coordinator, QuestPlateRuntimeCache cache)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        this.cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    /// <summary>Stops cache publication for the owning runtime generation.</summary>
    internal void DisablePublication()
    {
        Interlocked.Exchange(ref this.publicationEnabled, 0);
        _ = this.cache.AdvanceGeneration();
        this.cancellation.Cancel();
    }

    /// <summary>Attempts a non-blocking cache-first QuestPlate lookup.</summary>
    /// <param name="probe">A game-thread-captured managed lookup payload.</param>
    /// <param name="scope">The captured translation reuse scope.</param>
    /// <param name="priority">The coordinator admission priority.</param>
    /// <param name="completion">The terminal operation completion.</param>
    /// <returns>The non-blocking admission outcome.</returns>
    internal PersistenceAdmissionStatus TryFind(
        QuestPlate probe,
        TranslationReuseScope scope,
        PersistencePriority priority,
        out Task<PersistenceReadResult<QuestPlate?>> completion,
        bool byName = false)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var capturedProbe = probe.Clone();
        var key = QuestPlateRuntimeCache.CreateKey(capturedProbe, scope, byName);
        if (this.cache.TryGet(capturedProbe, scope, out var cached, byName))
        {
            completion = Task.FromResult(new PersistenceReadResult<QuestPlate?>(PersistenceCompletionStatus.Succeeded, cached, null));
            return PersistenceAdmissionStatus.Joined;
        }

        var gate = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!this.cache.TryRegisterOrJoin(key, gate, out var generation, out var existing))
        {
            completion = ConvertReadCompletionAsync(existing!);
            return PersistenceAdmissionStatus.Joined;
        }

        var status = this.coordinator.TryScheduleRead(
            new PersistenceWorkKey(ReadDomain, key.Value),
            priority,
            async (context, token) =>
            {
                var revision = this.cache.WriteRevision;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, this.cancellation.Token);
                var candidates = await QuestPlatePersistencePolicy.LoadReadCandidatesAsync(context, capturedProbe, scope, linked.Token).ConfigureAwait(false);
                var projection = QuestPlatePersistencePolicy.SelectForRead(candidates, capturedProbe, scope, byName)?.Clone();
                return (Revision: revision, Projection: projection);
            },
            publish: null,
            out var readCompletion);

        _ = this.CompleteReadAsync(readCompletion, key, generation, gate);
        completion = ConvertReadCompletionAsync(gate.Task);
        return status;
    }

    /// <summary>Attempts a non-blocking coordinator-backed QuestPlate upsert.</summary>
    internal PersistenceAdmissionStatus TryPersist(
        QuestPlate plate,
        TranslationReuseScope scope,
        PersistencePriority priority,
        out Task<PersistenceWriteResult> completion)
    {
        ArgumentNullException.ThrowIfNull(plate);
        if (Volatile.Read(ref this.publicationEnabled) == 0)
        {
            completion = Task.FromResult(new PersistenceWriteResult(
                PersistenceCompletionStatus.Rejected, 0, null));
            return PersistenceAdmissionStatus.RejectedShutdown;
        }

        var captured = plate.Clone();
        var key = QuestPlateRuntimeCache.CreateKey(captured, scope);
        var gate = new TaskCompletionSource<QuestPlateRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!this.cache.TryRegisterWriteOrJoin(key, gate, out var generation, out var existing, out var readCompletion))
        {
            completion = this.SchedulePersistAfterJoinAsync(captured, scope, priority, existing!);
            return PersistenceAdmissionStatus.Joined;
        }

        if (readCompletion is not null)
        {
            completion = ConvertWriteCompletionAsync(gate.Task);
            _ = this.ScheduleDeferredPersistAsync(key, generation, gate, readCompletion, captured, priority);
            return PersistenceAdmissionStatus.Joined;
        }

        return this.SchedulePersist(key, generation, gate, captured, priority, out completion);
    }

    /// <summary>
    ///     Preserves a write that arrived while a same-key write was still
    ///     committing by admitting it after that owner reaches a terminal state.
    /// </summary>
    private async Task<PersistenceWriteResult> SchedulePersistAfterJoinAsync(
        QuestPlate captured,
        TranslationReuseScope scope,
        PersistencePriority priority,
        Task<QuestPlateRuntimeResult> joinedCompletion)
    {
        _ = await joinedCompletion.ConfigureAwait(false);
        _ = this.TryPersist(captured, scope, priority, out var completion);
        return await completion.ConfigureAwait(false);
    }

    private async Task ScheduleDeferredPersistAsync(
        QuestPlateRuntimeKey key,
        long generation,
        TaskCompletionSource<QuestPlateRuntimeResult> gate,
        Task<QuestPlateRuntimeResult> readCompletion,
        QuestPlate captured,
        PersistencePriority priority)
    {
        _ = await readCompletion.ConfigureAwait(false);
        if (!this.cache.TryPromoteDeferredWrite(key, generation, gate))
        {
            _ = gate.TrySetResult(new QuestPlateRuntimeResult(PersistenceCompletionStatus.Cancelled, null));
            return;
        }

        _ = this.SchedulePersist(key, generation, gate, captured, priority, out _);
    }

    private PersistenceAdmissionStatus SchedulePersist(
        QuestPlateRuntimeKey key,
        long generation,
        TaskCompletionSource<QuestPlateRuntimeResult> gate,
        QuestPlate captured,
        PersistencePriority priority,
        out Task<PersistenceWriteResult> completion)
    {

        QuestPlate? persisted = null;
        var status = this.coordinator.TryScheduleWrite(
            new PersistenceWriteRequest(
                new PersistenceWorkKey("quest-plate", key.Value),
                priority,
                async (context, token) =>
                {
                    var candidates = await QuestPlatePersistencePolicy.LoadSaveCandidatesAsync(context, captured, token).ConfigureAwait(false);
                    var local = QuestPlatePersistencePolicy.FilterSaveCandidates(
                        context.QuestPlate.Local.AsQueryable(), captured);
                    var existing = QuestPlatePersistencePolicy.SelectForSave(candidates.Union(local), captured);
                    if (existing is null && captured.Id > 0)
                    {
                        existing = await context.QuestPlate.FindAsync([captured.Id], token).ConfigureAwait(false);
                    }

                    // A merge reloads serialized rows. Filter that same input before
                    // provider failures can replace valid translations in SQLite.
                    if (existing is not null && !string.IsNullOrWhiteSpace(captured.CanonicalRowsAsText))
                    {
                        captured.UpdateFieldsFromText();
                    }

                    Echoglossian.RemoveFailedQuestTranslations(captured);
                    if (existing is null)
                    {
                        persisted = captured.Clone();
                        persisted.UpdateFieldsAsText();
                        context.QuestPlate.Update(persisted);
                        return PersistenceWriteMutation.ChangedResult;
                    }

                    var previousUpdate = existing.UpdatedDate;
                    Echoglossian.MergeQuestPlateValues(existing, captured);
                    // A partial update can inherit a provider notice from a stored canonical row.
                    Echoglossian.RemoveFailedQuestTranslations(existing);
                    existing.UpdatedDate = previousUpdate;
                    existing.UpdateFieldsAsText();
                    persisted = existing;
                    var entry = context.Entry(existing);
                    if (entry.State == EntityState.Unchanged)
                    {
                        return PersistenceWriteMutation.UnchangedResult;
                    }

                    existing.UpdatedDate = DateTime.Now;
                    return PersistenceWriteMutation.ChangedResult;
                },
                () =>
                {
                    if (persisted is not null && Volatile.Read(ref this.publicationEnabled) != 0)
                    {
                        this.cache.InvalidateAliases(key, generation, persisted);
                    }
                }),
            out var writeCompletion);

        completion = this.CompleteWriteAsync(writeCompletion, key, generation, gate, () => persisted);
        return status;
    }

    private static async Task<PersistenceReadResult<QuestPlate?>> ConvertReadCompletionAsync(
        Task<QuestPlateRuntimeResult> completion)
    {
        var result = await completion.ConfigureAwait(false);
        return new PersistenceReadResult<QuestPlate?>(result.Status, result.Projection, null);
    }

    private static async Task<PersistenceWriteResult> ConvertWriteCompletionAsync(
        Task<QuestPlateRuntimeResult> completion)
    {
        var result = await completion.ConfigureAwait(false);
        return new PersistenceWriteResult(result.Status, 0, null);
    }

    /// <summary>Publishes a read against the revision captured by the executing query.</summary>
    private async Task CompleteReadAsync(
        Task<PersistenceReadResult<(long Revision, QuestPlate? Projection)>> completion,
        QuestPlateRuntimeKey key,
        long generation,
        TaskCompletionSource<QuestPlateRuntimeResult> gate)
    {
        var result = await completion.ConfigureAwait(false);
        var succeeded = result.Status == PersistenceCompletionStatus.Succeeded;
        var projection = succeeded ? result.Value.Projection?.Clone() : null;
        var terminal = new QuestPlateRuntimeResult(result.Status, projection);
        var published = Volatile.Read(ref this.publicationEnabled) != 0 &&
            (succeeded
                ? this.cache.CompleteRead(key, generation, result.Value.Revision, terminal)
                : this.cache.Complete(key, generation, terminal));
        if (!published)
        {
            terminal = new QuestPlateRuntimeResult(PersistenceCompletionStatus.Cancelled, null);
        }

        _ = gate.TrySetResult(terminal);
    }

    private async Task<PersistenceWriteResult> CompleteWriteAsync(
        Task<PersistenceWriteResult> completion,
        QuestPlateRuntimeKey key,
        long generation,
        TaskCompletionSource<QuestPlateRuntimeResult> gate,
        Func<QuestPlate?> persisted)
    {
        var result = await completion.ConfigureAwait(false);
        var projection = result.Status is PersistenceCompletionStatus.Succeeded or PersistenceCompletionStatus.Unchanged
            ? persisted()?.Clone()
            : null;
        if (projection is not null)
        {
            Echoglossian.RemoveFailedQuestTranslations(projection);
        }

        this.CompleteCacheOperation(key, generation, gate, new QuestPlateRuntimeResult(result.Status, projection));
        return result;
    }

    private void CompleteCacheOperation(
        QuestPlateRuntimeKey key,
        long generation,
        TaskCompletionSource<QuestPlateRuntimeResult> gate,
        QuestPlateRuntimeResult terminal)
    {
        if (Volatile.Read(ref this.publicationEnabled) != 0)
        {
            _ = this.cache.Complete(key, generation, terminal);
        }

        _ = gate.TrySetResult(terminal);
    }
}

/// <summary>Contains pure QuestPlate read candidate and selection policy.</summary>
internal static class QuestPlatePersistencePolicy
{
    /// <summary>Selects a runtime row with the legacy QuestId/message/name fallback order.</summary>
    internal static QuestPlate? SelectForRead(
        IEnumerable<QuestPlate> candidates,
        QuestPlate probe,
        TranslationReuseScope scope,
        bool byName = false)
    {
        var hasQuestId = !string.IsNullOrWhiteSpace(probe.QuestId);
        if (hasQuestId)
        {
            var byId = Echoglossian.SelectPreferredQuestPlate(candidates.Where(row => row.QuestId == probe.QuestId), probe, scope);
            if (byId is not null)
            {
                return byId;
            }
        }

        if (byName)
        {
            return string.IsNullOrWhiteSpace(probe.QuestName)
                ? null
                : Echoglossian.SelectPreferredQuestPlate(candidates.Where(row =>
                    row.QuestName == probe.QuestName &&
                    (!hasQuestId || row.QuestId == probe.QuestId || string.IsNullOrEmpty(row.QuestId))),
                    probe, scope);
        }

        if (!string.IsNullOrWhiteSpace(probe.OriginalQuestMessage))
        {
            var messageCandidates = candidates.Where(row =>
                row.QuestName == probe.QuestName &&
                row.OriginalQuestMessage == probe.OriginalQuestMessage &&
                (!hasQuestId || row.QuestId == probe.QuestId || string.IsNullOrEmpty(row.QuestId)));
            var byMessage = Echoglossian.SelectPreferredQuestPlate(messageCandidates, probe, scope);
            if (byMessage is not null)
            {
                return byMessage;
            }
        }

        return hasQuestId || string.IsNullOrWhiteSpace(probe.QuestName)
            ? null
            : Echoglossian.SelectPreferredQuestPlate(candidates.Where(row => row.QuestName == probe.QuestName), probe, scope);
    }

    /// <summary>Loads the finite candidate set needed by the legacy read order.</summary>
    internal static Task<List<QuestPlate>> LoadReadCandidatesAsync(EchoglossianDbContext context, QuestPlate probe, TranslationReuseScope scope, CancellationToken cancellationToken)
    {
        return context.QuestPlate.AsNoTracking()
            .Where(row => row.TranslationLang == scope.TargetLanguageCode &&
                ((probe.QuestId != null && row.QuestId == probe.QuestId) ||
                 (probe.QuestName != null && row.QuestName == probe.QuestName)))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Loads the complete finite candidate set used by legacy save lookup.</summary>
    internal static Task<List<QuestPlate>> LoadSaveCandidatesAsync(EchoglossianDbContext context, QuestPlate probe, CancellationToken cancellationToken)
    {
        return FilterSaveCandidates(context.QuestPlate, probe).ToListAsync(cancellationToken);
    }

    /// <summary>Uses the same save-candidate filter for persisted and pending batch rows.</summary>
    internal static IQueryable<QuestPlate> FilterSaveCandidates(IQueryable<QuestPlate> rows, QuestPlate probe)
    {
        var query = rows.Where(row =>
            row.TranslationEngine == probe.TranslationEngine &&
            ((probe.QuestId != null && row.QuestId == probe.QuestId) ||
             (probe.QuestName != null && row.QuestName == probe.QuestName)));
        return string.IsNullOrWhiteSpace(probe.GameVersion)
            ? query
            : query.Where(row => row.GameVersion == probe.GameVersion);
    }

    /// <summary>Selects a row using the established QuestId, message, name order.</summary>
    internal static QuestPlate? SelectForSave(IEnumerable<QuestPlate> candidates, QuestPlate probe)
    {
        var hasQuestId = !string.IsNullOrWhiteSpace(probe.QuestId);
        var matching = candidates.Where(row => row.TranslationEngine == probe.TranslationEngine);
        if (hasQuestId)
        {
            var byId = Echoglossian.SelectPreferredQuestPlateForSave(matching.Where(row => row.QuestId == probe.QuestId), probe);
            if (byId is not null) return byId;
        }

        if (!string.IsNullOrWhiteSpace(probe.OriginalQuestMessage))
        {
            var byMessage = Echoglossian.SelectPreferredQuestPlateForSave(matching.Where(row => row.QuestName == probe.QuestName && row.OriginalQuestMessage == probe.OriginalQuestMessage && (!hasQuestId || string.IsNullOrEmpty(row.QuestId) || row.QuestId == probe.QuestId)), probe);
            if (byMessage is not null) return byMessage;
        }

        return Echoglossian.SelectPreferredQuestPlateForSave(matching.Where(row => row.QuestName == probe.QuestName && (!hasQuestId || string.IsNullOrEmpty(row.QuestId) || row.QuestId == probe.QuestId)), probe);
    }

    internal static bool Equivalent(QuestPlate left, QuestPlate right)
    {
        left.UpdateFieldsAsText();
        right.UpdateFieldsAsText();
        return left.QuestId == right.QuestId && left.QuestName == right.QuestName && left.OriginalQuestMessage == right.OriginalQuestMessage && left.OriginalLang == right.OriginalLang && left.TranslatedQuestName == right.TranslatedQuestName && left.TranslatedQuestMessage == right.TranslatedQuestMessage && left.TranslationLang == right.TranslationLang && left.TranslationEngine == right.TranslationEngine && left.GameVersion == right.GameVersion && left.QuestTextSheetName == right.QuestTextSheetName && left.SourceContentHash == right.SourceContentHash && left.CanonicalRowsAsText == right.CanonicalRowsAsText && left.ObjectivesAsText == right.ObjectivesAsText && left.TranslatedObjectivesAsText == right.TranslatedObjectivesAsText && left.SummariesAsText == right.SummariesAsText && left.TranslatedSummariesAsText == right.TranslatedSummariesAsText && left.SystemRowsAsText == right.SystemRowsAsText && left.TranslatedSystemRowsAsText == right.TranslatedSystemRowsAsText;
    }

    private static QuestPlate? SelectPreferred(IEnumerable<QuestPlate> candidates, QuestPlate probe, TranslationReuseScope scope)
    {
        using var enumerator = candidates
            .Where(row => scope.Matches(row.OriginalLang, row.TranslationLang, row.TranslationEngine) && RuntimeLanguageHelper.LanguagesMatch(row.OriginalLang, probe.OriginalLang) && (string.IsNullOrWhiteSpace(probe.SourceContentHash) || string.Equals(row.SourceContentHash, probe.SourceContentHash, StringComparison.Ordinal)))
            .OrderByDescending(row => IdentityScore(row, probe))
            .ThenByDescending(CompletenessScore)
            .ThenByDescending(row => row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
            .ThenByDescending(row => row.Id)
            .GetEnumerator();
        if (enumerator.MoveNext())
        {
            return enumerator.Current;
        }

        return null;
    }

    private static int IdentityScore(QuestPlate row, QuestPlate probe)
    {
        var score = 0;
        score += !string.IsNullOrWhiteSpace(probe.QuestId) && row.QuestId == probe.QuestId ? 256 : 0;
        score += !string.IsNullOrWhiteSpace(probe.SourceContentHash) && row.SourceContentHash == probe.SourceContentHash ? 128 : 0;
        score += !string.IsNullOrWhiteSpace(probe.QuestTextSheetName) && row.QuestTextSheetName == probe.QuestTextSheetName ? 64 : 0;
        score += !string.IsNullOrWhiteSpace(probe.GameVersion) && row.GameVersion == probe.GameVersion ? 32 : 0;
        score += !string.IsNullOrWhiteSpace(probe.OriginalQuestMessage) && row.OriginalQuestMessage == probe.OriginalQuestMessage ? 16 : 0;
        score += !string.IsNullOrWhiteSpace(probe.QuestName) && row.QuestName == probe.QuestName ? 8 : 0;
        score += !string.IsNullOrWhiteSpace(row.QuestId) ? 4 : 0;
        score += !string.IsNullOrWhiteSpace(row.SourceContentHash) ? 2 : 0;
        return score + (!string.IsNullOrWhiteSpace(row.QuestTextSheetName) ? 1 : 0);
    }

    private static int CompletenessScore(QuestPlate row)
    {
        row.UpdateFieldsFromText();
        var score = 0;
        score += !string.IsNullOrWhiteSpace(row.TranslatedQuestName) ? 64 : 0;
        score += !string.IsNullOrWhiteSpace(row.TranslatedQuestMessage) ? 64 : 0;
        score += Math.Min(row.TranslatedObjectiveRowsByKey.Count, 32) * 4;
        score += Math.Min(row.TranslatedSummaryRowsByKey.Count, 32) * 4;
        score += Math.Min(row.TranslatedSystemRowsByKey.Count, 32) * 4;
        score += Math.Min(row.CanonicalRows.Count, 32) * 2;
        score += !string.IsNullOrWhiteSpace(row.QuestTextSheetName) ? 8 : 0;
        score += !string.IsNullOrWhiteSpace(row.SourceContentHash) ? 8 : 0;
        return score;
    }
}
