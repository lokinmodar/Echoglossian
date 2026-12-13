// <copyright file="UiSurfacePersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;
using Newtonsoft.Json;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Adapts toast, nameplate, and context-menu persistence to the shared
///     bounded coordinator.
/// </summary>
internal sealed class UiSurfacePersistenceWriter
{
    private static readonly TimeSpan PreloadRetryDelay = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource cancellation = new();
    private readonly IPersistenceCoordinator coordinator;
    private readonly object publicationGate = new();
    private bool publicationEnabled = true;

    /// <summary>Initializes the plugin-lifetime writer.</summary>
    /// <param name="coordinator">The shared bounded persistence coordinator.</param>
    internal UiSurfacePersistenceWriter(IPersistenceCoordinator coordinator)
    {
        this.coordinator = coordinator ??
                           throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>Gets cancellation for this plugin lifetime.</summary>
    internal CancellationToken ShutdownToken => this.cancellation.Token;

    /// <summary>Prevents late publication and retires preload retries.</summary>
    internal void DisablePublication()
    {
        lock (this.publicationGate)
        {
            this.publicationEnabled = false;
        }

        this.cancellation.Cancel();
    }

    /// <summary>
    ///     Retries all startup projections off the game thread until they are
    ///     committed to memory or shutdown begins.
    /// </summary>
    /// <returns>A task completed after all three projections publish.</returns>
    internal Task PreloadAsync()
    {
        return Task.WhenAll(
            this.PreloadToastsAsync(),
            this.PreloadNamePlatesAsync(),
            this.PreloadContextMenusAsync());
    }

    /// <summary>Persists one toast row through the shared writer lane.</summary>
    /// <param name="row">The caller-owned toast row.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The terminal persistence result.</returns>
    internal Task<PersistenceWriteResult> PersistToastAsync(
        ToastMessage row,
        CancellationToken cancellationToken = default)
    {
        var snapshot = UiSurfacePersistenceOperations.CloneToast(row);
        var key = new PersistenceWorkKey(
            "toast-message-write",
            BuildToastIdentity(snapshot));
        var generation = ToastMessageCacheManager.Generation;
        return this.PersistAsync(
            key,
            (context, token) => UiSurfacePersistenceOperations.UpsertToastAsync(
                context,
                snapshot,
                token),
            persisted => ToastMessageCacheManager.Update(persisted, generation),
            UiSurfacePersistenceOperations.CloneToast,
            cancellationToken);
    }

    /// <summary>Persists one nameplate row through the shared writer lane.</summary>
    /// <param name="row">The caller-owned nameplate row.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The terminal persistence result.</returns>
    internal Task<PersistenceWriteResult> PersistNamePlateAsync(
        NamePlateMessage row,
        CancellationToken cancellationToken = default)
    {
        var snapshot = UiSurfacePersistenceOperations.CloneNamePlate(row);
        var key = new PersistenceWorkKey(
            "nameplate-message-write",
            BuildNamePlateIdentity(snapshot));
        var generation = NamePlateCacheManager.Generation;
        return this.PersistAsync(
            key,
            (context, token) => UiSurfacePersistenceOperations.UpsertNamePlateAsync(
                context,
                snapshot,
                token),
            persisted => NamePlateCacheManager.Update(persisted, generation),
            UiSurfacePersistenceOperations.CloneNamePlate,
            cancellationToken);
    }

    /// <summary>Persists one context-menu row through the shared writer lane.</summary>
    /// <param name="row">The caller-owned context-menu row.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The terminal persistence result.</returns>
    internal Task<PersistenceWriteResult> PersistContextMenuAsync(
        ContextMenuText row,
        CancellationToken cancellationToken = default)
    {
        var snapshot = UiSurfacePersistenceOperations.CloneContextMenu(row);
        var key = new PersistenceWorkKey(
            "context-menu-text-write",
            BuildContextMenuIdentity(snapshot));
        var generation = ContextMenuTextCacheManager.Generation;
        return this.PersistAsync(
            key,
            (context, token) => UiSurfacePersistenceOperations.UpsertContextMenuAsync(
                context,
                snapshot,
                token),
            persisted => ContextMenuTextCacheManager.Update(persisted, generation),
            UiSurfacePersistenceOperations.CloneContextMenu,
            cancellationToken);
    }

    private static string BuildToastIdentity(ToastMessage row)
    {
        return JsonConvert.SerializeObject(new
        {
            Type = row.ToastType,
            Source = RuntimeLanguageHelper.NormalizeLanguage(row.OriginalLang),
            Target = RuntimeLanguageHelper.NormalizeLanguage(row.TranslationLang),
            row.TranslationEngine,
            Original = row.OriginalToastMessage,
        });
    }

    private static string BuildNamePlateIdentity(NamePlateMessage row)
    {
        return JsonConvert.SerializeObject(new
        {
            row.NamePlateKind,
            Source = RuntimeLanguageHelper.NormalizeLanguage(row.OriginalLang),
            Target = RuntimeLanguageHelper.NormalizeLanguage(row.TranslationLang),
            row.TranslationEngine,
            Original = row.OriginalNamePlateText,
        });
    }

    private static string BuildContextMenuIdentity(ContextMenuText row)
    {
        return JsonConvert.SerializeObject(new
        {
            row.AddonName,
            Source = RuntimeLanguageHelper.NormalizeLanguage(row.OriginalLang),
            Target = RuntimeLanguageHelper.NormalizeLanguage(row.TranslationLang),
            row.TranslationEngine,
            row.GameVersion,
            row.SourceContentHash,
            Original = row.OriginalTextsAsText,
        });
    }

    private async Task PreloadToastsAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !ToastMessageCacheManager.IsPreloaded)
            {
                var generation = ToastMessageCacheManager.Generation;
                var admission = this.coordinator.TryScheduleRead(
                    new PersistenceWorkKey(
                        "toast-message-preload",
                        generation.ToString(CultureInfo.InvariantCulture)),
                    PersistencePriority.Background,
                    async (context, token) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            token,
                            this.ShutdownToken);
                        return await UiSurfacePersistenceOperations
                            .LoadToastMessagesAsync(context, linked.Token)
                            .ConfigureAwait(false);
                    },
                    rows => this.Publish(() =>
                        ToastMessageCacheManager.PublishPreloaded(rows, generation)),
                    out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    ToastMessageCacheManager.IsPreloaded)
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

    private async Task PreloadNamePlatesAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !NamePlateCacheManager.IsPreloaded)
            {
                var generation = NamePlateCacheManager.Generation;
                var admission = this.coordinator.TryScheduleRead(
                    new PersistenceWorkKey(
                        "nameplate-message-preload",
                        generation.ToString(CultureInfo.InvariantCulture)),
                    PersistencePriority.Background,
                    async (context, token) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            token,
                            this.ShutdownToken);
                        return await UiSurfacePersistenceOperations
                            .LoadNamePlateMessagesAsync(context, linked.Token)
                            .ConfigureAwait(false);
                    },
                    rows => this.Publish(() =>
                        NamePlateCacheManager.PublishPreloaded(rows, generation)),
                    out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    NamePlateCacheManager.IsPreloaded)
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

    private async Task PreloadContextMenusAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !ContextMenuTextCacheManager.IsPreloaded)
            {
                var generation = ContextMenuTextCacheManager.Generation;
                var admission = this.coordinator.TryScheduleRead(
                    new PersistenceWorkKey(
                        "context-menu-text-preload",
                        generation.ToString(CultureInfo.InvariantCulture)),
                    PersistencePriority.Background,
                    async (context, token) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            token,
                            this.ShutdownToken);
                        return await UiSurfacePersistenceOperations
                            .LoadContextMenuTextsAsync(context, linked.Token)
                            .ConfigureAwait(false);
                    },
                    rows => this.Publish(() =>
                        ContextMenuTextCacheManager.PublishPreloaded(rows, generation)),
                    out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    ContextMenuTextCacheManager.IsPreloaded)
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

    private async Task<PersistenceWriteResult> PersistAsync<T>(
        PersistenceWorkKey key,
        Func<EchoglossianDbContext, CancellationToken, Task<(T Row, bool Changed)>> applyAsync,
        Action<T> publishCommitted,
        Func<T, T> clone,
        CancellationToken cancellationToken)
        where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            T? persisted = null;
            PersistenceAdmissionStatus admission;
            Task<PersistenceWriteResult> completion;
            lock (this.publicationGate)
            {
                if (!this.publicationEnabled)
                {
                    return new PersistenceWriteResult(
                        PersistenceCompletionStatus.Rejected,
                        0,
                        null);
                }

                admission = this.coordinator.TryScheduleWrite(
                    new PersistenceWriteRequest(
                        key,
                        PersistencePriority.Interactive,
                        async (context, token) =>
                        {
                            var result = await applyAsync(context, token)
                                .ConfigureAwait(false);
                            persisted = clone(result.Row);
                            return new PersistenceWriteMutation(result.Changed);
                        },
                        () =>
                        {
                            if (persisted != null)
                            {
                                this.Publish(() => publishCommitted(clone(persisted)));
                            }
                        })
                    {
                        CancellationToken = cancellationToken,
                    },
                    out completion);
            }

            if (admission == PersistenceAdmissionStatus.RejectedCapacity)
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                continue;
            }

            return await completion.ConfigureAwait(false);
        }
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
