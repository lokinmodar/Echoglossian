// <copyright file="ReferenceTextPrefetchRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.Translators;
using Echoglossian.Persistence;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.Helpers;
using System.Security.Cryptography;
using System.Text;
using ActionSheet = Lumina.Excel.Sheets.Action;
using ActionTransientSheet = Lumina.Excel.Sheets.ActionTransient;
using AozActionSheet = Lumina.Excel.Sheets.AozAction;
using AozActionTransientSheet = Lumina.Excel.Sheets.AozActionTransient;
using BgcArmyActionSheet = Lumina.Excel.Sheets.BgcArmyAction;
using BgcArmyActionTransientSheet = Lumina.Excel.Sheets.BgcArmyActionTransient;
using BuddyActionSheet = Lumina.Excel.Sheets.BuddyAction;
using CompanyActionSheet = Lumina.Excel.Sheets.CompanyAction;
using CraftActionSheet = Lumina.Excel.Sheets.CraftAction;
using DeepDungeonItemSheet = Lumina.Excel.Sheets.DeepDungeonItem;
using EurekaMagiaActionSheet = Lumina.Excel.Sheets.EurekaMagiaAction;
using EventActionSheet = Lumina.Excel.Sheets.EventAction;
using EventItemSheet = Lumina.Excel.Sheets.EventItem;
using GeneralActionSheet = Lumina.Excel.Sheets.GeneralAction;
using MainCommandCategorySheet = Lumina.Excel.Sheets.MainCommandCategory;
using MainCommandSheet = Lumina.Excel.Sheets.MainCommand;
using MountActionSheet = Lumina.Excel.Sheets.MountAction;
using PetActionSheet = Lumina.Excel.Sheets.PetAction;
using PvPActionSheet = Lumina.Excel.Sheets.PvPAction;

namespace Echoglossian;

/// <summary>
///     Provides reusable DB-first background prefetch for action-adjacent
///     reference-text sheets used by <c>ActionMenu</c>.
/// </summary>
public unsafe partial class Echoglossian
{
    private const int ReferenceTextPrefetchRowsPerTick = 8;
    private const int ReferenceTextPrefetchReconstructionRowsPerTick = 32;

    private static readonly TimeSpan ReferenceTextPrefetchTickInterval =
        TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReferenceTextPrefetchReconstructionTickInterval =
        TimeSpan.FromMilliseconds(50);

    private readonly Dictionary<string, ReferenceTextPrefetchState>
        referenceTextPrefetchStates = new(StringComparer.Ordinal);
    private IReadOnlyList<ReferenceTextPrefetchRegistration>?
        referenceTextPrefetchRegistrations;
    private DateTime referenceTextPrefetchLastTickUtc = DateTime.MinValue;
    private DateTime referenceTextPrefetchLastReconstructionTickUtc = DateTime.MinValue;
    private int referenceTextPrefetchRoundRobinIndex;
    private int referenceTextPrefetchReconstructionRoundRobinIndex;
    private readonly Dictionary<string, Task<bool>> referenceTextPrefetchOperations = new(StringComparer.Ordinal);

    /// <summary>
    ///     Ticks the shared reference-text prefetch runtime so action-adjacent
    ///     sheets are translated into canonical storage ahead of ActionMenu
    ///     lookups.
    /// </summary>
    private void TickReferenceTextPrefetch()
    {
        if (!this.ShouldPrefetchReferenceTexts())
        {
            return;
        }

        var budget = GetDueReferenceTextPrefetchBudget(
            DateTime.UtcNow,
            ref this.referenceTextPrefetchLastReconstructionTickUtc,
            ref this.referenceTextPrefetchLastTickUtc);
        if (budget.ReconstructionRows == 0 && budget.AdmissionRows == 0)
        {
            return;
        }

        var registrations = this.GetReferenceTextPrefetchRegistrations();
        if (registrations.Count == 0)
        {
            return;
        }

        if (budget.AdmissionRows > 0)
        {
            foreach (var key in this.referenceTextPrefetchOperations
                         .Where(entry => entry.Value.IsCompleted).Select(entry => entry.Key).ToArray())
            {
                this.referenceTextPrefetchOperations.Remove(key);
            }

            var startIndex =
                this.referenceTextPrefetchRoundRobinIndex % registrations.Count;
            var remaining = budget.AdmissionRows;
            for (var offset = 0;
                 offset < registrations.Count && remaining > 0;
                 offset++)
            {
                var registration =
                    registrations[(startIndex + offset) % registrations.Count];
                remaining -= this.TickReferenceTextPrefetchRegistration(
                    registration,
                    remaining);
            }

            this.referenceTextPrefetchRoundRobinIndex =
                (startIndex + 1) % registrations.Count;
        }

        if (budget.ReconstructionRows > 0)
        {
            var startIndex = this.referenceTextPrefetchReconstructionRoundRobinIndex % registrations.Count;
            var remaining = budget.ReconstructionRows;
            for (var offset = 0;
                 offset < registrations.Count && remaining > 0;
                 offset++)
            {
                var registration = registrations[(startIndex + offset) % registrations.Count];
                remaining -= this.TickReferenceTextPrefetchReconstructionRegistration(
                    registration,
                    remaining);
            }

            this.referenceTextPrefetchReconstructionRoundRobinIndex =
                (startIndex + 1) % registrations.Count;
        }
    }

    /// <summary>Gets the independent bounded work due at one Framework timestamp.</summary>
    /// <param name="utcNow">The current Framework timestamp.</param>
    /// <param name="lastReconstructionTickUtc">The last reconstruction timestamp.</param>
    /// <param name="lastAdmissionTickUtc">The last translation-admission timestamp.</param>
    /// <returns>The independently paced reconstruction and translation budgets.</returns>
    internal static ReferenceTextPrefetchTickBudget GetDueReferenceTextPrefetchBudget(
        DateTime utcNow,
        ref DateTime lastReconstructionTickUtc,
        ref DateTime lastAdmissionTickUtc)
    {
        var reconstructionRows = 0;
        if (utcNow - lastReconstructionTickUtc >= ReferenceTextPrefetchReconstructionTickInterval)
        {
            lastReconstructionTickUtc = utcNow;
            reconstructionRows = ReferenceTextPrefetchReconstructionRowsPerTick;
        }

        var admissionRows = 0;
        if (utcNow - lastAdmissionTickUtc >= ReferenceTextPrefetchTickInterval)
        {
            lastAdmissionTickUtc = utcNow;
            admissionRows = ReferenceTextPrefetchRowsPerTick;
        }

        return new ReferenceTextPrefetchTickBudget(
            reconstructionRows,
            admissionRows);
    }

    /// <summary>
    ///     Clears the shared reference-text prefetch runtime state.
    /// </summary>
    private void ClearReferenceTextPrefetchState()
    {
        foreach (var state in this.referenceTextPrefetchStates.Values)
        {
            state.InvalidateGeneration();
        }

        this.referenceTextPrefetchStates.Clear();
        this.referenceTextPrefetchOperations.Clear();
        this.referenceTextPrefetchLastTickUtc = DateTime.MinValue;
        this.referenceTextPrefetchLastReconstructionTickUtc = DateTime.MinValue;
        this.referenceTextPrefetchRoundRobinIndex = 0;
        this.referenceTextPrefetchReconstructionRoundRobinIndex = 0;
    }

    /// <summary>
    ///     Gets whether shared reference-text prefetch should run.
    /// </summary>
    /// <returns>True when the background prefetch should run.</returns>
    private bool ShouldPrefetchReferenceTexts()
    {
        return this.configuration.Translate &&
               FrameworkAccessGuard.IsClientReadyForPlayerScopedFrameworkAccess() &&
               (this.configuration.TranslateActionMenuWindow ||
                this.configuration.TranslateMainCommandWindow ||
                 this.configuration.TranslateTooltips ||
                 this.ShouldPrefetchMapReferenceTexts());
    }

    /// <summary>
    ///     Gets whether action-adjacent reference-text prefetch should run.
    /// </summary>
    /// <returns>True when action-adjacent prefetch is enabled.</returns>
    private bool ShouldPrefetchActionAdjacentReferenceTexts()
    {
        return this.configuration.TranslateActionMenuWindow ||
               this.configuration.TranslateTooltips;
    }

    /// <summary>
    ///     Gets whether MainCommand sheet prefetch should run.
    /// </summary>
    /// <returns>True when MainCommand sheet prefetch is enabled.</returns>
    private bool ShouldPrefetchMainCommandReferenceTexts()
    {
        return this.configuration.TranslateActionMenuWindow ||
               this.configuration.TranslateMainCommandWindow;
    }

    /// <summary>
    ///     Gets whether item-adjacent reference-text prefetch should run.
    /// </summary>
    /// <returns>True when item-adjacent prefetch is enabled.</returns>
    private bool ShouldPrefetchItemAdjacentReferenceTexts()
    {
        return this.configuration.TranslateTooltips;
    }

