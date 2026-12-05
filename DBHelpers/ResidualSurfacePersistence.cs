// <copyright file="ResidualSurfacePersistence.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Persistence;

namespace Echoglossian;

public partial class Echoglossian
{
  /// <summary>Finds a committed dedicated ToDo payload on a bounded reader.</summary>
  /// <param name="probe">The captured source payload and reuse identity.</param>
  /// <returns>The latest reusable row, or null after a successful miss.</returns>
  internal Task<ToDoText?> FindToDoTextAsync(ToDoText probe)
  {
    if (string.IsNullOrWhiteSpace(probe.AddonName) ||
        string.IsNullOrWhiteSpace(probe.OriginalTextsAsText) ||
        string.IsNullOrWhiteSpace(probe.GameVersion) ||
        string.IsNullOrWhiteSpace(probe.SourceContentHash))
    {
      return Task.FromResult<ToDoText?>(null);
    }

    var requireEngine = this.configuration.TranslateAlreadyTranslatedTexts;
    return this.ReadSurfaceAsync(
        "todo-read",
        new
        {
          probe.AddonName, probe.OriginalTextsAsText, probe.GameVersion,
          probe.SourceContentHash, probe.OriginalLang, probe.TranslationLang,
          probe.TranslationEngine, requireEngine,
        },
        async (context, token) =>
        {
          var rows = await MatchToDoPayload(context.ToDoTexts.AsNoTracking(), probe)
              .ToListAsync(token).ConfigureAwait(false);
          return SelectToDoRow(rows, probe, requireEngine, requireTranslation: true);
        });
  }

  /// <summary>Saves one dedicated ToDo payload through the shared writer.</summary>
  /// <param name="row">The translated payload.</param>
  /// <returns>The resulting persistence status.</returns>
  internal Task<PersistenceWriteResult> PersistToDoTextAsync(ToDoText row)
  {
    if (!ShouldSaveToDB(row.TranslatedTextsAsText))
    {
      return Task.FromResult(new PersistenceWriteResult(PersistenceCompletionStatus.Rejected, 0, null));
    }

    row.GameVersion ??= GetGameVersion();
    return this.WriteSurfaceAsync(
        "todo-write",
        new
        {
          row.AddonName, row.OriginalTextsAsText, row.GameVersion,
          row.SourceContentHash, row.OriginalLang, row.TranslationLang,
          row.TranslationEngine, row.TranslatedTextsAsText,
        },
        async (context, token) =>
        {
          var query = MatchToDoPayload(context.ToDoTexts, row);
          var rows = await query.ToListAsync(token).ConfigureAwait(false);
          var matchingLocal = MatchToDoPayload(context.ToDoTexts.Local.AsQueryable(), row);
          var existing = SelectToDoRow(
              rows.Union(matchingLocal), row, requireEngine: true, requireTranslation: false);
          if (existing is null)
          {
            context.ToDoTexts.Attach(new ToDoText
            {
              Id = row.Id,
              AddonName = row.AddonName,
              OriginalTextsAsText = row.OriginalTextsAsText,
              OriginalLang = row.OriginalLang,
              TranslatedTextsAsText = row.TranslatedTextsAsText,
              TranslationLang = row.TranslationLang,
              TranslationEngine = row.TranslationEngine,
              GameVersion = row.GameVersion,
              SourceContentHash = row.SourceContentHash,
              CreatedDate = row.CreatedDate,
              UpdatedDate = row.UpdatedDate,
            });
            return true;
          }

          if (existing.TranslatedTextsAsText == row.TranslatedTextsAsText)
          {
            return false;
          }

          existing.TranslatedTextsAsText = row.TranslatedTextsAsText;
          existing.UpdatedDate = DateTime.Now;
          return true;
        });
  }

  /// <summary>Filters a ToDo payload by the persisted identity fields.</summary>
  private static IQueryable<ToDoText> MatchToDoPayload(IQueryable<ToDoText> rows, ToDoText probe) =>
      rows.Where(row =>
          row.AddonName == probe.AddonName &&
          row.OriginalTextsAsText == probe.OriginalTextsAsText &&
          row.GameVersion == probe.GameVersion &&
          row.SourceContentHash == probe.SourceContentHash);

  /// <summary>Selects an existing row after applying legacy language matching.</summary>
  private static ToDoText? SelectToDoRow(
      IEnumerable<ToDoText> rows,
      ToDoText probe,
      bool requireEngine,
      bool requireTranslation) => rows
      .Where(row =>
          RuntimeLanguageHelper.LanguagesMatch(row.TranslationLang, probe.TranslationLang) &&
          LegacyWriteSourceLanguagesMatch(row.OriginalLang, probe.OriginalLang) &&
          (!requireEngine || row.TranslationEngine == probe.TranslationEngine) &&
          (!requireTranslation || ShouldSaveToDB(row.TranslatedTextsAsText)))
      .OrderByDescending(row => row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
      .ThenByDescending(row => row.Id)
      .FirstOrDefault();

  /// <summary>Reads a managed payload without converting a failed read into a DB miss.</summary>
  private async Task<T> ReadSurfaceAsync<T>(
      string domain,
      object identity,
      Func<EchoglossianDbContext, CancellationToken, Task<T>> read)
  {
    var coordinator = this.persistenceCoordinator ??
        throw new InvalidOperationException("Persistence is unavailable.");
    _ = coordinator.TryScheduleRead(
        new PersistenceWorkKey(domain, JsonConvert.SerializeObject(identity)),
        PersistencePriority.Interactive,
        read,
        publish: null,
        out var completion);
    var result = await completion.ConfigureAwait(false);
    return result.Status == PersistenceCompletionStatus.Succeeded
        ? result.Value!
        : throw new InvalidOperationException(
            $"Persistence read {domain} ended with {result.Status}.", result.Error);
  }

  /// <summary>Executes a retry-safe mutation through the process-wide SQLite writer.</summary>
  private async Task<PersistenceWriteResult> WriteSurfaceAsync(
      string domain,
      object identity,
      Func<EchoglossianDbContext, CancellationToken, Task<bool>> mutate,
      Action? publish = null)
  {
    if (this.persistenceCoordinator is not { } coordinator)
    {
      return new PersistenceWriteResult(PersistenceCompletionStatus.Rejected, 0, null);
    }

    _ = coordinator.TryScheduleWrite(
        new PersistenceWriteRequest(
            new PersistenceWorkKey(domain, JsonConvert.SerializeObject(identity)),
            PersistencePriority.Interactive,
            async (context, token) =>
                new PersistenceWriteMutation(await mutate(context, token).ConfigureAwait(false)),
            publish ?? (static () => { })),
        out var completion);
    return await completion.ConfigureAwait(false);
  }
}
