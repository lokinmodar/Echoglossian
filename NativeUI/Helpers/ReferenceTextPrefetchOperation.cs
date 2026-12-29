// <copyright file="ReferenceTextPrefetchOperation.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.LocalizationPackages;
using Echoglossian.Persistence;
using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;
using Newtonsoft.Json;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Owns one captured prefetch operation while the shared coordinator and
///     translation broker perform its work. The Framework only polls completion.
/// </summary>
internal static class ReferenceTextPrefetchOperation
{
    private sealed class RetainableCancellationScope : IDisposable
    {
        private const int BackgroundOwned = 0;
        private const int Retained = 1;
        private const int CancellationWon = 2;
        private const int Disposed = 3;

        private readonly CancellationTokenSource cancellation = new();
        private readonly CancellationTokenRegistration ownerRegistration;
        private readonly CancellationTokenRegistration shutdownRegistration;
        private int lifetimeState;

        /// <summary>Initializes cancellation that may be retained by a longer-lived subscriber.</summary>
        /// <param name="ownerToken">The initial request owner.</param>
        /// <param name="shutdownToken">The process-lifetime broker shutdown owner.</param>
        /// <param name="retained">Whether the resolver is already owned by the broker lifetime.</param>
        internal RetainableCancellationScope(
            CancellationToken ownerToken,
            CancellationToken shutdownToken,
            bool retained)
        {
            this.lifetimeState = retained ? Retained : BackgroundOwned;
            this.ownerRegistration = ownerToken.Register(this.CancelUnlessRetained);
            this.shutdownRegistration = shutdownToken.Register(this.Cancel);
        }

        /// <summary>Gets the provider-facing cancellation token.</summary>
        internal CancellationToken Token => this.cancellation.Token;

        /// <summary>Atomically promotes the resolver unless cancellation already won.</summary>
        /// <returns>True when this resolver can safely serve the retaining subscriber.</returns>
        internal bool TryRetain()
        {
            while (true)
            {
                var state = Volatile.Read(ref this.lifetimeState);
                if (state == Retained)
                {
                    return true;
                }

                if (state != BackgroundOwned)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(
                        ref this.lifetimeState,
                        Retained,
                        BackgroundOwned) == BackgroundOwned)
                {
                    return true;
                }
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this.lifetimeState, Disposed) == Disposed)
            {
                return;
            }