    /// <summary>
    ///     Ticks one specific sheet-registration queue and processes up to the
    ///     requested number of rows.
    /// </summary>
    /// <param name="registration">The registration to tick.</param>
    /// <param name="remainingBudget">The remaining per-tick row budget.</param>
    /// <returns>The number of rows processed.</returns>
    private int TickReferenceTextPrefetchRegistration(
        ReferenceTextPrefetchRegistration registration,
        int remainingBudget)
    {
        if (!registration.IsEnabled())
        {
            if (this.referenceTextPrefetchStates.Remove(registration.Key, out var removed))
            {
                removed.InvalidateGeneration();
            }
            return 0;
        }

        if (!registration.TryCollectReferenceIds(out var referenceIds))
        {
            if (this.referenceTextPrefetchStates.Remove(registration.Key, out var removed))
            {
                removed.InvalidateGeneration();
            }
            return 0;
        }

        if (!TryCapturePrefetchOperationScope(ResolveCurrentPrefetchSourceLanguage, this.configuration,
                out var sourceLanguage, out var scope))
        {
            return 0;
        }

        var state = this.GetOrCreateReferenceTextPrefetchState(
            registration.Key);
        var gameVersion = GetGameVersion();
        var signature = BuildTranslationReuseScopedKey($"{gameVersion}|{string.Join(',', referenceIds)}", scope);
        return TickReferenceTextPrefetchQueue(
            state,
            signature,
            referenceIds,
            (request, generation) => registration.LoadSnapshot(
                scope, gameVersion, request, generation),
            referenceId => registration.TryBuildPayload(referenceId, out var payload) ? payload : null,
            payload => registration.BuildSourceHash(payload, scope, gameVersion),
            0,
            remainingBudget,
            referenceId => this.PrefetchReferenceText(
                registration, referenceId, sourceLanguage, scope, gameVersion,
                state.Cancellation.Token));
    }

    /// <summary>Advances only the bounded restart reconstruction for one registration.</summary>
    /// <param name="registration">The registration whose existing initialization may advance.</param>
    /// <param name="remainingBudget">The remaining reconstruction budget for this Framework tick.</param>
    /// <returns>The reconstruction rows consumed.</returns>
    private int TickReferenceTextPrefetchReconstructionRegistration(
        ReferenceTextPrefetchRegistration registration,
        int remainingBudget)
    {
        if (!registration.IsEnabled())
        {
            if (this.referenceTextPrefetchStates.Remove(registration.Key, out var removed))
            {
                removed.InvalidateGeneration();
            }

            return 0;
        }

        return this.referenceTextPrefetchStates.TryGetValue(registration.Key, out var state)
            ? TickReferenceTextPrefetchInitialization(state, remainingBudget)
            : 0;
    }

    /// <summary>
    ///     Initializes one registration from a bounded canonical snapshot, then
    ///     advances its existing per-row queue without blocking the caller.
    /// </summary>
    /// <param name="state">The mutable registration state.</param>
    /// <param name="signature">The current registration generation signature.</param>
    /// <param name="referenceIds">The current sheet-row identifiers.</param>
    /// <param name="loadSnapshot">Schedules one registration-level snapshot.</param>
    /// <param name="capturePayload">Captures the current canonical source payload.</param>
    /// <param name="buildSourceHash">Builds the registration-specific source hash.</param>
    /// <param name="reconstructionBudget">The independent source-capture budget for this tick.</param>
    /// <param name="remainingBudget">The maximum per-row admissions for this tick.</param>
    /// <param name="schedule">Captures and admits the next reference operation.</param>
    /// <returns>The admissions consumed without blocking the Framework callback.</returns>
    internal static int TickReferenceTextPrefetchQueue(
        ReferenceTextPrefetchState state,
        string signature,
        IReadOnlyList<uint> referenceIds,
        Func<ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest,
            ReferenceTextPrefetchGeneration,
            Task<ReferenceTextPrefetchSnapshotResult>> loadSnapshot,
        Func<uint, ReferenceTextCanonicalPayload?> capturePayload,
        Func<ReferenceTextCanonicalPayload, string?> buildSourceHash,
        int reconstructionBudget,
        int remainingBudget,
        Func<uint, Task<bool>> schedule)
    {
        if (!string.Equals(state.Signature, signature, StringComparison.Ordinal))
        {
            state.ReplaceGeneration();
            state.Pending = null;
            state.Initialization = new ReferenceTextPrefetchInitialization(
                referenceIds,
                loadSnapshot,
                capturePayload,
                buildSourceHash);
            state.Signature = signature;
            state.Queue.Clear();
            state.QueueIndex = 0;
            return 0;
        }

        _ = TickReferenceTextPrefetchInitialization(
            state,
            reconstructionBudget);
        if (state.Initialization is not null)
        {
            return 0;
        }

        return TickReferenceTextPrefetchQueue(state, remainingBudget, schedule);
    }

    /// <summary>Advances only one registration's bounded restart reconstruction.</summary>
    /// <param name="state">The mutable registration state.</param>
    /// <param name="remainingBudget">The maximum source rows to capture on this tick.</param>
    /// <returns>The reconstruction rows consumed.</returns>
    internal static int TickReferenceTextPrefetchInitialization(
        ReferenceTextPrefetchState state,
        int remainingBudget)
    {
        var initialization = state.Initialization;
        if (initialization is not null)
        {
            var processedCount = 0;
            while (processedCount < remainingBudget &&
                   initialization.ReconstructionIndex < initialization.ReferenceIds.Count)
            {
                var referenceId = initialization.ReferenceIds[initialization.ReconstructionIndex];
                initialization.ReconstructionIndex++;
                processedCount++;
                var payload = initialization.CapturePayload(referenceId);
                if (payload is null)
                {
                    continue;
                }

                var sourceHash = initialization.BuildSourceHash(payload);
                if (!string.IsNullOrWhiteSpace(sourceHash))
                {
                    initialization.AddSnapshotKey(referenceId, sourceHash);
                }
            }

            if (initialization.ReconstructionIndex < initialization.ReferenceIds.Count)
            {
                return processedCount;
            }

            if (initialization.Completion is null)
            {
                initialization.Start(initialization.LoadSnapshot(
                    initialization.CreateSnapshotRequest(),
                    state.Generation));
                return processedCount;
            }

            if (!initialization.Completion.IsCompleted)
            {
                return processedCount;
            }

            if (!initialization.Succeeded)
            {
                state.Initialization = null;
                state.Signature = string.Empty;
                return 0;
            }

            state.PublishQueue(initialization.PendingReferenceIds);

            state.Initialization = null;
            return processedCount;
        }

        return 0;
    }

    /// <summary>Gets whether one snapshot row completely covers its canonical source payload.</summary>
    /// <param name="row">The persisted snapshot row.</param>
    /// <returns>True when all required translated fields are populated.</returns>
    private static bool HasCompleteReferenceTextSnapshotRow(ReferenceTextRowBase row)
    {
        return (string.IsNullOrWhiteSpace(row.OriginalName) ||
                !string.IsNullOrWhiteSpace(row.TranslatedName)) &&
               (string.IsNullOrWhiteSpace(row.OriginalDescription) ||
                !string.IsNullOrWhiteSpace(row.TranslatedDescription));
    }

    /// <summary>Advances a registration cursor only after its captured operation completes.</summary>
    /// <param name="state">The existing registration state.</param>
    /// <param name="remainingBudget">The maximum admissions for this tick.</param>
    /// <param name="schedule">Captures and admits the next reference operation.</param>
    /// <returns>The admissions consumed without blocking the Framework callback.</returns>
    internal static int TickReferenceTextPrefetchQueue(
        ReferenceTextPrefetchState state,
        int remainingBudget,
        Func<uint, Task<bool>> schedule)
    {
        if (state.QueueIndex >= state.Queue.Count)
        {
            return 0;
        }

        var processedCount = 0;
        while (processedCount < remainingBudget &&
               state.QueueIndex < state.Queue.Count)
        {
            if (state.Pending is not null)
            {
                if (!state.Pending.Completion.IsCompleted)
                {
                    break;
                }

                // The async observer publishes the outcome before completing.
                var completed = state.Pending.Succeeded;
                state.Pending = null;
                if (completed)
                {
                    state.QueueIndex++;
                    continue;
                }

                // Failed admission or completion retries this cursor on a later tick.
                break;
            }

            var referenceId = state.Queue[state.QueueIndex];
            Task<bool> operation;
            try
            {
                operation = schedule(referenceId);
            }
            catch (OperationCanceledException)
            {
                operation = Task.FromResult(false);
            }
            catch (Exception exception)
            {
                operation = Task.FromResult(ReferenceTextPrefetchOperation.CompleteTerminalFailure(
                    $"ReferenceText/{referenceId}", "schedule", exception));
            }

            state.Pending = new ReferenceTextPrefetchCompletion(operation);
            processedCount++;
            if (!state.Pending.Completion.IsCompleted)
            {
                break;
            }
        }

        return processedCount;
    }

    /// <summary>Schedules a visible reference through the same bounded registration state.</summary>
    /// <param name="registration">The captured sheet registration.</param>
    /// <param name="referenceId">The visible reference identity.</param>
    /// <param name="sourceLanguage">The caller-captured source language.</param>
    /// <param name="scope">The caller-captured reuse scope.</param>
    private void PrefetchReferenceTextOnDemand(
        ReferenceTextPrefetchRegistration registration,
        uint referenceId,
        SourceClientLanguage sourceLanguage,
        TranslationReuseScope scope)
    {
        var state = this.GetOrCreateReferenceTextPrefetchState(registration.Key);
        _ = this.PrefetchReferenceText(
            registration, referenceId, sourceLanguage, scope, GetGameVersion(), state.Cancellation.Token,
            PersistencePriority.Interactive);
    }

