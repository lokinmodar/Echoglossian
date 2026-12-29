// <copyright file="QuestRuntimePersistence.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Persistence;

namespace Echoglossian;

public partial class Echoglossian
{
  /// <summary>Hides provider failures in detached projections without discarding other fields or editing the stored row.</summary>
  internal static void RemoveFailedQuestTranslations(QuestPlate plate)
  {
    plate.TranslatedQuestName = UsableQuestField(plate.TranslatedQuestName);
    plate.TranslatedQuestMessage = UsableQuestField(plate.TranslatedQuestMessage);
    var changed = false;
    if (plate.CanonicalRows.Count != 0)
    {
      foreach (var row in plate.CanonicalRows)
      {
        if (row.TranslatedText != null && UsableQuestField(row.TranslatedText) == null)
        {
          row.TranslatedText = null;
          changed = true;
        }
      }
    }
    else
    {
      changed |= RemoveFailedQuestRows(plate.TranslatedSummaries);
      changed |= RemoveFailedQuestRows(plate.TranslatedSummaryRowsByKey);
      changed |= RemoveFailedQuestRows(plate.TranslatedObjectives);
      changed |= RemoveFailedQuestRows(plate.TranslatedObjectiveRowsByKey);
      changed |= RemoveFailedQuestRows(plate.TranslatedSystemRows);
      changed |= RemoveFailedQuestRows(plate.TranslatedSystemRowsByKey);
    }

    if (changed)
    {
      // Cloning and prefetch can reload the serialized maps after this lookup.
      plate.UpdateFieldsAsText();
    }
  }

  /// <summary>Removes failed values from a detached legacy section, preserving its source keys elsewhere.</summary>
  private static bool RemoveFailedQuestRows(Dictionary<string, string> translations)
  {
    var changed = false;
    foreach (var (key, text) in translations)
    {
      if (!TranslationResultGuard.IsPersistableTranslation(text))
      {
        changed |= translations.Remove(key);
      }
    }

    return changed;
  }

  /// <summary>Preserves the existing null or empty representation of missing quest fields.</summary>
  private static string? UsableQuestField(string? text) =>
      string.IsNullOrWhiteSpace(text) || TranslationResultGuard.IsPersistableTranslation(text) ? text : null;

  /// <summary>Reads a committed QuestPlate snapshot and schedules a bounded miss.</summary>
  private QuestPlate? FindQuestPlateForRuntime(QuestPlate probe, bool byName)
  {
    if (!this.TryPrepareQuestLookup(probe, out var scope) ||
        this.questPlatePersistenceWriter is not { } writer)
    {
      return null;
    }

    if (this.questPlateRuntimeCache.TryGet(probe, scope, out var row, byName))
    {
      return row;
    }

    _ = writer.TryFind(probe, scope, PersistencePriority.Interactive, out _, byName);
    return null;
  }

  /// <summary>Awaits the committed QuestPlate lookup under the requested fallback policy.</summary>
  internal async Task<QuestPlate?> FindQuestPlateAsync(QuestPlate probe, bool byName = false)
  {
    if (!this.TryPrepareQuestLookup(probe, out var scope) ||
        this.questPlatePersistenceWriter is not { } writer)
    {
      return null;
    }

    _ = writer.TryFind(probe, scope, PersistencePriority.Interactive, out var completion, byName);
    var result = await completion.ConfigureAwait(false);
    return result.Status == PersistenceCompletionStatus.Succeeded
        ? result.Value
        : throw new InvalidOperationException(
            $"QuestPlate lookup ended with {result.Status}.", result.Error);
  }

  /// <summary>Captures the legacy quest lookup scope and resolves the canonical identity.</summary>
  private bool TryPrepareQuestLookup(QuestPlate probe, out TranslationReuseScope scope)
  {
    if (!TranslationReuseScope.TryCreateForPersistedRow(
            this.configuration, probe.OriginalLang, probe.TranslationLang, probe.TranslationEngine, out scope))
    {
      return false;
    }

    probe.GameVersion ??= GetGameVersion();
    QuestLuminaResolver.TryPopulateQuestId(probe);
    return true;
  }

