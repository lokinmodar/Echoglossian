// <copyright file="TranslationFailurePersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;

using Microsoft.EntityFrameworkCore;

namespace Echoglossian.DBHelpers;

/// <summary>Schedules exact persistent translation failures through the shared coordinator.</summary>
internal sealed class TranslationFailurePersistenceWriter
{
    private static readonly TimeSpan PreloadRetryDelay = TimeSpan.FromSeconds(5);
    private const string WriteDomain = "translation-failure-write";

    private readonly CancellationTokenSource cancellation = new();
    private readonly IPersistenceCoordinator coordinator;
    private readonly object publicationGate = new();
    private bool publicationEnabled = true;

    /// <summary>Initializes a new instance of the writer.</summary>
    internal TranslationFailurePersistenceWriter(IPersistenceCoordinator coordinator)
    {
        this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>Gets cancellation for the owning plugin lifetime.</summary>
    internal CancellationToken ShutdownToken => this.cancellation.Token;

    /// <summary>
    ///     Waits for the committed startup projection while observing both the
    ///     caller lifetime and writer retirement.
    /// </summary>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>A task completed after preload publication.</returns>
    internal async Task WaitUntilPreloadedAsync(
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            this.ShutdownToken);
        await TranslationFailureCacheManager.WaitUntilPreloadedAsync(
                linked.Token)
            .ConfigureAwait(false);
    }

    /// <summary>Prevents late publication and retires startup preload.</summary>
    internal void DisablePublication()
    {
        lock (this.publicationGate)
        {
            this.publicationEnabled = false;
        }

        this.cancellation.Cancel();
    }