    /// <summary>Resolves cancellation ownership for background and visible requests.</summary>
    /// <param name="priority">The originating persistence lane.</param>
    /// <param name="generationCancellationToken">The background registration generation token.</param>
    /// <param name="ownerCancellationToken">The plugin-owned interactive operation token.</param>
    /// <returns>The cancellation token whose lifetime matches the request.</returns>
    internal static CancellationToken ResolveReferenceTextPrefetchCancellationToken(
        PersistencePriority priority,
        CancellationToken generationCancellationToken,
        CancellationToken ownerCancellationToken)
    {
        return priority == PersistencePriority.Interactive
            ? ownerCancellationToken
            : generationCancellationToken;
    }

    /// <summary>Coalesces only reference-text operations with compatible cancellation ownership.</summary>
    /// <param name="operations">The pending operation registry.</param>
    /// <param name="contentKey">The canonical content identity.</param>
    /// <param name="priority">The originating persistence lane and cancellation owner.</param>
    /// <param name="start">Starts a new operation when no compatible operation is pending.</param>
    /// <returns>The compatible pending operation or the newly started operation.</returns>
    internal static Task<bool> GetOrStartReferenceTextPrefetchOperation(
        IDictionary<string, Task<bool>> operations,
        string contentKey,
        PersistencePriority priority,
        Func<Task<bool>> start)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(contentKey);
        ArgumentNullException.ThrowIfNull(start);

        var operationKey = $"{(int)priority}:{contentKey}";
        if (operations.TryGetValue(operationKey, out var pending) && !pending.IsCompleted)
        {
            return pending;
        }

        var operation = start();
        if (!operation.IsCompleted)
        {
            operations[operationKey] = operation;
        }

