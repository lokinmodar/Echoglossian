// <copyright file="StringArrayDataPersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;

using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Adapts canonical StringArrayData persistence to the shared bounded
///     coordinator.
/// </summary>
internal sealed class StringArrayDataPersistenceWriter
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly IPersistenceCoordinator coordinator;
    private readonly object publicationGate = new();
    private bool publicationEnabled = true;

    /// <summary>
    ///     Initializes a new instance of the
    ///     <see cref="StringArrayDataPersistenceWriter" /> class.
    /// </summary>
    /// <param name="coordinator">The shared persistence coordinator.</param>
    internal StringArrayDataPersistenceWriter(IPersistenceCoordinator coordinator)
    {
        this.coordinator = coordinator ??
            throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>Gets cancellation for the current plugin lifetime.</summary>
    internal CancellationToken ShutdownToken => this.cancellation.Token;

    /// <summary>Prevents late publication and cancels owned work.</summary>
    internal void DisablePublication()
    {
        lock (this.publicationGate)
        {
            this.publicationEnabled = false;
        }

        this.cancellation.Cancel();
    }

    /// <summary>
    ///     Builds one collision-safe canonical operation identity.
    /// </summary>
    /// <param name="row">The captured row identity.</param>
    /// <param name="scope">The captured reuse policy.</param>
    /// <returns>The serialized operation identity.</returns>
    internal static string BuildIdentity(
        StringArrayDatas row,
        TranslationReuseScope scope)
    {
        return JsonConvert.SerializeObject(new
        {
            row.Type,
            row.ContextKey,
            Source = RuntimeLanguageHelper.NormalizeLanguage(
                    scope.SourceLanguageCode)
                .ToLowerInvariant(),
            Target = RuntimeLanguageHelper.NormalizeLanguage(
                    scope.TargetLanguageCode)
                .ToLowerInvariant(),
            Engine = scope.RequireMatchingEngine
                ? scope.TranslationEngine?.ToString() ?? "<none>"
                : "*",
            Version = string.IsNullOrWhiteSpace(row.GameVersion)
                ? null
                : row.GameVersion,
            row.SourceContentHash,
            row.FormattedRawData,
        });
    }

    /// <summary>
    ///     Retries startup preload off the game thread until committed rows
    ///     are available or shutdown begins.
    /// </summary>
    /// <returns>The asynchronous preload operation.</returns>
    internal async Task PreloadAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !StringArrayDataCacheManager.IsPreloaded)
            {
                var admission = this.TryLoadAll(out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    StringArrayDataCacheManager.IsPreloaded)
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(5), this.ShutdownToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
            when (this.ShutdownToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Loads the committed startup projection asynchronously.</summary>
    /// <param name="completion">The terminal read completion.</param>
    /// <param name="priority">The originating priority lane.</param>
    /// <returns>The bounded admission status.</returns>
    internal PersistenceAdmissionStatus TryLoadAll(
        out Task<PersistenceReadResult<List<StringArrayDatas>>> completion,
        PersistencePriority priority = PersistencePriority.Background)
    {
        var generation = StringArrayDataCacheManager.Generation;
        return this.coordinator.TryScheduleRead(
            new PersistenceWorkKey(
                "string-array-data-preload",
                generation.ToString(CultureInfo.InvariantCulture)),
            priority,
            async (context, token) =>
            {
                using var linked = CancellationTokenSource
                    .CreateLinkedTokenSource(token, this.ShutdownToken);
                return await context.StringArrayDatas
                    .AsNoTracking()
                    .Where(row => !string.IsNullOrWhiteSpace(row.Type))
                    .OrderBy(row => row.Id)
                    .ToListAsync(linked.Token)
                    .ConfigureAwait(false);
            },
            rows => this.Publish(() =>
                StringArrayDataCacheManager.PublishPreloaded(
                    rows.Select(StringArrayDataPersistenceHelper.Clone).ToList(),
                    generation)),
            out completion);
    }

    /// <summary>
    ///     Resolves a canonical row from cache or schedules one nonblocking
    ///     database read.
    /// </summary>
    /// <param name="probe">The captured lookup identity.</param>
    /// <param name="scope">The captured reuse policy.</param>
    /// <param name="completion">The terminal read completion.</param>
    /// <param name="priority">The originating priority lane.</param>
    /// <returns>The bounded admission status.</returns>
    internal PersistenceAdmissionStatus TryFind(
        StringArrayDatas probe,
        TranslationReuseScope scope,
        out Task<PersistenceReadResult<StringArrayDatas?>> completion,
        PersistencePriority priority = PersistencePriority.Interactive)
    {
        var snapshot = StringArrayDataPersistenceHelper.Clone(probe);
        var generation = StringArrayDataCacheManager.Generation;
        var cached = StringArrayDataCacheManager.TryFindCanonicalMatch(
            snapshot.Type ?? string.Empty,
            snapshot.ContextKey ?? string.Empty,
            scope,
            snapshot.GameVersion,
            snapshot.SourceContentHash ?? string.Empty);
        if (cached != null)
        {
            completion = Task.FromResult(
                new PersistenceReadResult<StringArrayDatas?>(
                    PersistenceCompletionStatus.Succeeded,
                    StringArrayDataPersistenceHelper.Clone(cached),
                    null));
            return PersistenceAdmissionStatus.Accepted;
        }

        return this.coordinator.TryScheduleRead(
            new PersistenceWorkKey(
                "string-array-data-read",
                BuildIdentity(snapshot, scope)),
            priority,
            async (context, token) =>
            {
                using var linked = CancellationTokenSource
                    .CreateLinkedTokenSource(token, this.ShutdownToken);
                return await StringArrayDataPersistenceHelper.FindAsync(
                        context,
                        snapshot,
                        scope,
                        linked.Token)
                    .ConfigureAwait(false);
            },
            row =>
            {
                if (row != null)
                {
                    this.Publish(() => StringArrayDataCacheManager.Update(
                        StringArrayDataPersistenceHelper.Clone(row),
                        generation));
                }
            },
            out completion);
    }

    /// <summary>
    ///     Schedules one canonical upsert and publishes it only after commit.
    /// </summary>
    /// <param name="row">The caller-owned row.</param>
    /// <param name="completion">The terminal write completion.</param>
    /// <param name="priority">The originating priority lane.</param>
    /// <returns>The bounded admission status.</returns>
    internal PersistenceAdmissionStatus TryPersist(
        StringArrayDatas row,
        out Task<PersistenceWriteResult> completion,
        PersistencePriority priority = PersistencePriority.Interactive)
    {
        var snapshot = StringArrayDataPersistenceHelper.Clone(row);
        var scope = new TranslationReuseScope(
            snapshot.OriginalLang ?? string.Empty,
            snapshot.TranslationLang ?? string.Empty,
            snapshot.TranslationEngine,
            true);
        var generation = StringArrayDataCacheManager.Generation;
        StringArrayDatas? persisted = null;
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

            return this.coordinator.TryScheduleWrite(
                new PersistenceWriteRequest(
                    new PersistenceWorkKey(
                        "string-array-data-write",
                        BuildIdentity(snapshot, scope)),
                    priority,
                    async (context, token) =>
                    {
                        var result = await StringArrayDataPersistenceHelper
                            .UpsertAsync(context, snapshot, token)
                            .ConfigureAwait(false);
                        persisted = result.Row;
                        return new PersistenceWriteMutation(result.Changed);
                    },
                    () =>
                    {
                        if (persisted != null)
                        {
                            this.Publish(() =>
                                StringArrayDataCacheManager.Update(
                                    StringArrayDataPersistenceHelper.Clone(
                                        persisted),
                                    generation));
                        }
                    }),
                out completion);
        }
    }

    /// <summary>Serializes cache publication with runtime shutdown.</summary>
    /// <param name="publish">The managed cache update.</param>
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