            this.ownerRegistration.Dispose();
            this.shutdownRegistration.Dispose();
            this.CancelProvider();
            this.cancellation.Dispose();
        }

        /// <summary>Cancels the provider for broker shutdown regardless of retention.</summary>
        private void Cancel()
        {
            if (Volatile.Read(ref this.lifetimeState) != Disposed)
            {
                this.CancelProvider();
            }
        }

        /// <summary>Cancels the provider only while the initial owner remains authoritative.</summary>
        private void CancelUnlessRetained()
        {
            if (Interlocked.CompareExchange(
                    ref this.lifetimeState,
                    CancellationWon,
                    BackgroundOwned) == BackgroundOwned)
            {
                this.CancelProvider();
            }
        }

        /// <summary>Cancels provider work without letting consumer callbacks disrupt lifecycle progress.</summary>
        private void CancelProvider()
        {
            try
            {
                this.cancellation.Cancel();
            }
            catch (AggregateException)
            {
                // Consumer cancellation callbacks cannot block generation reset or broker shutdown.
            }
            catch (ObjectDisposedException)
            {
                // Concurrent completion may dispose after the cancellation decision.
            }
        }
    }

    /// <summary>Admits a captured operation without running DB or translation work inline.</summary>
    /// <typeparam name="TRow">The concrete canonical row type.</typeparam>
    /// <param name="writer">The process-lifetime persistence adapter.</param>
    /// <param name="broker">The shared translation broker captured at admission.</param>
    /// <param name="cache">The existing canonical cache.</param>
    /// <param name="setSelector">Selects the canonical DbSet.</param>
    /// <param name="createRow">Creates a canonical row, including sheet metadata.</param>
    /// <param name="payload">The captured sheet payload.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="source">The captured provider source language.</param>
    /// <param name="scope">The immutable reuse scope.</param>
    /// <param name="origin">The diagnostic surface identity.</param>
    /// <param name="translate">Resolves all missing fields as a single logical batch.</param>
    /// <param name="cancellationToken">Cancels this prefetch generation.</param>
    /// <param name="priority">The originating request's admission lane.</param>
    /// <param name="hasCachedFailure">Checks whether a missing field is already known to fail in this scope.</param>
    /// <returns>True when the attempt is complete; false requests a later tick retry.</returns>
    internal static Task<bool> Start<TRow>(
        ReferenceTextPersistenceWriter writer,
        QueuedTranslationBroker broker,
        ReferenceTextCacheStore<TRow> cache,
        Func<EchoglossianDbContext, DbSet<TRow>> setSelector,
        Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, TRow> createRow,
        ReferenceTextCanonicalPayload payload,
        string? gameVersion,
        SourceClientLanguage source,
        TranslationReuseScope scope,
        string origin,
        Func<IReadOnlyList<TranslationField>, SourceClientLanguage, string, string?, CancellationToken, Task<TranslationFieldBatchResult>> translate,
        CancellationToken cancellationToken,
        PersistencePriority priority = PersistencePriority.Background,
        Func<string, bool>? hasCachedFailure = null)
        where TRow : ReferenceTextRowBase
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(false);
            }

            // The sheet-owned mutable payload never escapes the Framework capture.
            var captured = ReferenceTextCanonicalPayload.Deserialize(payload.Serialize())!;
            var probe = createRow(scope.SourceLanguageCode, scope.TargetLanguageCode,
                scope.TranslationEngine, gameVersion, captured, null);
            var package = ReferenceTextCacheRegistry.ActivePackage;
            var match = probe switch
            {
                MainCommandText => package?.Find(nameof(MainCommandText), probe.ReferenceId,
                    scope, gameVersion, probe.SourceContentHash),
                MainCommandCategoryText => package?.Find(nameof(MainCommandCategoryText), probe.ReferenceId,
                    scope, gameVersion, probe.SourceContentHash),
                _ => null,
            };
            var coverage = match?.Field;
            // A dynamic field may temporarily lack game context. Permit a local read,
            // but keep it out of the provider batch along with the other package fields.
            if (coverage?.Name != null &&
                match?.Name?.RequiresEvaluation != true && match?.Description?.RequiresEvaluation != true &&
                (string.IsNullOrWhiteSpace(captured.Description) || coverage.Description != null))
            {
                return Task.FromResult(true);
            }

            var cached = cache.TryFindCanonicalMatch(probe.ReferenceId, scope, gameVersion, probe.SourceContentHash!);
            if (IsComplete(captured, cached))
            {
                return Task.FromResult(true);
            }

            var admission = writer.TryFind(probe, scope, setSelector, null, out var read, priority);
            if (admission is PersistenceAdmissionStatus.RejectedCapacity or PersistenceAdmissionStatus.RejectedShutdown)
            {
                return Task.FromResult(false);
            }

            // Even an already-completed coordinator read must not execute the broker
            // continuation on the Framework thread. This is orchestration, not a queue.
            return read.ContinueWith(
                _ => CompleteAsync(writer, broker, cache, setSelector, createRow, captured,
                    gameVersion, source, scope, origin, translate, read, cancellationToken, priority, hasCachedFailure, coverage),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(false);
        }
        catch (Exception exception)
        {
            return Task.FromResult(ReferenceTextPrefetchOperation.CompleteTerminalFailure(
                origin, "admission", exception));
        }
    }

    /// <summary>Checks the required canonical fields without treating unchanged translation as missing.</summary>
    /// <param name="payload">The captured source fields.</param>
    /// <param name="row">The persisted candidate.</param>
    /// <returns>Whether every nonempty source field has a persisted translation.</returns>
    private static bool IsComplete(ReferenceTextCanonicalPayload payload, ReferenceTextRowBase? row)
    {
        return row is not null &&
            (string.IsNullOrWhiteSpace(payload.Name) || !string.IsNullOrWhiteSpace(row.TranslatedName)) &&
            (string.IsNullOrWhiteSpace(payload.Description) || !string.IsNullOrWhiteSpace(row.TranslatedDescription)) &&
            (string.IsNullOrWhiteSpace(payload.NamePrepositional) ||
             (row is MapText mapText &&
              !string.IsNullOrWhiteSpace(mapText.TranslatedNamePrepositional)));
    }

    /// <summary>Finishes a captured operation off the Framework thread and observes every failure.</summary>
    /// <typeparam name="TRow">The concrete canonical row type.</typeparam>
    /// <param name="writer">The shared persistence adapter.</param>
    /// <param name="broker">The captured shared broker.</param>
    /// <param name="cache">The existing canonical cache.</param>
    /// <param name="setSelector">Selects the canonical DbSet.</param>
    /// <param name="createRow">Creates the complete row.</param>
    /// <param name="payload">The detached source payload.</param>
    /// <param name="gameVersion">The captured version.</param>
    /// <param name="source">The captured provider source.</param>
    /// <param name="scope">The captured reuse scope.</param>
    /// <param name="origin">The diagnostic surface identity.</param>
    /// <param name="translate">The batch translation resolver.</param>
    /// <param name="read">The admitted coordinator read.</param>
    /// <param name="cancellationToken">The generation cancellation token.</param>
    /// <param name="priority">The originating request's admission lane.</param>
    /// <param name="hasCachedFailure">Checks whether a missing field is already known to fail in this scope.</param>
    /// <param name="coverage">Fields already supplied by the active package, excluded from local writes.</param>
    /// <returns>Whether the cursor may advance.</returns>
    private static async Task<bool> CompleteAsync<TRow>(
        ReferenceTextPersistenceWriter writer,
        QueuedTranslationBroker broker,
        ReferenceTextCacheStore<TRow> cache,
        Func<EchoglossianDbContext, DbSet<TRow>> setSelector,
        Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, TRow> createRow,
        ReferenceTextCanonicalPayload payload,
        string? gameVersion,
        SourceClientLanguage source,
        TranslationReuseScope scope,
        string origin,
        Func<IReadOnlyList<TranslationField>, SourceClientLanguage, string, string?, CancellationToken, Task<TranslationFieldBatchResult>> translate,
        Task<PersistenceReadResult<TRow?>> read,
        CancellationToken cancellationToken,
        PersistencePriority priority,
        Func<string, bool>? hasCachedFailure,
        PackageField? coverage)
        where TRow : ReferenceTextRowBase
    {
        try
        {
            var result = await read.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Status == PersistenceCompletionStatus.Failed)
            {
                // The coordinator already emitted its exhausted-retry summary.
                return true;
            }

            if (result.Status != PersistenceCompletionStatus.Succeeded)
            {
                return false;
            }

            if (result.Value is { } persisted)
            {
                // Joined coordinator readers each own their generation check.
                // Cancellation of the first subscriber cannot suppress a new one.
                writer.PublishRead(() =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        cache.Update(persisted);
                    }
                });
            }

            if (IsComplete(payload, result.Value))
            {
                return true;
            }

            payload.TranslatedName = result.Value?.TranslatedName;
            payload.TranslatedDescription = result.Value?.TranslatedDescription;
            payload.TranslatedNamePrepositional =
                (result.Value as MapText)?.TranslatedNamePrepositional;
            var fields = new List<TranslationField>(3);
            if (coverage?.Name == null && !string.IsNullOrWhiteSpace(payload.Name) && string.IsNullOrWhiteSpace(payload.TranslatedName))
            {
                fields.Add(new TranslationField("Name", payload.Name));
            }

            if (coverage?.Description == null && !string.IsNullOrWhiteSpace(payload.Description) && string.IsNullOrWhiteSpace(payload.TranslatedDescription))
            {
                fields.Add(new TranslationField("Description", payload.Description));
            }

            if (!string.IsNullOrWhiteSpace(payload.NamePrepositional) &&
                string.IsNullOrWhiteSpace(payload.TranslatedNamePrepositional))
            {
                fields.Add(new TranslationField(
                    "NamePrepositional",
                    payload.NamePrepositional));
            }

            if (hasCachedFailure != null)
            {
                fields.RemoveAll(field => hasCachedFailure(field.Text));
            }

            if (fields.Count == 0)
            {
                return true;
            }

            var key = "ReferenceTextFields|" + JsonConvert.SerializeObject(new
            {
                Origin = origin, Version = gameVersion, Scope = scope, Fields = fields,
            });
            if (!broker.TryGetCached(key, out var translated))
            {
                var completion = new TaskCompletionSource<(string? Text, bool Cancelled)>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                var translationLifetime = new RetainableCancellationScope(
                    cancellationToken,
                    broker.ShutdownToken,
                    priority == PersistencePriority.Interactive);
                var brokerAdmission = broker.TryQueueOrJoin(key, async () =>
                    {
                        var batch = await translate(fields, source, scope.TargetLanguageCode, origin, translationLifetime.Token)
                            .ConfigureAwait(false);
                        var values = fields.Select(field => new TranslationField(field.Name, batch.GetTranslation(field.Name))).ToArray();
                        if (values.Any(field => string.IsNullOrWhiteSpace(field.Text)))
                        {
                            throw new InvalidOperationException("The reference-text field batch is incomplete.");
                        }

                        return TranslationFieldEnvelopeCodec.Encode(values);
                    },
                    value =>
                    {
                        translationLifetime.Dispose();
                        completion.TrySetResult((value, false));
                    },
                    origin,
                    cancelled =>
                    {
                        translationLifetime.Dispose();
                        completion.TrySetResult((null, cancelled));
                    },
                    priority == PersistencePriority.Interactive,
                    translationLifetime.TryRetain);
                if (brokerAdmission != QueuedTranslationAdmission.Accepted)
                {
                    translationLifetime.Dispose();
                }

                if (brokerAdmission == QueuedTranslationAdmission.FailureCooldown)
                {
                    return true;
                }

                if (brokerAdmission is not QueuedTranslationAdmission.Accepted and
                    not QueuedTranslationAdmission.JoinedInFlight)
                {
                    // Shutdown or another rejected admission remains retryable.
                    return false;
                }

                // The shared broker alone owns request timeout, retry and cooldown.
                var outcome = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (outcome.Text is null)
                {
                    return !outcome.Cancelled;
                }

                translated = outcome.Text;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!TranslationFieldEnvelopeCodec.TryDecode(translated, fields, out var translatedFields))
            {
                return CompleteTerminalFailure(origin, "invalid cached field batch", null);
            }

            foreach (var field in fields)
            {
                var matches = translatedFields.Where(value => value.Name == field.Name).ToArray();
                if (matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].Text))
                {
                    return CompleteTerminalFailure(origin, "incomplete field batch", null);
                }

                if (field.Name == "Name")
                {
                    payload.TranslatedName = matches[0].Text;
                }
                else if (field.Name == "Description")
                {
                    payload.TranslatedDescription = matches[0].Text;
                }
                else if (field.Name == "NamePrepositional")
                {
                    payload.TranslatedNamePrepositional = matches[0].Text;
                }
                else
                {
                    return CompleteTerminalFailure(
                        origin,
                        "unknown field batch member",
                        null);
                }
            }

            var row = createRow(scope.SourceLanguageCode, scope.TargetLanguageCode,
                scope.TranslationEngine, gameVersion, payload, payload);
            var admission = writer.TryPersist(row, setSelector,
                persisted =>
                {
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        cache.Update(persisted);
                    }
                }, out var write, priority);
            if (admission is PersistenceAdmissionStatus.RejectedCapacity or PersistenceAdmissionStatus.RejectedShutdown)
            {
                return false;
            }

            var persistedResult = await write.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (persistedResult.Status == PersistenceCompletionStatus.Failed)
            {
                // The coordinator already emitted its exhausted-retry summary.
                return true;
            }

            return persistedResult.Status is PersistenceCompletionStatus.Succeeded or PersistenceCompletionStatus.Unchanged;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception exception)
        {
            return CompleteTerminalFailure(origin, "operation", exception);
        }
    }

    /// <summary>Logs one exhausted operation and releases its cursor without scheduling another attempt.</summary>
    /// <param name="origin">The captured diagnostic identity.</param>
    /// <param name="stage">The terminal stage.</param>
    /// <param name="exception">The terminal exception, if available.</param>
    /// <returns>True so the current background attempt advances.</returns>
    internal static bool CompleteTerminalFailure(string origin, string stage, Exception? exception)
    {
        PluginRuntimeLog.Warning("ReferenceTextPrefetch", $"{origin}: terminal {stage} failure: {exception?.Message ?? "invalid result"}");
        return true;
    }
}