        return operation;
    }

    /// <summary>Captures a sheet payload and admits background persistence work.</summary>
    /// <param name="registration">The captured sheet-family registration.</param>
    /// <param name="referenceId">The sheet row to capture.</param>
    /// <param name="sourceLanguage">The captured source contract.</param>
    /// <param name="scope">The immutable reuse scope.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="cancellationToken">The registration generation token.</param>
    /// <param name="priority">The lane for background or visible-reference admission.</param>
    /// <returns>The operation completion; false keeps the cursor retryable.</returns>
    private Task<bool> PrefetchReferenceText(
        ReferenceTextPrefetchRegistration registration,
        uint referenceId,
        SourceClientLanguage sourceLanguage,
        TranslationReuseScope scope,
        string? gameVersion,
        CancellationToken cancellationToken,
        PersistencePriority priority = PersistencePriority.Background)
    {
        try
        {
            if (!registration.TryBuildPayload(referenceId, out var payload))
            {
                return Task.FromResult(true);
            }

            var key = BuildTranslationReuseScopedKey(
                $"{registration.Key}|{gameVersion}|{payload.Serialize()}", scope);
            var operationCancellationToken = ResolveReferenceTextPrefetchCancellationToken(
                priority,
                cancellationToken,
                this.queuedTranslationBroker.ShutdownToken);
            return GetOrStartReferenceTextPrefetchOperation(
                this.referenceTextPrefetchOperations,
                key,
                priority,
                () => registration.Schedule(
                    payload,
                    sourceLanguage,
                    scope,
                    gameVersion,
                    operationCancellationToken,
                    priority));
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(false);
        }
        catch (Exception exception)
        {
            return Task.FromResult(ReferenceTextPrefetchOperation.CompleteTerminalFailure(
                $"ReferenceText/{registration.Key}/{referenceId}", "admission", exception));
        }
    }

    /// <summary>
    ///     Builds the canonical reference-text row sent to production
    ///     persistence after broker completion.
    /// </summary>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="scope">The immutable operation reuse scope.</param>
    /// <param name="createRow">The registration's canonical row creator.</param>
    /// <param name="findRow">The registration's production row lookup.</param>
    /// <param name="translatedName">The translated name, if any.</param>
    /// <param name="translatedDescription">The translated description, if any.</param>
    /// <returns>The canonical translated row.</returns>
    private static ReferenceTextRowBase CreateReferenceTextTranslationRow(
        ReferenceTextCanonicalPayload originalPayload,
        string? gameVersion,
        TranslationReuseScope scope,
        Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, ReferenceTextRowBase> createRow,
        Func<ReferenceTextRowBase, ReferenceTextRowBase?> findRow,
        string? translatedName = null,
        string? translatedDescription = null)
    {
        var existingProbe = createRow(
            scope.SourceLanguageCode,
            scope.TargetLanguageCode,
            scope.TranslationEngine!.Value,
            gameVersion,
            originalPayload,
            null);
        var existingRow = findRow(existingProbe);
        var translatedPayload = existingRow == null
            ? ReferenceTextCanonicalPayload.Deserialize(
                originalPayload.Serialize()) ?? originalPayload
            : ReferenceTextCanonicalPayload.Deserialize(
                    existingRow.CanonicalPayloadAsText) ??
                originalPayload;

        translatedPayload.ReferenceId = originalPayload.ReferenceId;
        translatedPayload.ActionId = originalPayload.ActionId;
        translatedPayload.IconId = originalPayload.IconId;
        translatedPayload.Name = originalPayload.Name;
        translatedPayload.Description = originalPayload.Description;
        translatedPayload.TranslatedName =
            !string.IsNullOrWhiteSpace(translatedName)
                ? translatedName
                : translatedPayload.TranslatedName;
        translatedPayload.TranslatedDescription =
            !string.IsNullOrWhiteSpace(translatedDescription)
                ? translatedDescription
                : translatedPayload.TranslatedDescription;

        return createRow(
            scope.SourceLanguageCode,
            scope.TargetLanguageCode,
            scope.TranslationEngine!.Value,
            gameVersion,
            originalPayload,
            translatedPayload);
    }

    /// <summary>
    ///     Adds the complete operation scope to one reference-text payload key.
    /// </summary>
    /// <param name="payloadIdentity">The existing payload identity.</param>
    /// <param name="scope">The immutable operation reuse scope.</param>
    /// <returns>The source-scoped broker key.</returns>
    private static string BuildReferenceTextScopedTranslationKey(
        string payloadIdentity,
        TranslationReuseScope scope)
    {
        return BuildTranslationReuseScopedKey(payloadIdentity, scope);
    }

    /// <summary>
    ///     Builds the diagnostic surface identity for one reference-text field.
    /// </summary>
    /// <param name="registrationKey">The reference-text family identity.</param>
    /// <param name="payload">The canonical reference-text payload.</param>
    /// <param name="fieldName">The translated field name.</param>
    /// <returns>The diagnostic surface identity.</returns>
    private static string BuildReferenceTextOriginContext(
        string registrationKey,
        ReferenceTextCanonicalPayload payload,
        string fieldName)
    {
        return $"ReferenceText/{registrationKey}/{payload.ReferenceId}/{fieldName}";
    }

    /// <summary>
    ///     Dispatches reference-text work through the production scoped
    ///     prefetch orchestrator.
    /// </summary>
    /// <param name="payloadIdentity">The reference payload identity.</param>
    /// <param name="sourceLanguage">The operation-captured source contract.</param>
    /// <param name="scope">The operation-captured reuse scope.</param>
    /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
    /// <param name="queueTranslation">The shared broker queue operation.</param>
    /// <param name="resolver">The translation resolver.</param>
    /// <param name="onCompleted">The persistence callback.</param>
    /// <returns>The production dispatch result.</returns>
    internal static PrefetchTranslationDispatchResult
        DispatchReferenceTextPrefetchTranslation(
            string payloadIdentity,
            SourceClientLanguage sourceLanguage,
            TranslationReuseScope scope,
            TryGetPrefetchTranslationDelegate tryGetTranslation,
            QueuePrefetchTranslationDelegate queueTranslation,
            Func<string> resolver,
            Action<string, TranslationReuseScope, bool> onCompleted)
    {
        return DispatchScopedPrefetchTranslation(
            BuildReferenceTextScopedTranslationKey(payloadIdentity, scope),
            sourceLanguage,
            scope,
            tryGetTranslation,
            queueTranslation,
            resolver,
            onCompleted);
    }

    /// <summary>
    ///     Captures live scope and runs one production ReferenceText operation
    ///     from canonical persistence through name broker completion.
    /// </summary>
    /// <param name="registrationKey">The reference-text family identity.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="sourceLanguageResolver">Resolves the live client source.</param>
    /// <param name="configuration">The live translation configuration.</param>
    /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
    /// <param name="queueTranslation">The shared broker queue operation.</param>
    /// <param name="translate">The production translation operation.</param>
    /// <param name="createRow">The registration's canonical row creator.</param>
    /// <param name="findRow">The registration's production row lookup.</param>
    /// <param name="persistRow">The registration's persistence operation.</param>
    /// <param name="sourceLanguage">The captured source contract.</param>
    /// <param name="scope">The captured reuse scope.</param>
    /// <param name="existingRow">The canonical row used by sibling work units.</param>
    /// <returns>The production dispatch result.</returns>
    internal static PrefetchTranslationDispatchResult
        RunReferenceTextPrefetchOperationEntry(
            string registrationKey,
            ReferenceTextCanonicalPayload originalPayload,
            string? gameVersion,
            Func<SourceClientLanguage?> sourceLanguageResolver,
            Config configuration,
            TryGetPrefetchTranslationDelegate tryGetTranslation,
            QueuePrefetchTranslationDelegate queueTranslation,
            ResolvePrefetchTranslationDelegate translate,
            Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, ReferenceTextRowBase> createRow,
            Func<ReferenceTextRowBase, ReferenceTextRowBase?> findRow,
            Action<ReferenceTextRowBase> persistRow,
            out SourceClientLanguage sourceLanguage,
            out TranslationReuseScope scope,
            out ReferenceTextRowBase existingRow)
    {
        if (!TryCapturePrefetchOperationScope(
                sourceLanguageResolver,
                configuration,
                out sourceLanguage,
                out scope))
        {
            existingRow = null!;
            return PrefetchTranslationDispatchResult.Rejected;
        }

        return RunReferenceTextPrefetchOperationEntry(
            registrationKey,
            originalPayload,
            gameVersion,
            sourceLanguage,
            scope,
            tryGetTranslation,
            queueTranslation,
            translate,
            createRow,
            findRow,
            persistRow,
            out existingRow);
    }

    /// <summary>
    ///     Runs one captured ReferenceText operation from canonical persistence
    ///     through name broker completion.
    /// </summary>
    /// <param name="registrationKey">The reference-text family identity.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="sourceLanguage">The operation-captured source contract.</param>
    /// <param name="scope">The operation-captured reuse scope.</param>
    /// <param name="tryGetTranslation">The shared broker cache lookup.</param>
    /// <param name="queueTranslation">The shared broker queue operation.</param>
    /// <param name="translate">The production translation operation.</param>
    /// <param name="createRow">The registration's canonical row creator.</param>
    /// <param name="findRow">The registration's production row lookup.</param>
    /// <param name="persistRow">The registration's persistence operation.</param>
    /// <param name="existingRow">The canonical row used by sibling work units.</param>
    /// <returns>The production dispatch result.</returns>
    private static PrefetchTranslationDispatchResult
        RunReferenceTextPrefetchOperationEntry(
            string registrationKey,
            ReferenceTextCanonicalPayload originalPayload,
            string? gameVersion,
            SourceClientLanguage sourceLanguage,
            TranslationReuseScope scope,
            TryGetPrefetchTranslationDelegate tryGetTranslation,
            QueuePrefetchTranslationDelegate queueTranslation,
            ResolvePrefetchTranslationDelegate translate,
            Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, ReferenceTextRowBase> createRow,
            Func<ReferenceTextRowBase, ReferenceTextRowBase?> findRow,
            Action<ReferenceTextRowBase> persistRow,
            out ReferenceTextRowBase existingRow)
    {
        if (!IsValidCapturedPrefetchScope(sourceLanguage, scope))
        {
            existingRow = null!;
            return PrefetchTranslationDispatchResult.Rejected;
        }

        var originalRow = createRow(
            scope.SourceLanguageCode,
            scope.TargetLanguageCode,
            scope.TranslationEngine!.Value,
            gameVersion,
            originalPayload,
            null);
        existingRow = findRow(originalRow) ?? originalRow;
        if (!string.IsNullOrWhiteSpace(existingRow.TranslatedName) &&
            (string.IsNullOrWhiteSpace(originalPayload.Description) ||
             !string.IsNullOrWhiteSpace(existingRow.TranslatedDescription)))
        {
            return PrefetchTranslationDispatchResult.Rejected;
        }

        persistRow(originalRow);

        if (string.IsNullOrWhiteSpace(originalPayload.Name) ||
            !string.IsNullOrWhiteSpace(existingRow.TranslatedName))
        {
            return PrefetchTranslationDispatchResult.Rejected;
        }

        return DispatchReferenceTextPrefetchTranslation(
            $"{registrationKey}|{originalPayload.ReferenceId}|Name|{originalPayload.Name}",
            sourceLanguage,
            scope,
            tryGetTranslation,
            queueTranslation,
            () => translate(
                originalPayload.Name,
                sourceLanguage,
                scope.TargetLanguageCode,
                BuildReferenceTextOriginContext(
                    registrationKey,
                    originalPayload,
                    "Name")),
            (translatedName, capturedScope, _) =>
            {
                var translatedRow = CreateReferenceTextTranslationRow(
                    originalPayload,
                    gameVersion,
                    capturedScope,
                    createRow,
                    findRow,
                    translatedName: translatedName);
                persistRow(translatedRow);
            });
    }

    /// <summary>
    ///     Gets the shared sheet-family registrations, building them lazily on
    ///     first use.
    /// </summary>
    /// <returns>The registration list.</returns>
    private IReadOnlyList<ReferenceTextPrefetchRegistration>
        GetReferenceTextPrefetchRegistrations()
    {
        return this.referenceTextPrefetchRegistrations ??=
        [
            this.CreateReferenceTextPrefetchRegistration<GeneralActionText>(
                "GeneralActionPrefetch",
                TryCollectGeneralActionIds,
                TryBuildGeneralActionPayload,
                ReferenceTextCacheRegistry.GeneralActionTexts,
                static context => context.GeneralActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<BuddyActionText>(
                "BuddyActionPrefetch",
                TryCollectBuddyActionIds,
                TryBuildBuddyActionPayload,
                ReferenceTextCacheRegistry.BuddyActionTexts,
                static context => context.BuddyActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<CompanyActionText>(
                "CompanyActionPrefetch",
                TryCollectCompanyActionIds,
                TryBuildCompanyActionPayload,
                ReferenceTextCacheRegistry.CompanyActionTexts,
                static context => context.CompanyActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<CraftActionText>(
                "CraftActionPrefetch",
                TryCollectCraftActionIds,
                TryBuildCraftActionPayload,
                ReferenceTextCacheRegistry.CraftActionTexts,
                static context => context.CraftActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<PetActionText>(
                "PetActionPrefetch",
                TryCollectPetActionIds,
                TryBuildPetActionPayload,
                ReferenceTextCacheRegistry.PetActionTexts,
                static context => context.PetActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<EventActionText>(
                "EventActionPrefetch",
                TryCollectEventActionIds,
                TryBuildEventActionPayload,
                ReferenceTextCacheRegistry.EventActionTexts,
                static context => context.EventActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<EventItemText>(
                "EventItemPrefetch",
                TryCollectEventItemIds,
                TryBuildEventItemPayload,
                ReferenceTextCacheRegistry.EventItemTexts,
                static context => context.EventItemTexts,
                this.ShouldPrefetchItemAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<BgcArmyActionText>(
                "BgcArmyActionPrefetch",
                TryCollectBgcArmyActionIds,
                TryBuildBgcArmyActionPayload,
                ReferenceTextCacheRegistry.BgcArmyActionTexts,
                static context => context.BgcArmyActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<AozActionText>(
                "AozActionPrefetch",
                TryCollectAozActionIds,
                TryBuildAozActionPayload,
                ReferenceTextCacheRegistry.AozActionTexts,
                static context => context.AozActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<PvPActionText>(
                "PvPActionPrefetch",
                TryCollectPvPActionIds,
                TryBuildPvPActionPayload,
                ReferenceTextCacheRegistry.PvPActionTexts,
                static context => context.PvPActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<MountActionText>(
                "MountActionPrefetch",
                TryCollectMountActionIds,
                TryBuildMountActionPayload,
                ReferenceTextCacheRegistry.MountActionTexts,
                static context => context.MountActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<MainCommandText>(
                "MainCommandPrefetch",
                TryCollectMainCommandIds,
                TryBuildMainCommandPayload,
                ReferenceTextCacheRegistry.MainCommandTexts,
                static context => context.MainCommandTexts,
                this.ShouldPrefetchMainCommandReferenceTexts,
                CreateMainCommandTextRow),
            this.CreateReferenceTextPrefetchRegistration<MainCommandCategoryText>(
                "MainCommandCategoryPrefetch",
                TryCollectMainCommandCategoryIds,
                TryBuildMainCommandCategoryPayload,
                ReferenceTextCacheRegistry.MainCommandCategoryTexts,
                static context => context.MainCommandCategoryTexts,
                this.ShouldPrefetchMainCommandReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<MapText>(
                "MapPlaceNamePrefetch",
                TryCollectMapPlaceNameIds,
                TryBuildMapPlaceNamePayload,
                ReferenceTextCacheRegistry.MapTexts,
                static context => context.MapTexts,
                this.ShouldPrefetchMapReferenceTexts,
                CreateMapPlaceNameTextRow),
            this.CreateReferenceTextPrefetchRegistration<MapText>(
                "MapWeatherPrefetch",
                TryCollectMapWeatherIds,
                TryBuildMapWeatherPayload,
                ReferenceTextCacheRegistry.MapTexts,
                static context => context.MapTexts,
                this.ShouldPrefetchMapReferenceTexts,
                CreateMapWeatherTextRow),
            this.CreateReferenceTextPrefetchRegistration<EurekaMagiaActionText>(
                "EurekaMagiaActionPrefetch",
                TryCollectEurekaMagiaActionIds,
                TryBuildEurekaMagiaActionPayload,
                ReferenceTextCacheRegistry.EurekaMagiaActionTexts,
                static context => context.EurekaMagiaActionTexts,
                this.ShouldPrefetchActionAdjacentReferenceTexts),
            this.CreateReferenceTextPrefetchRegistration<DeepDungeonItemText>(
                "DeepDungeonItemPrefetch",
                TryCollectDeepDungeonItemIds,
                TryBuildDeepDungeonItemPayload,
                ReferenceTextCacheRegistry.DeepDungeonItemTexts,
                static context => context.DeepDungeonItemTexts,
                this.ShouldPrefetchItemAdjacentReferenceTexts),
        ];
    }

    /// <summary>
    ///     Creates one shared sheet-family registration.
    /// </summary>
    /// <typeparam name="TRow">The concrete persisted row type.</typeparam>
    /// <param name="key">The unique registration key.</param>
    /// <param name="tryCollectReferenceIds">Collects current row identifiers.</param>
    /// <param name="tryBuildPayload">Builds one canonical payload from a row identifier.</param>
    /// <param name="cacheStore">The specific cache store for this family.</param>
    /// <param name="setSelector">Selects the matching DbSet.</param>
    /// <param name="isEnabled">Gets whether this registration should run.</param>
    /// <param name="createRow">Builds the persisted row for this registration.</param>
    /// <returns>The registration.</returns>
    private ReferenceTextPrefetchRegistration
        CreateReferenceTextPrefetchRegistration<TRow>(
            string key,
            TryCollectReferenceIdsDelegate tryCollectReferenceIds,
            TryBuildReferencePayloadDelegate tryBuildPayload,
            ReferenceTextCacheStore<TRow> cacheStore,
            Func<EchoglossianDbContext, DbSet<TRow>> setSelector,
            Func<bool>? isEnabled = null,
            Func<string, string, int?, string?, ReferenceTextCanonicalPayload, ReferenceTextCanonicalPayload?, TRow>? createRow = null)
            where TRow : ReferenceTextRowBase, new()
    {
        var rowFactory = createRow ?? ReferenceTextPersistenceHelper.CreateCanonicalRow<TRow>;
        return new ReferenceTextPrefetchRegistration
        {
            Key = key,
            IsEnabled = isEnabled ?? (() => true),
            TryCollectReferenceIds = tryCollectReferenceIds,
            TryBuildPayload = tryBuildPayload,
            BuildSourceHash = (payload, scope, version) => rowFactory(
                scope.SourceLanguageCode,
                scope.TargetLanguageCode,
                scope.TranslationEngine,
                version,
                payload,
                null).SourceContentHash,
            LoadSnapshot = (scope, version, request, generation) => this.LoadReferenceTextPrefetchSnapshotAsync(
                cacheStore,
                setSelector,
                scope,
                version,
                request,
                generation),
            Schedule = (payload, source, scope, version, token, priority) =>
            {
                var writer = this.referenceTextPersistenceWriter;
                if (writer is null)
                {
                    return Task.FromResult(false);
                }

                var translationService = TranslationService;
                var resolution = translationService.CaptureTranslatorResolution(
                    scope.TranslationEngine!.Value, TranslationSurfaceGroup.Default);
                return ReferenceTextPrefetchOperation.Start(
                    writer, this.queuedTranslationBroker, cacheStore, setSelector,
                    rowFactory,
                    payload, version, source, scope,
                    BuildReferenceTextOriginContext(key, payload, "Fields"),
                    (fields, capturedSource, target, origin, cancellationToken) =>
                        translationService.TranslateFieldsAsync(
                            fields, capturedSource, target, resolution, origin, cancellationToken),
                    token, priority,
                    text => !translationService.CanSendToProvider(resolution) ||
                            translationService.HasCachedFieldFailure(text, scope));
            },
        };
    }

    /// <summary>Loads and publishes one registration-level canonical snapshot.</summary>
    /// <typeparam name="TRow">The concrete persisted row type.</typeparam>
    /// <param name="cacheStore">The existing canonical cache.</param>
    /// <param name="setSelector">Selects the matching DbSet.</param>
    /// <param name="scope">The captured translation reuse scope.</param>
    /// <param name="gameVersion">The exact captured game version.</param>
    /// <param name="snapshotRequest">The bounded registration snapshot request.</param>
    /// <param name="generation">The registration generation publication gate.</param>
    /// <returns>The observed snapshot result.</returns>
    private Task<ReferenceTextPrefetchSnapshotResult> LoadReferenceTextPrefetchSnapshotAsync<TRow>(
        ReferenceTextCacheStore<TRow> cacheStore,
        Func<EchoglossianDbContext, DbSet<TRow>> setSelector,
        TranslationReuseScope scope,
        string? gameVersion,
        ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest snapshotRequest,
        ReferenceTextPrefetchGeneration generation)
        where TRow : ReferenceTextRowBase
    {
        try
        {
            var writer = this.referenceTextPersistenceWriter;
            if (writer is null)
            {
                return Task.FromResult(new ReferenceTextPrefetchSnapshotResult(false, []));
            }

            var admission = writer.TryLoadCompleteSnapshot(
                scope,
                gameVersion,
                snapshotRequest,
                setSelector,
                out var completion);
            if (admission is PersistenceAdmissionStatus.RejectedCapacity or
                PersistenceAdmissionStatus.RejectedShutdown)
            {
                return Task.FromResult(new ReferenceTextPrefetchSnapshotResult(false, []));
            }

            return ReferenceTextPrefetchSnapshotObserver.CompleteAsync(
                writer,
                completion,
                generation,
                cacheStore.Update);
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(new ReferenceTextPrefetchSnapshotResult(false, []));
        }
    }

    /// <summary>
    ///     Returns the cached queue state for one registration, creating it when
    ///     missing.
    /// </summary>
    /// <param name="key">The registration key.</param>
    /// <returns>The mutable queue state.</returns>
    private ReferenceTextPrefetchState GetOrCreateReferenceTextPrefetchState(
        string key)
    {
        if (!this.referenceTextPrefetchStates.TryGetValue(
                key,
                out var state))
        {
            state = new ReferenceTextPrefetchState();
            this.referenceTextPrefetchStates[key] = state;
        }

        return state;
    }

    /// <summary>
    ///     Tries to collect unlocked GeneralAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectGeneralActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<GeneralActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()) &&
                UnlockStateInterface.IsGeneralActionUnlocked(row))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect unlocked BuddyAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectBuddyActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<BuddyActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()) &&
                UnlockStateInterface.IsBuddyActionUnlocked(row))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect CompanyAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectCompanyActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<CompanyActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect unlocked CraftAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectCraftActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<CraftActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()) &&
                UnlockStateInterface.IsCraftActionUnlocked(row))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect PetAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectPetActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<PetActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect EventAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectEventActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<EventActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect EventItem row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectEventItemIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<EventItemSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect BgcArmyAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectBgcArmyActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<BgcArmyActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect unlocked AozAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectAozActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<AozActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                row.Action.RowId != 0 &&
                UnlockStateInterface.IsAozActionUnlocked(row))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect PvPAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectPvPActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<PvPActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                row.Action.RowId != 0)
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect MountAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectMountActionIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<MountActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
            {
                foreach (var actionRef in row.Action)
                {
                    if (actionRef.RowId != 0)
                    {
                        return true;
                    }
                }

                return false;
            })
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>Captures only the supported English sheets before package I/O leaves the Framework.</summary>
    private static LocalizationPackages.PackageSource CapturePackageSource(string targetLanguage)
    {
        if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(out var source) ||
            source.PersistenceCode != "en" || string.IsNullOrWhiteSpace(targetLanguage) ||
            GetGameVersion()?.Trim() is not { Length: > 0 } version ||
            DManager.GetExcelSheet<MainCommandSheet>(ClientStateInterface.ClientLanguage) is not { } commands ||
            !TryCollectMainCommandCategoryIds(out var categories))
        {
            throw new InvalidDataException();
        }

        var rows = new Dictionary<(string, uint), ReferenceTextCanonicalPayload>();
        var snapshot = new LocalizationPackages.PackageSource(version, targetLanguage, rows);
        foreach (var command in commands)
        {
            if (command.RowId != 0 && TryBuildMainCommandPayload(command, out var payload))
            {
                rows.Add((nameof(MainCommandText), command.RowId), payload);
                if (command.Name.Data.Span.Contains((byte)2))
                {
                    snapshot.Structured[(command.RowId, 5)] = new(command.Name.Data.Span);
                }

                if (command.Description.Data.Span.Contains((byte)2))
                {
                    snapshot.Structured[(command.RowId, 6)] = new(command.Description.Data.Span);
                }
            }
        }

        foreach (var id in categories)
        {
            if (TryBuildMainCommandCategoryPayload(id, out var payload))
            {
                rows.Add((nameof(MainCommandCategoryText), id), payload);
            }
        }

        return snapshot;
    }

    /// <summary>
    ///     Tries to collect MainCommand row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectMainCommandIds(out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<MainCommandSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect MainCommandCategory row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectMainCommandCategoryIds(
        out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<MainCommandCategorySheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect EurekaMagiaAction row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectEurekaMagiaActionIds(
        out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<EurekaMagiaActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                row.Action.RowId != 0)
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to collect DeepDungeonItem row identifiers.
    /// </summary>
    /// <param name="referenceIds">The collected row identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private static bool TryCollectDeepDungeonItemIds(
        out List<uint> referenceIds)
    {
        referenceIds = [];

        var sheet =
            DManager.GetExcelSheet<DeepDungeonItemSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            return false;
        }

        referenceIds = sheet
            .Where(row =>
                row.RowId != 0 &&
                !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
            .Select(row => row.RowId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
        return referenceIds.Count > 0;
    }

    /// <summary>
    ///     Tries to build one canonical GeneralAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The GeneralAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildGeneralActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<GeneralActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            (uint)row.Icon,
            row.Action.RowId != 0 ? row.Action.RowId : null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical BuddyAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The BuddyAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildBuddyActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<BuddyActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            (uint)row.Icon,
            actionId: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical CompanyAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The CompanyAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildCompanyActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<CompanyActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            (uint)row.Icon,
            actionId: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical CraftAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The CraftAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildCraftActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<CraftActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            row.Icon,
            actionId: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical PetAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The PetAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildPetActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<PetActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            (uint)row.Icon,
            row.Action.RowId != 0 ? row.Action.RowId : null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical EventAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The EventAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildEventActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<EventActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            description: null,
            row.Icon,
            actionId: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical EventItem payload from sheets.
    /// </summary>
    /// <param name="referenceId">The EventItem row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildEventItemPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<EventItemSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            description: null,
            row.Icon,
            row.Action.RowId != 0 ? row.Action.RowId : null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical BgcArmyAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The BgcArmyAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildBgcArmyActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<BgcArmyActionSheet>(
                ClientStateInterface.ClientLanguage);
        var transientSheet =
            DManager.GetExcelSheet<BgcArmyActionTransientSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null ||
            transientSheet == null ||
            !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        var description = transientSheet.TryGetRow(referenceId, out var transientRow)
            ? EvaluateSheetText(transientRow.Text)
            : null;
        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            description,
            (uint)row.Icon,
            actionId: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical AozAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The AozAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildAozActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<AozActionSheet>(
                ClientStateInterface.ClientLanguage);
        var transientSheet =
            DManager.GetExcelSheet<AozActionTransientSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null ||
            transientSheet == null ||
            !sheet.TryGetRow(referenceId, out var row) ||
            row.Action.RowId == 0)
        {
            return false;
        }

        string? description = null;
        uint? iconId = null;
        if (transientSheet.TryGetRow(referenceId, out var transientRow))
        {
            description = EvaluateSheetText(transientRow.Description);
            iconId = transientRow.Icon;
        }

        return TryBuildActionReferenceTextPayload(
            row.RowId,
            row.Action.RowId,
            iconId,
            description,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical PvPAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The PvPAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildPvPActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<PvPActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null ||
            !sheet.TryGetRow(referenceId, out var row) ||
            row.Action.RowId == 0)
        {
            return false;
        }

        return TryBuildActionReferenceTextPayload(
            row.RowId,
            row.Action.RowId,
            iconOverride: null,
            descriptionOverride: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical MountAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The MountAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildMountActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<MountActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        var actionId = 0u;
        foreach (var actionRef in row.Action)
        {
            if (actionRef.RowId == 0)
            {
                continue;
            }

            actionId = actionRef.RowId;
            break;
        }

        if (actionId == 0)
        {
            return false;
        }

        return TryBuildActionReferenceTextPayload(
            row.RowId,
            actionId,
            iconOverride: null,
            descriptionOverride: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical MainCommand payload from sheets.
    /// </summary>
    /// <param name="referenceId">The MainCommand row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildMainCommandPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<MainCommandSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildMainCommandPayload(row, out payload);
    }

    /// <summary>Uses the identical canonical source for normal prefetch and package capture.</summary>
    private static bool TryBuildMainCommandPayload(MainCommandSheet row, out ReferenceTextCanonicalPayload payload)
    {
        if (!TryBuildDirectReferenceTextPayload(
                row.RowId,
                row.Name.ExtractText(),
                row.Description.ExtractText(),
                Convert.ToUInt32(row.Icon),
                actionId: null,
                out payload))
        {
            return false;
        }

        payload.CategoryId = row.Category;
        payload.MainCommandCategoryId =
            row.MainCommandCategory.RowId != 0
                ? row.MainCommandCategory.RowId
                : null;
        payload.Unknown0 = NormalizeMainCommandUnknown0(row.Unknown0);
        payload.SortId = NormalizeMainCommandSortId(row.SortID);
        payload.SortOrder = row.SortID;
        return true;
    }

    /// <summary>
    ///     Tries to build one canonical MainCommandCategory payload from
    ///     sheets.
    /// </summary>
    /// <param name="referenceId">
    ///     The MainCommandCategory row identifier.
    /// </param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildMainCommandCategoryPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<MainCommandCategorySheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        if (!TryBuildDirectReferenceTextPayload(
                row.RowId,
                row.Name.ExtractText(),
                description: null,
                iconId: null,
                actionId: null,
                out payload))
        {
            return false;
        }

        payload.ReferenceKind = nameof(MainCommandCategorySheet);
        return true;
    }

    /// <summary>
    ///     Normalizes the <c>MainCommand.Unknown0</c> metadata value so the
    ///     runtime only persists meaningful positive values.
    /// </summary>
    /// <param name="unknown0">The raw sheet value.</param>
    /// <returns>
    ///     The persisted unsigned value, or <see langword="null" /> when the
    ///     sheet uses its zero sentinel.
    /// </returns>
    internal static uint? NormalizeMainCommandUnknown0(byte unknown0)
    {
        return unknown0 > 0 ? unknown0 : null;
    }

    /// <summary>
    ///     Normalizes the <c>MainCommand.SortID</c> metadata value so negative
    ///     sheet sentinels do not overflow canonical persistence.
    /// </summary>
    /// <param name="sortId">The raw signed sheet value.</param>
    /// <returns>
    ///     The persisted unsigned value, or <see langword="null" /> when the
    ///     sheet exposes a negative sentinel.
    /// </returns>
    internal static uint? NormalizeMainCommandSortId(sbyte sortId)
    {
        return sortId >= 0 ? (uint)sortId : null;
    }

    /// <summary>
    ///     Tries to build one canonical EurekaMagiaAction payload from sheets.
    /// </summary>
    /// <param name="referenceId">The EurekaMagiaAction row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildEurekaMagiaActionPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<EurekaMagiaActionSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null ||
            !sheet.TryGetRow(referenceId, out var row) ||
            row.Action.RowId == 0)
        {
            return false;
        }

        return TryBuildActionReferenceTextPayload(
            row.RowId,
            row.Action.RowId,
            iconOverride: null,
            descriptionOverride: null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical DeepDungeonItem payload from sheets.
    /// </summary>
    /// <param name="referenceId">The DeepDungeonItem row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildDeepDungeonItemPayload(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var sheet =
            DManager.GetExcelSheet<DeepDungeonItemSheet>(
                ClientStateInterface.ClientLanguage);
        if (sheet == null || !sheet.TryGetRow(referenceId, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Tooltip.ExtractText(),
            row.Icon,
            row.Action.RowId != 0 ? row.Action.RowId : null,
            out payload);
    }

    /// <summary>
    ///     Tries to build one canonical payload directly from visible sheet
    ///     name and description fields.
    /// </summary>
    /// <param name="referenceId">The stable row identifier.</param>
    /// <param name="name">The visible name.</param>
    /// <param name="description">The visible description, when available.</param>
    /// <param name="iconId">The icon identifier, when available.</param>
    /// <param name="actionId">The linked Action row identifier, when available.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildDirectReferenceTextPayload(
        uint referenceId,
        string? name,
        string? description,
        uint? iconId,
        uint? actionId,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload
        {
            ReferenceId = referenceId,
            ActionId = actionId,
            IconId = iconId,
            Name = NormalizeReferenceText(name) ?? string.Empty,
            Description = NormalizeReferenceText(description),
        };

        return !string.IsNullOrWhiteSpace(payload.Name);
    }

    /// <summary>
    ///     Creates one canonical MainCommand row while preserving sheet-
    ///     specific metadata and a metadata-sensitive source hash.
    /// </summary>
    /// <param name="originalLang">The language of the original payload.</param>
    /// <param name="translationLang">The target translation language.</param>
    /// <param name="translationEngine">The translation-engine identifier.</param>
    /// <param name="gameVersion">The game version associated with the payload.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated canonical payload, if available.</param>
    /// <returns>The canonical MainCommand DB row.</returns>
    private static MainCommandText CreateMainCommandTextRow(
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        ReferenceTextCanonicalPayload originalPayload,
        ReferenceTextCanonicalPayload? translatedPayload = null)
    {
        var row = ReferenceTextPersistenceHelper.CreateCanonicalRow<MainCommandText>(
            originalLang,
            translationLang,
            translationEngine,
            gameVersion,
            originalPayload,
            translatedPayload);
        row.IconId = originalPayload.IconId;
        row.CategoryId = originalPayload.CategoryId;
        row.MainCommandCategoryId = originalPayload.MainCommandCategoryId;
        row.Unknown0 = originalPayload.Unknown0;
        row.SortId = originalPayload.SortId;
        row.SortOrder = originalPayload.SortOrder;
        row.SourceContentHash = ComputeMainCommandSourceContentHash(
            originalPayload);
        return row;
    }

    /// <summary>
    ///     Computes a metadata-sensitive source hash for MainCommand rows.
    /// </summary>
    /// <param name="payload">The canonical source payload.</param>
    /// <returns>The stable source hash.</returns>
    internal static string ComputeMainCommandSourceContentHash(
        ReferenceTextCanonicalPayload payload)
    {
        var builder = new StringBuilder();
        builder.Append(payload.SchemaVersion)
            .Append('|')
            .Append(payload.ReferenceId)
            .Append('|')
            .Append(payload.IconId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.CategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.MainCommandCategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Unknown0?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.SortId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Name)
            .Append('|')
            .Append(payload.Description ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes);
    }

    /// <summary>
    ///     Tries to build one canonical payload from a linked Action row and
    ///     optional overrides.
    /// </summary>
    /// <param name="referenceId">The stable row identifier.</param>
    /// <param name="actionId">The linked Action row identifier.</param>
    /// <param name="iconOverride">The icon override, when the source sheet provides one.</param>
    /// <param name="descriptionOverride">The description override, when the source sheet provides one.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private static bool TryBuildActionReferenceTextPayload(
        uint referenceId,
        uint actionId,
        uint? iconOverride,
        string? descriptionOverride,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        var actionSheet =
            DManager.GetExcelSheet<ActionSheet>(ClientStateInterface.ClientLanguage);
        var transientSheet =
            DManager.GetExcelSheet<ActionTransientSheet>(
                ClientStateInterface.ClientLanguage);
        if (actionSheet == null ||
            transientSheet == null ||
            actionId == 0 ||
            !actionSheet.TryGetRow(actionId, out var actionRow))
        {
            return false;
        }

        var description = NormalizeReferenceText(descriptionOverride);
        if (string.IsNullOrWhiteSpace(description) &&
            transientSheet.TryGetRow(actionId, out var transientRow))
        {
            description = NormalizeReferenceText(
                transientRow.Description.ExtractText());
        }

        payload = new ReferenceTextCanonicalPayload
        {
            ReferenceId = referenceId,
            ActionId = actionRow.RowId,
            IconId = iconOverride ?? actionRow.Icon,
            Name = NormalizeReferenceText(actionRow.Name.ExtractText()) ??
                   string.Empty,
            Description = description,
        };

        return !string.IsNullOrWhiteSpace(payload.Name);
    }

    /// <summary>
    ///     Normalizes one optional reference-text field so empty strings become
    ///     <see langword="null" />.
    /// </summary>
    /// <param name="text">The candidate text.</param>
    /// <returns>The normalized text.</returns>
    private static string? NormalizeReferenceText(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    /// <summary>
    ///     Represents one reusable sheet-family registration.
    /// </summary>
    private sealed class ReferenceTextPrefetchRegistration
    {
        /// <summary>
        ///     Gets or sets the unique registration key.
        /// </summary>
        public required string Key { get; set; }

        /// <summary>
        ///     Gets or sets whether this registration should currently run.
        /// </summary>
        public required Func<bool> IsEnabled { get; set; }

        /// <summary>
        ///     Gets or sets the row-identifier collector.
        /// </summary>
        public required TryCollectReferenceIdsDelegate TryCollectReferenceIds
        {
            get;
            set;
        }

        /// <summary>
        ///     Gets or sets the payload builder.
        /// </summary>
        public required TryBuildReferencePayloadDelegate TryBuildPayload
        {
            get;
            set;
        }

        /// <summary>Gets the registration-specific source-hash builder.</summary>
        public required Func<ReferenceTextCanonicalPayload, TranslationReuseScope, string?, string?> BuildSourceHash
        {
            get;
            init;
        }

        /// <summary>Gets the registration-level canonical snapshot operation.</summary>
        public required Func<TranslationReuseScope, string?,
            ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest,
            ReferenceTextPrefetchGeneration,
            Task<ReferenceTextPrefetchSnapshotResult>> LoadSnapshot { get; init; }

        /// <summary>Gets the cache-first background admission operation.</summary>
        public required Func<ReferenceTextCanonicalPayload, SourceClientLanguage,
            TranslationReuseScope, string?, CancellationToken, PersistencePriority, Task<bool>> Schedule { get; init; }

    }

    /// <summary>
    ///     Holds mutable queue state for one shared sheet-family registration.
    /// </summary>
    internal sealed class ReferenceTextPrefetchState
    {
        /// <summary>
        ///     Gets the row-identifier queue.
        /// </summary>
        public List<uint> Queue { get; private set; } = [];

        /// <summary>
        ///     Gets or sets the last queue signature.
        /// </summary>
        public string Signature { get; set; } = string.Empty;

        /// <summary>
        ///     Gets or sets the next queue index to process.
        /// </summary>
        public int QueueIndex { get; set; }

        /// <summary>Gets or sets the sole active operation for this cursor.</summary>
        public ReferenceTextPrefetchCompletion? Pending { get; set; }

        /// <summary>Gets or sets the asynchronous registration initialization.</summary>
        public ReferenceTextPrefetchInitialization? Initialization { get; set; }

        /// <summary>Gets cancellation for the captured registration generation.</summary>
        public CancellationTokenSource Cancellation => this.Generation.Cancellation;

        /// <summary>Gets the active registration generation.</summary>
        internal ReferenceTextPrefetchGeneration Generation { get; private set; } = new();

        /// <summary>Invalidates the active generation and waits for its current bounded publication.</summary>
        internal void InvalidateGeneration()
        {
            this.Generation.Invalidate();
        }

        /// <summary>Invalidates the old generation and creates an isolated replacement.</summary>
        internal void ReplaceGeneration()
        {
            this.Generation.Invalidate();
            this.Generation = new ReferenceTextPrefetchGeneration();
        }

        /// <summary>Atomically replaces the Framework-owned admission queue.</summary>
        /// <param name="queue">The fully reconstructed pending queue.</param>
        internal void PublishQueue(List<uint> queue)
        {
            this.Queue = queue;
            this.QueueIndex = 0;
        }
    }

    /// <summary>Contains independently paced Framework work budgets.</summary>
    /// <param name="ReconstructionRows">The source rows allowed for restart reconstruction.</param>
    /// <param name="AdmissionRows">The rows allowed for translation admission.</param>
    internal readonly record struct ReferenceTextPrefetchTickBudget(
        int ReconstructionRows,
        int AdmissionRows);

    /// <summary>
    ///     Coordinates cancellation with single-row cache publication for one
    ///     registration generation.
    /// </summary>
    internal sealed class ReferenceTextPrefetchGeneration
    {
        private readonly object publicationGate = new();
        private int active = 1;

        /// <summary>Gets cancellation owned by this registration generation.</summary>
        internal CancellationTokenSource Cancellation { get; } = new();

        /// <summary>Gets the cancellation token for generation-owned work.</summary>
        internal CancellationToken Token => this.Cancellation.Token;

        /// <summary>Publishes one bounded row only while this generation remains active.</summary>
        /// <param name="publish">The single-row publication action.</param>
        /// <returns>True when the row was published by the active generation.</returns>
        internal bool TryPublish(Action publish)
        {
            lock (this.publicationGate)
            {
                if (Volatile.Read(ref this.active) == 0)
                {
                    return false;
                }

                publish();
                return true;
            }
        }

        /// <summary>
        ///     Prevents new publications, cancels work, and lets at most the
        ///     current single-row publication finish.
        /// </summary>
        internal void Invalidate()
        {
            if (Interlocked.Exchange(ref this.active, 0) == 0)
            {
                return;
            }

            this.Cancellation.Cancel();
            lock (this.publicationGate)
            {
                this.Cancellation.Dispose();
            }
        }
    }

    /// <summary>Represents one immutable registration-level snapshot outcome.</summary>
    /// <param name="Succeeded">Whether the snapshot read completed successfully.</param>
    /// <param name="Rows">The complete canonical rows in the captured scope.</param>
    internal readonly record struct ReferenceTextPrefetchSnapshotResult(
        bool Succeeded,
        IReadOnlyList<ReferenceTextRowBase> Rows);

    /// <summary>Identifies one complete canonical row by stable source content.</summary>
    /// <param name="ReferenceId">The stable sheet-row identifier.</param>
    /// <param name="SourceContentHash">The exact canonical source hash.</param>
    internal readonly record struct ReferenceTextPrefetchSnapshotIdentity(
        uint ReferenceId,
        string? SourceContentHash);

    /// <summary>Observes one asynchronous snapshot before Framework publication.</summary>
    internal sealed class ReferenceTextPrefetchInitialization
    {
        private byte[] snapshotIdentity = new byte[32];

        /// <summary>Initializes a snapshot observer for captured row identifiers.</summary>
        /// <param name="referenceIds">The immutable row identifiers for this generation.</param>
        /// <param name="loadSnapshot">Schedules the captured registration snapshot.</param>
        /// <param name="capturePayload">Captures one source payload.</param>
        /// <param name="buildSourceHash">Builds one canonical source hash.</param>
        internal ReferenceTextPrefetchInitialization(
            IReadOnlyList<uint> referenceIds,
            Func<ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest,
                ReferenceTextPrefetchGeneration,
                Task<ReferenceTextPrefetchSnapshotResult>> loadSnapshot,
            Func<uint, ReferenceTextCanonicalPayload?> capturePayload,
            Func<ReferenceTextCanonicalPayload, string?> buildSourceHash)
        {
            this.ReferenceIds = referenceIds.ToArray();
            this.LoadSnapshot = loadSnapshot;
            this.CapturePayload = capturePayload;
            this.BuildSourceHash = buildSourceHash;
        }

        /// <summary>Gets the immutable captured row identifiers.</summary>
        internal IReadOnlyList<uint> ReferenceIds { get; }

        /// <summary>Gets the captured registration snapshot loader.</summary>
        internal Func<ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest,
            ReferenceTextPrefetchGeneration,
            Task<ReferenceTextPrefetchSnapshotResult>> LoadSnapshot { get; }

        /// <summary>Gets the captured source-payload resolver.</summary>
        internal Func<uint, ReferenceTextCanonicalPayload?> CapturePayload { get; }

        /// <summary>Gets the captured canonical source-hash builder.</summary>
        internal Func<ReferenceTextCanonicalPayload, string?> BuildSourceHash { get; }

        /// <summary>Gets completion after the result fields are published.</summary>
        internal Task? Completion { get; private set; }

        /// <summary>Gets the captured source identities for the bounded database query.</summary>
        internal List<ReferenceTextPersistenceWriter.ReferenceTextSnapshotKey> SnapshotKeys { get; } = [];

        /// <summary>Gets or sets the next registration row to capture.</summary>
        internal int ReconstructionIndex { get; set; }

        /// <summary>Gets whether the snapshot completed successfully.</summary>
        internal bool Succeeded { get; private set; }

        /// <summary>Gets the completed canonical source identities.</summary>
        internal IReadOnlySet<ReferenceTextPrefetchSnapshotIdentity> CompletedIdentities { get; private set; } =
            new HashSet<ReferenceTextPrefetchSnapshotIdentity>();

        /// <summary>Gets the fully reconstructed queue ready for atomic publication.</summary>
        internal List<uint> PendingReferenceIds { get; private set; } = [];

        /// <summary>Adds one source identity and advances the bounded request digest.</summary>
        /// <param name="referenceId">The stable sheet-row identifier.</param>
        /// <param name="sourceContentHash">The exact canonical source hash.</param>
        internal void AddSnapshotKey(uint referenceId, string sourceContentHash)
        {
            this.SnapshotKeys.Add(
                new ReferenceTextPersistenceWriter.ReferenceTextSnapshotKey(
                    referenceId,
                    sourceContentHash));
            var sourceHashBytes = Encoding.UTF8.GetBytes(sourceContentHash);
            var input = new byte[this.snapshotIdentity.Length + sizeof(uint) + sourceHashBytes.Length];
            this.snapshotIdentity.CopyTo(input, 0);
            _ = BitConverter.TryWriteBytes(
                input.AsSpan(this.snapshotIdentity.Length, sizeof(uint)),
                referenceId);
            sourceHashBytes.CopyTo(input, this.snapshotIdentity.Length + sizeof(uint));
            this.snapshotIdentity = SHA256.HashData(input);
        }

        /// <summary>Creates the immutable bounded query after reconstruction finishes.</summary>
        /// <returns>The registration request and its incrementally built identity.</returns>
        internal ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest CreateSnapshotRequest()
        {
            return new ReferenceTextPersistenceWriter.ReferenceTextSnapshotRequest(
                this.SnapshotKeys,
                Convert.ToHexString(this.snapshotIdentity));
        }

        /// <summary>Starts the snapshot after bounded source capture has finished.</summary>
        /// <param name="operation">The scheduled snapshot operation.</param>
        internal void Start(Task<ReferenceTextPrefetchSnapshotResult> operation)
        {
            this.Completion = ReferenceTextPrefetchSnapshotObserver.ObserveAsync(
                operation,
                result =>
                {
                    if (!result.Succeeded)
                    {
                        this.Succeeded = false;
                        return;
                    }

                    this.CompletedIdentities = result.Rows
                        .Where(HasCompleteReferenceTextSnapshotRow)
                        .Select(row => new ReferenceTextPrefetchSnapshotIdentity(
                            row.ReferenceId,
                            row.SourceContentHash))
                        .ToHashSet();
                    var capturedIdentities = this.SnapshotKeys
                        .ToDictionary(key => key.ReferenceId, key => key.SourceContentHash);
                    this.PendingReferenceIds = this.ReferenceIds
                        .Where(referenceId =>
                            !capturedIdentities.TryGetValue(referenceId, out var sourceHash) ||
                            !this.CompletedIdentities.Contains(
                                new ReferenceTextPrefetchSnapshotIdentity(referenceId, sourceHash)))
                        .ToList();
                    this.Succeeded = true;
                });
        }

    }

    /// <summary>
    ///     Tries to collect the current row identifiers for one sheet family.
    /// </summary>
    /// <param name="referenceIds">The collected identifiers.</param>
    /// <returns>True when identifiers were collected successfully.</returns>
    private delegate bool TryCollectReferenceIdsDelegate(
        out List<uint> referenceIds);

    /// <summary>
    ///     Tries to build one canonical payload from one sheet-row identifier.
    /// </summary>
    /// <param name="referenceId">The sheet-row identifier.</param>
    /// <param name="payload">The resolved payload.</param>
    /// <returns>True when the payload resolved successfully.</returns>
    private delegate bool TryBuildReferencePayloadDelegate(
        uint referenceId,
        out ReferenceTextCanonicalPayload payload);
}

