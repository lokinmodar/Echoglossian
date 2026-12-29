// <copyright file="StructuredDialogueGlossaryStore.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Immutable;

using Echoglossian.Translators.Helpers;

namespace Echoglossian.Translators;

/// <summary>
///     Retains the currently loaded dialogue glossary rows and the last load
///     snapshot for debugger inspection.
/// </summary>
public static class StructuredDialogueGlossaryStore
{
    private static readonly Func<string, CancellationToken, Task<StructuredDialogueGlossaryLoadResult>>
        DefaultLoader = StructuredDialogueGlossaryLoader.LoadFromFileAsync;
    private static Func<string, CancellationToken, Task<StructuredDialogueGlossaryLoadResult>>
        loadFromFileAsync = DefaultLoader;
    private static StoreState currentState = StoreState.Empty;
    private static long requestedGeneration;

    /// <summary>
    ///     Describes the current shared structured dialogue glossary state.
    /// </summary>
    /// <param name="LastLoadObservedAtUtc">The last load observation time.</param>
    /// <param name="LastLoadSucceeded">Whether the last load succeeded.</param>
    /// <param name="LastLoadPath">The last attempted file path.</param>
    /// <param name="EntryCount">The number of active glossary rows.</param>
    /// <param name="SkippedEntryCount">
    ///     The number of malformed rows skipped by the last successful load.
    /// </param>
    /// <param name="LastLoadFailureDetail">
    ///     The failure detail when the last load failed.
    /// </param>
    public readonly record struct StructuredDialogueGlossarySnapshot(
        DateTime? LastLoadObservedAtUtc,
        bool? LastLoadSucceeded,
        string? LastLoadPath,
        int EntryCount,
        int SkippedEntryCount,
        string? LastLoadFailureDetail);

    /// <summary>
    ///     Clears the retained glossary rows and snapshot state.
    /// </summary>
    public static void Clear()
    {
        var generation = Interlocked.Increment(ref requestedGeneration);
        PublishState(StoreState.Empty with { Generation = generation });
    }

    /// <summary>
    ///     Loads the glossary for structured dialogue only, as in earlier versions.
    /// </summary>
    public static Task<bool> RefreshAsync(string? filePath, CancellationToken cancellationToken)
    {
        return RefreshAsync(filePath, cancellationToken, inject: true, replace: false);
    }