  /// <summary>Persists a quest merge using the existing coordinator-backed QuestPlate writer.</summary>
  internal async Task<string> PersistInteractiveQuestPlateAsync(QuestPlate row)
  {
    var writer = this.questPlatePersistenceWriter;
    if (writer is null)
    {
      return "Persistence rejected.";
    }

    row.GameVersion ??= GetGameVersion();
    QuestLuminaResolver.TryPopulateQuestId(row);
    var scope = new TranslationReuseScope(
        row.OriginalLang ?? string.Empty,
        row.TranslationLang ?? string.Empty,
        row.TranslationEngine,
        RequireMatchingEngine: true);
    _ = writer.TryPersist(row, scope, PersistencePriority.Interactive, out var completion);
    var result = await completion.ConfigureAwait(false);
    this.CopySurfaceTranslationAfterCommit(row.ToString(), result);
    return FormatUiSurfacePersistenceResult(result, "QuestPlate");
  }

  /// <summary>Promotes only the game version of a reused quest row.</summary>
  private void UpdateQuestPlateGameVersion(int id, string? gameVersion)
  {
    if (id > 0 && !string.IsNullOrWhiteSpace(gameVersion))
    {
      _ = this.PromoteQuestPlateVersionAsync(id, gameVersion);
    }
  }

  /// <summary>Checks and updates the game version in the shared writer transaction.</summary>
  private async Task PromoteQuestPlateVersionAsync(int id, string gameVersion)
  {
    var cacheGeneration = this.questPlateRuntimeCache.Generation;
    _ = await this.WriteSurfaceAsync(
        "quest-version",
        new { id, gameVersion },
        async (context, token) =>
        {
          var row = await context.QuestPlate.FindAsync([id], token).ConfigureAwait(false);
          if (row is null || string.Equals(row.GameVersion, gameVersion, StringComparison.Ordinal))
          {
            return false;
          }

          row.GameVersion = gameVersion;
          row.UpdatedDate = DateTime.Now;
          return true;
        },
        () => this.questPlateRuntimeCache.PromoteVersion(id, gameVersion, cacheGeneration))
        .ConfigureAwait(false);
  }

  /// <summary>Returns a cached quest popup or starts its coordinated read.</summary>
  private QuestPopupText? FindQuestPopupTextForRuntime(QuestPopupText probe)
  {
    if (!TranslationReuseScope.TryCreateForPersistedRow(
            this.configuration, probe.OriginalLang, probe.TranslationLang, probe.TranslationEngine, out var scope) ||
        this.dialoguePersistenceWriter is not { } writer ||
        string.IsNullOrWhiteSpace(probe.SurfaceName))
    {
      return null;
    }

    var row = writer.TryFindCached(probe, scope);
    if (row is null)
    {
      _ = writer.FindAsync(probe, scope, requireSuccessfulRead: false);
    }

    return row;
  }

  /// <summary>Waits for the database-first quest popup result before translation.</summary>
  internal Task<QuestPopupText?> FindQuestPopupTextAsync(QuestPopupText probe)
  {
    return TranslationReuseScope.TryCreateForPersistedRow(
            this.configuration, probe.OriginalLang, probe.TranslationLang, probe.TranslationEngine, out var scope) &&
           this.dialoguePersistenceWriter is { } writer &&
           !string.IsNullOrWhiteSpace(probe.SurfaceName)
        ? writer.FindAsync(probe, scope, requireSuccessfulRead: true)
        : Task.FromResult<QuestPopupText?>(null);
  }