/// <summary>
///     Awaits snapshot persistence outside the unsafe plugin partial so no
///     Framework callback performs synchronous task result access.
/// </summary>
internal static class ReferenceTextPrefetchSnapshotObserver
{
    /// <summary>Awaits and publishes one typed registration snapshot.</summary>
    /// <typeparam name="TRow">The concrete persisted row type.</typeparam>
    /// <param name="writer">The owner-lifetime persistence adapter.</param>
    /// <param name="completion">The admitted coordinator read.</param>
    /// <param name="generation">The registration generation publication gate.</param>
    /// <param name="publishRow">Publishes one row to the existing canonical cache.</param>
    /// <returns>The cancellation-safe snapshot result.</returns>
    internal static Task<Echoglossian.ReferenceTextPrefetchSnapshotResult> CompleteAsync<TRow>(
        ReferenceTextPersistenceWriter writer,
        Task<PersistenceReadResult<IReadOnlyList<TRow>>> completion,
        Echoglossian.ReferenceTextPrefetchGeneration generation,
        Action<TRow> publishRow)
        where TRow : ReferenceTextRowBase
    {
        var generationToken = generation.Token;
        return Task.Factory.StartNew(
            () => CompleteOnWorkerAsync(
                writer,
                completion,
                generation,
                generationToken,
                publishRow),
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default).Unwrap();
    }