    /// <summary>
    ///     Refreshes the glossary rows from one operator-provided file path
    ///     without blocking the caller thread.
    /// </summary>
    /// <param name="filePath">The glossary file path.</param>
    /// <param name="cancellationToken">The token that cancels the load.</param>
    /// <param name="inject">Whether LLM dialogue requests may use these entries.</param>
    /// <param name="replace">Whether direct translations may use local replacements.</param>
    /// <returns>A task containing the refresh result.</returns>
    internal static async Task<bool> RefreshAsync(
        string? filePath,
        CancellationToken cancellationToken,
        bool inject,
        bool replace)
    {
        // Stop sharing the previous file immediately when switching to local-only use.
        if (!inject && Volatile.Read(ref currentState).Inject)
        {
            Clear();
        }

        var generation = Interlocked.Increment(ref requestedGeneration);
        var observedAtUtc = DateTime.UtcNow;
        string? normalizedPath = null;
        StructuredDialogueGlossaryLoadResult result;

        try
        {
            normalizedPath = string.IsNullOrWhiteSpace(filePath)
                ? null
                : Path.GetFullPath(filePath.Trim());
            result = await loadFromFileAsync(
                normalizedPath ?? string.Empty,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            result = new StructuredDialogueGlossaryLoadResult(
                false,
                [],
                0,
                $"{ex.GetType().Name}: {ex.Message}");
        }

        if (generation != Volatile.Read(ref requestedGeneration))
        {
            return result.Succeeded;
        }

        PublishState(new StoreState(
            generation,
            result.Succeeded
                ? result.Entries.ToImmutableArray()
                : ImmutableArray<StructuredDialogueGlossaryEntry>.Empty,
            inject,
            replace && result.Succeeded && result.Entries.Count > 0 ? new() : null,
            observedAtUtc,
            result.Succeeded,
            normalizedPath,
            result.SkippedEntryCount,
            result.Succeeded
                ? null
                : result.FailureDetail));
        return result.Succeeded;
    }

    /// <summary>
    ///     Gets the current active glossary rows filtered for the requested
    ///     source and target languages.
    /// </summary>
    /// <param name="sourceLanguage">The source language to match.</param>
    /// <param name="targetLanguage">The target language to match.</param>
    /// <returns>The filtered glossary rows.</returns>
    public static IReadOnlyList<StructuredDialogueGlossaryEntry> GetEntries(
        string? sourceLanguage,
        string? targetLanguage)
    {
        var state = Volatile.Read(ref currentState);
        return state.Inject ? Filter(state, sourceLanguage, targetLanguage) : [];
    }

    /// <summary>
    ///     Gets the active local rules revision, or zero when inactive.
    /// </summary>
    internal static long LocalRevision
    {
        get
        {
            var state = Volatile.Read(ref currentState);
            return state.Matchers == null ? 0 : state.Generation;
        }
    }

    /// <summary>
    ///     Shares one compiled dictionary per language pair within a published
    ///     file. The revision and matcher always come from the same snapshot.
    /// </summary>
    internal static OutputGlossaryMatcher? GetLocalMatcher(
        string source,
        string target,
        out long revision)
    {
        var state = Volatile.Read(ref currentState);
        revision = state.Matchers == null ? 0 : state.Generation;
        return state.Matchers?.GetOrAdd(
            (source, target),
            static (pair, snapshot) => new OutputGlossaryMatcher(
                Filter(snapshot, pair.Source, pair.Target)),
            state);
    }

    /// <summary>
    ///     Applies the same language scopes to injection and local display.
    /// </summary>
    private static StructuredDialogueGlossaryEntry[] Filter(
        StoreState state,
        string? sourceLanguage,
        string? targetLanguage)
    {
        return state.Entries
            .Where(entry => LanguageMatches(entry.SourceLanguage, sourceLanguage))
            .Where(entry => LanguageMatches(entry.TargetLanguage, targetLanguage))
            .ToArray();
    }

    /// <summary>
    ///     Gets the current glossary snapshot for debugger inspection.
    /// </summary>
    /// <returns>The current glossary snapshot.</returns>
    public static StructuredDialogueGlossarySnapshot GetSnapshot()
    {
        var state = Volatile.Read(ref currentState);
        return new StructuredDialogueGlossarySnapshot(
            state.LastLoadObservedAtUtc,
            state.LastLoadSucceeded,
            state.LastLoadPath,
            state.Entries.Length,
            state.LastSkippedEntryCount,
            state.LastLoadFailureDetail);
    }

    /// <summary>
    ///     Resets retained state for isolated tests and optionally overrides
    ///     the async file loader.
    /// </summary>
    /// <param name="loadOverride">The async file loader override.</param>
    internal static void ResetForTests(
        Func<string, CancellationToken, Task<StructuredDialogueGlossaryLoadResult>>? loadOverride = null)
    {
        loadFromFileAsync = loadOverride ?? DefaultLoader;
        Interlocked.Exchange(ref requestedGeneration, 0);
        Volatile.Write(ref currentState, StoreState.Empty);
    }

    /// <summary>
    ///     Determines whether one optional language scope matches the active
    ///     request language.
    /// </summary>
    /// <param name="entryLanguage">The glossary row language scope.</param>
    /// <param name="requestedLanguage">The requested runtime language.</param>
    /// <returns>
    ///     <see langword="true" /> when the row should remain active for the
    ///     request.
    /// </returns>
    private static bool LanguageMatches(
        string? entryLanguage,
        string? requestedLanguage)
    {
        if (string.IsNullOrWhiteSpace(entryLanguage) ||
            string.IsNullOrWhiteSpace(requestedLanguage))
        {
            return true;
        }

        return string.Equals(
            entryLanguage.Trim(),
            requestedLanguage.Trim(),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Publishes one immutable store state atomically.
    /// </summary>
    /// <param name="state">The immutable state to publish.</param>
    private static void PublishState(StoreState state)
    {
        // A clear or a newer refresh may win after the loader checks its generation.
        var previous = Volatile.Read(ref currentState);
        while (previous.Generation < state.Generation)
        {
            var observed = Interlocked.CompareExchange(ref currentState, state, previous);
            if (ReferenceEquals(observed, previous))
            {
                return;
            }

            previous = observed;
        }
    }

    /// <summary>
    ///     Retains one immutable glossary snapshot plus its published entries.
    /// </summary>
    /// <param name="Generation">The monotonic publication generation.</param>
    /// <param name="Entries">The published immutable glossary entries.</param>
    /// <param name="Inject">Whether entries can be sent to an LLM.</param>
    /// <param name="Matchers">Language-specific local matchers when enabled.</param>
    /// <param name="LastLoadObservedAtUtc">The last load observation time.</param>
    /// <param name="LastLoadSucceeded">Whether the last load succeeded.</param>
    /// <param name="LastLoadPath">The last attempted glossary path.</param>
    /// <param name="LastSkippedEntryCount">The skipped-row count.</param>
    /// <param name="LastLoadFailureDetail">The failure detail when the load failed.</param>
    private sealed record StoreState(
        long Generation,
        ImmutableArray<StructuredDialogueGlossaryEntry> Entries,
        bool Inject,
        ConcurrentDictionary<(string Source, string Target), OutputGlossaryMatcher>? Matchers,
        DateTime? LastLoadObservedAtUtc,
        bool? LastLoadSucceeded,
        string? LastLoadPath,
        int LastSkippedEntryCount,
        string? LastLoadFailureDetail)
    {
        /// <summary>
        ///     Gets the empty published store state.
        /// </summary>
        public static StoreState Empty { get; } = new(
            0,
            ImmutableArray<StructuredDialogueGlossaryEntry>.Empty,
            false,
            null,
            null,
            null,
            null,
            0,
            null);
    }
}
