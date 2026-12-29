// <copyright file="LlmCapabilityPersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;
using Echoglossian.Translators.Capabilities;

using Microsoft.EntityFrameworkCore;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Owns coordinated startup reads and writes for persisted LLM capability
///     rules and observations.
/// </summary>
internal sealed class LlmCapabilityPersistenceWriter
{
    private static readonly TimeSpan PreloadRetryDelay = TimeSpan.FromSeconds(5);
    private const string ObservationDomain = "llm-capability-observation";
    private const string RuleDomain = "llm-capability-rule";

    private readonly CancellationTokenSource cancellation = new();
    private readonly IPersistenceCoordinator coordinator;
    private readonly object publicationGate = new();
    private bool publicationEnabled = true;

    /// <summary>Initializes the process-lifetime capability writer.</summary>
    /// <param name="coordinator">The shared bounded persistence coordinator.</param>
    internal LlmCapabilityPersistenceWriter(IPersistenceCoordinator coordinator)
    {
        this.coordinator = coordinator ??
                           throw new ArgumentNullException(nameof(coordinator));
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
        await LlmCapabilityCacheManager.WaitUntilPreloadedAsync(linked.Token)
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
    ///     Retries the startup projection off the game thread until committed
    ///     capability data is available or shutdown begins.
    /// </summary>
    /// <returns>A task completed after projection publication or shutdown.</returns>
    internal async Task PreloadAsync()
    {
        try
        {
            while (!this.ShutdownToken.IsCancellationRequested &&
                   !LlmCapabilityCacheManager.IsPreloaded)
            {
                var revision = LlmCapabilityCacheManager.Revision;
                var admission = this.coordinator.TryScheduleRead(
                    new PersistenceWorkKey(
                        "llm-capability-preload",
                        revision.ToString(CultureInfo.InvariantCulture)),
                    PersistencePriority.Background,
                    async (context, token) =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                            token,
                            this.ShutdownToken);
                        var rules = await context.LlmModelCapabilityRules
                            .AsNoTracking()
                            .OrderBy(static row => row.Id)
                            .ToListAsync(linked.Token)
                            .ConfigureAwait(false);
                        var observations = await context.LlmModelCapabilityObservations
                            .AsNoTracking()
                            .OrderByDescending(static row => row.ObservedAtUtc)
                            .Take(128)
                            .ToListAsync(linked.Token)
                            .ConfigureAwait(false);
                        return new CapabilityProjection(
                            rules.Select(static row => row.ToDefinition()).ToArray(),
                            observations.Select(CloneObservation).ToArray());
                    },
                    projection => this.Publish(() =>
                        LlmCapabilityCacheManager.PublishPreloaded(
                            projection.Rules,
                            projection.Observations,
                            revision)),
                    out var completion);
                _ = await completion.ConfigureAwait(false);
                if (admission == PersistenceAdmissionStatus.RejectedShutdown ||
                    LlmCapabilityCacheManager.IsPreloaded)
                {
                    return;
                }

                if (revision != LlmCapabilityCacheManager.Revision)
                {
                    continue;
                }

                await Task.Delay(PreloadRetryDelay, this.ShutdownToken)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (this.ShutdownToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Schedules an immutable observation snapshot.</summary>
    /// <param name="observation">The observation to record.</param>
    /// <param name="completion">The completion for the scheduled work.</param>
    /// <returns>The non-blocking admission outcome.</returns>
    internal PersistenceAdmissionStatus TryRecordObservation(
        LlmModelCapabilityObservation observation,
        out Task<PersistenceWriteResult> completion)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var snapshot = CloneObservation(observation);
        if (snapshot.ObservedAtUtc == default)
        {
            snapshot.ObservedAtUtc = DateTime.UtcNow;
        }

        LlmModelCapabilityObservation? committed = null;
        lock (this.publicationGate)
        {
            if (!this.publicationEnabled)
            {
                completion = RejectedWrite();
                return PersistenceAdmissionStatus.RejectedShutdown;
            }

            return this.coordinator.TryScheduleWrite(
                new PersistenceWriteRequest(
                    new PersistenceWorkKey(
                        ObservationDomain,
                        BuildObservationIdentity(snapshot)),
                    PersistencePriority.Interactive,
                    async (context, cancellationToken) =>
                    {
                        var existing = await context.LlmModelCapabilityObservations
                            .FirstOrDefaultAsync(
                                row =>
                                    row.Engine == snapshot.Engine &&
                                    row.ProviderScope == snapshot.ProviderScope &&
                                    row.EndpointScope == snapshot.EndpointScope &&
                                    row.ModelId == snapshot.ModelId &&
                                    row.ParameterName == snapshot.ParameterName &&
                                    row.StatusCode == snapshot.StatusCode &&
                                    row.MessageExcerpt == snapshot.MessageExcerpt,
                                cancellationToken)
                            .ConfigureAwait(false);
                        if (existing is null)
                        {
                            committed = CloneObservation(snapshot);
                            await context.LlmModelCapabilityObservations
                                .AddAsync(committed, cancellationToken)
                                .ConfigureAwait(false);
                            return PersistenceWriteMutation.ChangedResult;
                        }

                        var changed =
                            existing.ProviderErrorCode != snapshot.ProviderErrorCode ||
                            existing.ObservedAtUtc != snapshot.ObservedAtUtc;
                        existing.ProviderErrorCode = snapshot.ProviderErrorCode;
                        existing.ObservedAtUtc = snapshot.ObservedAtUtc;
                        committed = CloneObservation(existing);
                        return new PersistenceWriteMutation(changed);
                    },
                    () =>
                    {
                        if (committed is not null)
                        {
                            this.Publish(() =>
                                LlmCapabilityCacheManager.PublishObservation(committed));
                        }
                    })
                {
                    CancellationToken = CancellationToken.None,
                },
                out completion);
        }
    }

    /// <summary>Persists one immutable rule batch after startup preload.</summary>
    /// <param name="rules">The caller-owned rules to snapshot.</param>
    /// <param name="cancellationToken">The token that cancels the operation.</param>
    /// <returns>The terminal coordinated persistence result.</returns>
    internal async Task<PersistenceWriteResult> PersistRulesAsync(
        IReadOnlyList<LlmModelCapabilityRule> rules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Count == 0)
        {
            return new PersistenceWriteResult(
                PersistenceCompletionStatus.Unchanged,
                0,
                null);
        }

        await this.WaitUntilPreloadedAsync(cancellationToken)
            .ConfigureAwait(false);

        var snapshots = rules
            .Select(CloneRule)
            .GroupBy(BuildRuleIdentity, StringComparer.Ordinal)
            .Select(static group => group.Aggregate(static (current, next) => CanReplaceRule(current, next) ? next : current))
            .ToArray();
        // The coordinator replaces pending writes by key before checking the database.
        // A model-list refresh cannot stand in for an observed rejection of the same parameter.
        var key = new PersistenceWorkKey(
            RuleDomain,
            string.Join(
                "|",
                snapshots.Select(static rule => BuildRuleIdentity(rule) + Segment(rule.Source)).OrderBy(
                    static identity => identity,
                    StringComparer.Ordinal)));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<LlmCapabilityRuleDefinition> committed = [];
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
                        PersistencePriority.Background,
                        async (context, token) =>
                        {
                            var changed = false;
                            var persisted = new List<LlmCapabilityRuleDefinition>(
                                snapshots.Length);
                            foreach (var snapshot in snapshots)
                            {
                                var existing = context.LlmModelCapabilityRules.Local
                                    .FirstOrDefault(row => HasSameRuleIdentity(
                                        row,
                                        snapshot));
                                existing ??= await context.LlmModelCapabilityRules
                                    .FirstOrDefaultAsync(
                                        row =>
                                            row.Engine == snapshot.Engine &&
                                            row.ProviderScope == snapshot.ProviderScope &&
                                            row.EndpointScope == snapshot.EndpointScope &&
                                            row.MatchType == snapshot.MatchType &&
                                            row.MatchValue == snapshot.MatchValue &&
                                            row.ParameterName == snapshot.ParameterName,
                                        token)
                                    .ConfigureAwait(false);
                                if (existing is null)
                                {
                                    var inserted = CloneRule(snapshot);
                                    await context.LlmModelCapabilityRules
                                        .AddAsync(inserted, token)
                                        .ConfigureAwait(false);
                                    persisted.Add(inserted.ToDefinition());
                                    changed = true;
                                    continue;
                                }

                                changed |= ApplyRule(existing, snapshot);
                                persisted.Add(existing.ToDefinition());
                            }

                            committed = persisted;
                            return new PersistenceWriteMutation(changed);
                        },
                        () => this.Publish(() =>
                            LlmCapabilityCacheManager.PublishRules(committed)))
                    {
                        CancellationToken = CancellationToken.None,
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

    /// <summary>Discovery copies catalog defaults. It cannot supersede provider feedback or manual rules.</summary>
    private static bool CanReplaceRule(LlmModelCapabilityRule current, LlmModelCapabilityRule next)
    {
        return next.Source != "LiveRefresh" || current.Source is "LiveRefresh" or "StaticDefault";
    }

    /// <summary>Applies a replacement only if its evidence can supersede the persisted rule.</summary>
    private static bool ApplyRule(
        LlmModelCapabilityRule target,
        LlmModelCapabilityRule source)
    {
        if (!CanReplaceRule(target, source))
        {
            return false;
        }

        var changed =
            target.SupportState != source.SupportState ||
            target.MinValue != source.MinValue ||
            target.MaxValue != source.MaxValue ||
            target.AllowedEnumValuesJson != source.AllowedEnumValuesJson ||
            target.OmitWhenDefaultOnly != source.OmitWhenDefaultOnly ||
            target.Source != source.Source ||
            target.Reason != source.Reason ||
            target.Confidence != source.Confidence ||
            target.ObservedAtUtc != source.ObservedAtUtc ||
            target.ExpiresAtUtc != source.ExpiresAtUtc;
        if (!changed)
        {
            return false;
        }

        target.SupportState = source.SupportState;
        target.MinValue = source.MinValue;
        target.MaxValue = source.MaxValue;
        target.AllowedEnumValuesJson = source.AllowedEnumValuesJson;
        target.OmitWhenDefaultOnly = source.OmitWhenDefaultOnly;
        target.Source = source.Source;
        target.Reason = source.Reason;
        target.Confidence = source.Confidence;
        target.ObservedAtUtc = source.ObservedAtUtc;
        target.ExpiresAtUtc = source.ExpiresAtUtc;
        target.UpdatedAtUtc = DateTime.UtcNow;
        return true;
    }

    private static bool HasSameRuleIdentity(
        LlmModelCapabilityRule left,
        LlmModelCapabilityRule right)
    {
        return left.Engine == right.Engine &&
               left.ProviderScope == right.ProviderScope &&
               left.EndpointScope == right.EndpointScope &&
               left.MatchType == right.MatchType &&
               left.MatchValue == right.MatchValue &&
               left.ParameterName == right.ParameterName;
    }

    private static string BuildObservationIdentity(
        LlmModelCapabilityObservation value)
    {
        return string.Concat(
            Segment(value.Engine),
            Segment(value.ProviderScope),
            Segment(value.EndpointScope),
            Segment(value.ModelId),
            Segment(value.ParameterName),
            Segment(value.StatusCode.ToString(CultureInfo.InvariantCulture)),
            Segment(value.MessageExcerpt));
    }

    private static string BuildRuleIdentity(LlmModelCapabilityRule value)
    {
        return string.Concat(
            Segment(value.Engine),
            Segment(value.ProviderScope),
            Segment(value.EndpointScope),
            Segment(value.MatchType),
            Segment(value.MatchValue),
            Segment(value.ParameterName));
    }

    private static string Segment(string value)
    {
        return string.Concat(
            value.Length.ToString(CultureInfo.InvariantCulture),
            ":",
            value);
    }

    private static LlmModelCapabilityObservation CloneObservation(
        LlmModelCapabilityObservation value)
    {
        return new LlmModelCapabilityObservation
        {
            Id = value.Id,
            Engine = value.Engine,
            ProviderScope = value.ProviderScope,
            EndpointScope = value.EndpointScope,
            ModelId = value.ModelId,
            ParameterName = value.ParameterName,
            StatusCode = value.StatusCode,
            ProviderErrorCode = value.ProviderErrorCode,
            MessageExcerpt = value.MessageExcerpt,
            ObservedAtUtc = value.ObservedAtUtc,
        };
    }

    private static LlmModelCapabilityRule CloneRule(
        LlmModelCapabilityRule value)
    {
        return new LlmModelCapabilityRule
        {
            Id = value.Id,
            Engine = value.Engine,
            ProviderScope = value.ProviderScope,
            EndpointScope = value.EndpointScope,
            MatchType = value.MatchType,
            MatchValue = value.MatchValue,
            ParameterName = value.ParameterName,
            SupportState = value.SupportState,
            MinValue = value.MinValue,
            MaxValue = value.MaxValue,
            AllowedEnumValuesJson = value.AllowedEnumValuesJson,
            OmitWhenDefaultOnly = value.OmitWhenDefaultOnly,
            Source = value.Source,
            Reason = value.Reason,
            Confidence = value.Confidence,
            ObservedAtUtc = value.ObservedAtUtc,
            ExpiresAtUtc = value.ExpiresAtUtc,
            CreatedAtUtc = value.CreatedAtUtc,
            UpdatedAtUtc = value.UpdatedAtUtc,
        };
    }

    private static Task<PersistenceWriteResult> RejectedWrite()
    {
        return Task.FromResult(new PersistenceWriteResult(
            PersistenceCompletionStatus.Rejected,
            0,
            null));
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

    private sealed record CapabilityProjection(
        IReadOnlyList<LlmCapabilityRuleDefinition> Rules,
        IReadOnlyList<LlmModelCapabilityObservation> Observations);
}