    /// <summary>Awaits and publishes one snapshot after explicit worker dispatch.</summary>
    /// <typeparam name="TRow">The concrete persisted row type.</typeparam>
    /// <param name="writer">The owner-lifetime persistence adapter.</param>
    /// <param name="completion">The admitted coordinator read.</param>
    /// <param name="generation">The registration generation publication gate.</param>
    /// <param name="generationToken">The registration token captured before worker dispatch.</param>
    /// <param name="publishRow">Publishes one row to the existing canonical cache.</param>
    /// <returns>The cancellation-safe snapshot result.</returns>
    private static async Task<Echoglossian.ReferenceTextPrefetchSnapshotResult> CompleteOnWorkerAsync<TRow>(
        ReferenceTextPersistenceWriter writer,
        Task<PersistenceReadResult<IReadOnlyList<TRow>>> completion,
        Echoglossian.ReferenceTextPrefetchGeneration generation,
        CancellationToken generationToken,
        Action<TRow> publishRow)
        where TRow : ReferenceTextRowBase
    {
        try
        {
            var result = await completion.WaitAsync(generationToken).ConfigureAwait(false);
            if (result.Status != PersistenceCompletionStatus.Succeeded || result.Value is null)
            {
                return new Echoglossian.ReferenceTextPrefetchSnapshotResult(false, []);
            }

            foreach (var row in result.Value)
            {
                if (!generation.TryPublish(() =>
                {
                    writer.PublishRead(() => publishRow(row));
                }))
                {
                    return new Echoglossian.ReferenceTextPrefetchSnapshotResult(false, []);
                }
            }

            return new Echoglossian.ReferenceTextPrefetchSnapshotResult(
                true,
                result.Value.Cast<ReferenceTextRowBase>().ToArray());
        }
        catch (OperationCanceledException)
        {
            return new Echoglossian.ReferenceTextPrefetchSnapshotResult(false, []);
        }
    }