    /// <summary>
    ///     Retries the startup failure projection until committed data is
    ///     available or shutdown begins.
    /// </summary>
    /// <returns>A task completed after projection publication or shutdown.</returns>
    internal async Task PreloadAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !TranslationFailureCacheManager.IsPreloaded)
            {
                var generation = TranslationFailureCacheManager.Generation;
                var admission = this.coordinator.TryScheduleRead(
                    new PersistenceWorkKey(
                        "translation-failure-preload",
                        generation.ToString(CultureInfo.InvariantCulture)),
                    PersistencePriority.Background,
                    async (context, token) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            token,
                            this.ShutdownToken);
                        var rows = await context.Set<TranslationFailure>()
                            .AsNoTracking()
                            .Where(static row => row.SourceTextHash != null && row.SourceTextHash != string.Empty)
                            .OrderBy(static row => row.Id)
                            .ToListAsync(linked.Token)
                            .ConfigureAwait(false);
                        return rows
                            .Where(static row =>
                                TranslationPersistenceGuard.IsPersistentFailureReason(
                                    row.FailureReason))
                            .Select(Clone)
                            .ToArray();
                    },
                    rows => this.Publish(() =>
                        TranslationFailureCacheManager.PublishPreloaded(
                            rows,
                            generation)),
                    out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    TranslationFailureCacheManager.IsPreloaded)
                {
                    return;
                }

                await Task.Delay(PreloadRetryDelay, this.ShutdownToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (this.ShutdownToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Schedules a coalesced background upsert without blocking a caller.</summary>
    internal PersistenceAdmissionStatus TryPersist(
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        string failureReason,
        string? originContext,
        out Task<PersistenceWriteResult> completion)
    {
        var sourceHash = TranslationFailureKey.ComputeSourceTextHash(sourceText);
        var normalizedSource = RuntimeLanguageHelper.NormalizeLanguage(sourceLanguage);
        var normalizedTarget = RuntimeLanguageHelper.NormalizeLanguage(targetLanguage);
        var generation = TranslationFailureCacheManager.Generation;
        TranslationFailure? committed = null;
        var identity = BuildIdentity(
            sourceHash,
            sourceText,
            normalizedSource,
            normalizedTarget,
            translationEngine);
        lock (this.publicationGate)
        {
            if (!this.publicationEnabled)
            {
                completion = Task.FromResult(new PersistenceWriteResult(
                    PersistenceCompletionStatus.Rejected,
                    0,
                    null));
                return PersistenceAdmissionStatus.RejectedShutdown;
            }

            TranslationFailureCacheManager.RememberTransientFailure(
                sourceText,
                normalizedSource,
                normalizedTarget,
                translationEngine,
                failureReason,
                TimeSpan.FromMinutes(5));

            return this.coordinator.TryScheduleWrite(
                new PersistenceWriteRequest(
                    new PersistenceWorkKey(WriteDomain, identity),
                    PersistencePriority.Background,
                    async (context, cancellationToken) =>
                    {
                        var existing = await context.Set<TranslationFailure>()
                            .FirstOrDefaultAsync(
                                row =>
                                    row.SourceTextHash == sourceHash &&
                                    row.SourceText == sourceText &&
                                    row.SourceLanguage == normalizedSource &&
                                    row.TargetLanguage == normalizedTarget &&
                                    row.TranslationEngine == translationEngine,
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (existing is not null)
                        {
                            existing.FailureReason = failureReason;
                            existing.LastSeenOrigin = originContext;
                            existing.FirstSeenOrigin ??= originContext;
                            existing.FailureCount++;
                            existing.UpdatedDate = DateTime.UtcNow;
                            committed = Clone(existing);
                        }
                        else
                        {
                            var inserted = new TranslationFailure
                            {
                                SourceText = sourceText,
                                SourceTextHash = sourceHash,
                                SourceLanguage = normalizedSource,
                                TargetLanguage = normalizedTarget,
                                TranslationEngine = translationEngine,
                                FailureReason = failureReason,
                                FirstSeenOrigin = originContext,
                                LastSeenOrigin = originContext,
                                FailureCount = 1,
                                CreatedDate = DateTime.UtcNow,
                                UpdatedDate = DateTime.UtcNow,
                            };
                            context.Set<TranslationFailure>().Add(inserted);
                            committed = Clone(inserted);
                        }

                        return PersistenceWriteMutation.ChangedResult;
                    },
                    () =>
                    {
                        if (committed is not null)
                        {
                            this.Publish(() =>
                                TranslationFailureCacheManager.Update(
                                    committed,
                                    generation));
                        }
                    })
                {
                    CancellationToken = CancellationToken.None,
                },
                out completion);
        }
    }

    private static string BuildIdentity(
        string sourceHash,
        string sourceText,
        string sourceLanguage,
        string targetLanguage,
        int translationEngine)
    {
        return string.Concat(
            Segment(sourceHash),
            Segment(sourceText),
            Segment(sourceLanguage),
            Segment(targetLanguage),
            Segment(translationEngine.ToString(CultureInfo.InvariantCulture)));
    }

    private static string Segment(string value)
    {
        return string.Concat(
            value.Length.ToString(CultureInfo.InvariantCulture),
            ":",
            value);
    }

    private static TranslationFailure Clone(TranslationFailure value)
    {
        return new TranslationFailure
        {
            Id = value.Id,
            SourceText = value.SourceText,
            SourceTextHash = value.SourceTextHash,
            SourceLanguage = value.SourceLanguage,
            TargetLanguage = value.TargetLanguage,
            TranslationEngine = value.TranslationEngine,
            FailureReason = value.FailureReason,
            FirstSeenOrigin = value.FirstSeenOrigin,
            LastSeenOrigin = value.LastSeenOrigin,
            FailureCount = value.FailureCount,
            CreatedDate = value.CreatedDate,
            UpdatedDate = value.UpdatedDate,
            RowVersion = value.RowVersion?.ToArray(),
        };
    }

    private void Publish(Action publish)
    {
        lock (this.publicationGate)
        {
            if (this.publicationEnabled)
            {
                publish();
            }
        }
    }
}