  /// <summary>Inserts or merges one dedicated quest popup through the coordinator.</summary>
  public async Task<string> InsertQuestPopupTextData(QuestPopupText row)
  {
    if (this.dialoguePersistenceWriter is not { } writer)
    {
      return "Persistence rejected.";
    }

    var scope = new TranslationReuseScope(
        row.OriginalLang ?? string.Empty,
        row.TranslationLang ?? string.Empty,
        row.TranslationEngine,
        this.configuration.TranslateAlreadyTranslatedTexts);
    var result = await writer.PersistPopupAsync(row, scope).ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "QuestPopupTexts");
  }

  /// <summary>Finds a popup by canonical quest id first, then its exact original title and body.</summary>
  internal static async Task<QuestPopupText?> ReadQuestPopupAsync(
      EchoglossianDbContext context,
      QuestPopupText probe,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await PopupCandidates(context.QuestPopupTexts.AsNoTracking(), probe)
        .Where(row => row.TranslationLang == scope.TargetLanguageCode)
        .ToListAsync(cancellationToken).ConfigureAwait(false);
    var hasId = !string.IsNullOrWhiteSpace(probe.QuestId);
    var byId = hasId
        ? SelectPreferredQuestPopupText(rows.Where(row => row.QuestId == probe.QuestId), probe, scope)
        : null;
    return byId ?? SelectPreferredQuestPopupText(
        rows.Where(row => SamePopupSource(row, probe, hasId)), probe, scope);
  }

  /// <summary>Merges a popup in the owning transaction, including rows added earlier in its batch.</summary>
  internal static async Task<(QuestPopupText? Row, bool Changed)> ApplyQuestPopupAsync(
      EchoglossianDbContext context,
      QuestPopupText incoming,
      CancellationToken cancellationToken)
  {
    var rows = await PopupCandidates(context.QuestPopupTexts, incoming)
        .ToListAsync(cancellationToken).ConfigureAwait(false);
    var matching = rows.Union(PopupCandidates(context.QuestPopupTexts.Local.AsQueryable(), incoming))
        .Where(row => RuntimeLanguageHelper.LanguagesMatch(row.TranslationLang, incoming.TranslationLang));
    var hasId = !string.IsNullOrWhiteSpace(incoming.QuestId);
    var row = (hasId
        ? SelectPreferredQuestPopupTextForSave(matching.Where(row => row.QuestId == incoming.QuestId), incoming)
        : null) ??
        SelectPreferredQuestPopupTextForSave(
            matching.Where(row => SamePopupSource(row, incoming, hasId)), incoming);
    if (row is null)
    {
      row = CloneQuestPopupText(incoming);
      context.QuestPopupTexts.Attach(row);
      return (row, true);
    }

    var previousUpdate = row.UpdatedDate;
    MergeQuestPopupTextValues(row, incoming);
    row.UpdatedDate = previousUpdate;
    var changed = context.Entry(row).State != EntityState.Unchanged;
    if (changed)
    {
      row.UpdatedDate = DateTime.Now;
    }

    return (row, changed);
  }

  /// <summary>Bounds both popup queries to candidates that can match by id or source text.</summary>
  private static IQueryable<QuestPopupText> PopupCandidates(
      IQueryable<QuestPopupText> rows, QuestPopupText probe) =>
      rows.Where(row =>
          row.SurfaceName == probe.SurfaceName &&
          ((probe.QuestId != null && row.QuestId == probe.QuestId) ||
           (row.OriginalTitle == probe.OriginalTitle && row.OriginalBody == probe.OriginalBody)));

  /// <summary>Checks exact source text and legacy compatibility for a canonical quest id.</summary>
  private static bool SamePopupSource(QuestPopupText row, QuestPopupText probe, bool hasId) =>
      row.OriginalTitle == probe.OriginalTitle &&
      row.OriginalBody == probe.OriginalBody &&
      (!hasId || row.QuestId == probe.QuestId || string.IsNullOrEmpty(row.QuestId));

  /// <summary>Copies a quest popup without retaining EF tracking state.</summary>
  internal static QuestPopupText CloneQuestPopupText(QuestPopupText row) => new(
      row.SurfaceName, row.QuestId, row.OriginalTitle, row.OriginalBody, row.OriginalLang,
      UsableQuestField(row.TranslatedTitle), UsableQuestField(row.TranslatedBody), row.TranslationLang, row.TranslationEngine,
      row.GameVersion, row.SourceContentHash, row.CreatedDate, row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion is { } version ? [..version] : null,
  };
}