    /// <summary>Observes one snapshot and publishes its result before completion.</summary>
    /// <param name="operation">The scheduled snapshot operation.</param>
    /// <param name="publish">Publishes the immutable result to its owning state.</param>
    /// <returns>The asynchronous observer task.</returns>
    internal static Task ObserveAsync(
        Task<Echoglossian.ReferenceTextPrefetchSnapshotResult> operation,
        Action<Echoglossian.ReferenceTextPrefetchSnapshotResult> publish)
    {
        return Task.Factory.StartNew(
            () => ObserveOnWorkerAsync(operation, publish),
            CancellationToken.None,
            TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default).Unwrap();
    }

    /// <summary>Observes and publishes one snapshot after explicit worker dispatch.</summary>
    /// <param name="operation">The scheduled snapshot operation.</param>
    /// <param name="publish">Publishes the immutable result to its owning state.</param>
    /// <returns>The asynchronous worker task.</returns>
    private static async Task ObserveOnWorkerAsync(
        Task<Echoglossian.ReferenceTextPrefetchSnapshotResult> operation,
        Action<Echoglossian.ReferenceTextPrefetchSnapshotResult> publish)
    {
        try
        {
            publish(await operation.ConfigureAwait(false));
        }
        catch (Exception)
        {
            publish(new Echoglossian.ReferenceTextPrefetchSnapshotResult(false, []));
        }
    }
}
