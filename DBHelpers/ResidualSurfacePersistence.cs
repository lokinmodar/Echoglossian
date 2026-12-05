// <copyright file="ResidualSurfacePersistence.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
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

  private Task? tooltipProjectionRecovery;
  private DateTime tooltipProjectionRetryAfter;

  /// <summary>Starts coordinated recovery when startup could not preload Tooltip rows.</summary>
  private bool EnsureTooltipProjection()
  {
    if (TooltipTextCacheManager.IsPreloaded)
    {
      return true;
    }

    if (this.tooltipProjectionRecovery is not { IsCompleted: false } &&
        DateTime.UtcNow >= this.tooltipProjectionRetryAfter)
    {
      this.tooltipProjectionRetryAfter = DateTime.UtcNow.AddSeconds(2);
      this.tooltipProjectionRecovery = this.RecoverTooltipProjectionAsync();
    }

    return false;
  }

  /// <summary>Retries the existing Tooltip projection on a coordinator reader.</summary>
  internal async Task RecoverTooltipProjectionAsync()
  {
    try
    {
      var revision = TooltipTextCacheManager.Revision;
      var rows = await this.ReadSurfaceAsync(
          "tooltip-recovery",
          revision,
          (context, token) => TooltipTextCacheManager.PreloadQuery(context).ToListAsync(token))
          .ConfigureAwait(false);
      _ = TooltipTextCacheManager.TryPublishPreload(rows, revision);
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Debug($"Tooltip projection recovery failed: {exception.Message}");
    }
  }

  /// <summary>Returns a cached dedicated Tooltip payload.</summary>
  public TooltipText? FindTooltipText(TooltipText probe)
  {
    return TooltipTextCacheManager.TryFindMatch(
        probe.AddonName ?? string.Empty,
        this.GetTooltipScope(probe),
        probe.GameVersion,
        probe.OriginalTextsAsText ?? string.Empty,
        probe.SourceContentHash ?? string.Empty);
  }

  /// <summary>Returns cached candidates for Tooltip native text recovery.</summary>
  public IReadOnlyList<TooltipText> FindTooltipTextCandidates(TooltipText probe)
  {
    return TooltipTextCacheManager.GetCandidates(
        probe.AddonName ?? string.Empty, this.GetTooltipScope(probe), probe.GameVersion);
  }

  /// <summary>Saves a dedicated Tooltip payload and publishes it only after commit.</summary>
  public async Task<string> InsertTooltipTextData(
      TooltipText row,
      Func<Action, bool>? publishIfCurrent = null)
  {
    if (!ShouldSaveToDB(row.TranslatedTextsAsText))
    {
      return "No data to save.";
    }

    row.GameVersion ??= GetGameVersion();
    TooltipText? persisted = null;
    var result = await this.WriteSurfaceAsync(
        "tooltip-write",
        new
        {
          row.AddonName, row.OriginalTextsAsText, row.GameVersion,
          row.SourceContentHash, row.OriginalLang, row.TranslationLang,
          row.TranslationEngine, row.TranslatedTextsAsText,
        },
        async (context, token) =>
        {
          var rows = await MatchTooltipPayload(context.TooltipTexts, row)
              .ToListAsync(token).ConfigureAwait(false);
          var matchingLocal = MatchTooltipPayload(context.TooltipTexts.Local.AsQueryable(), row);
          persisted = rows.Union(matchingLocal)
              .Where(candidate =>
                  RuntimeLanguageHelper.LanguagesMatch(candidate.TranslationLang, row.TranslationLang) &&
                  LegacyWriteSourceLanguagesMatch(candidate.OriginalLang, row.OriginalLang) &&
                  candidate.TranslationEngine == row.TranslationEngine)
              .OrderByDescending(candidate => candidate.UpdatedDate ?? candidate.CreatedDate ?? DateTime.MinValue)
              .ThenByDescending(candidate => candidate.Id)
              .FirstOrDefault();
          if (persisted is null)
          {
            persisted = CloneTooltipText(row);
            context.TooltipTexts.Attach(persisted);
            return true;
          }

          if (persisted.TranslatedTextsAsText == row.TranslatedTextsAsText)
          {
            return false;
          }

          persisted.TranslatedTextsAsText = row.TranslatedTextsAsText;
          persisted.UpdatedDate = DateTime.Now;
          return true;
        },
        () =>
        {
          if (persisted is not { } rowToPublish)
          {
            return;
          }

          var snapshot = CloneTooltipText(rowToPublish);
          if (publishIfCurrent is null)
          {
            TooltipTextCacheManager.Update(snapshot);
          }
          else
          {
            _ = publishIfCurrent(() => TooltipTextCacheManager.Update(snapshot));
          }
        }).ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "TooltipTexts");
  }

  /// <summary>Captures the native Tooltip reuse rules.</summary>
  private TranslationReuseScope GetTooltipScope(TooltipText probe) => new(
      probe.OriginalLang ?? string.Empty,
      probe.TranslationLang ?? string.Empty,
      probe.TranslationEngine,
      this.configuration.TranslateAlreadyTranslatedTexts);

  /// <summary>Filters the exact Tooltip payload identity.</summary>
  private static IQueryable<TooltipText> MatchTooltipPayload(IQueryable<TooltipText> rows, TooltipText probe) =>
      rows.Where(row =>
          row.AddonName == probe.AddonName &&
          row.OriginalTextsAsText == probe.OriginalTextsAsText &&
          row.GameVersion == probe.GameVersion &&
          row.SourceContentHash == probe.SourceContentHash);

  /// <summary>Copies a Tooltip entity so cache snapshots never retain tracking state.</summary>
  private static TooltipText CloneTooltipText(TooltipText row) => new()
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
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Reads a stored hint using the existing dialogue reuse scope.</summary>
  internal Task<TextGimmickHintMessage?> FindGimmickHintAsync(TextGimmickHintMessage probe)
  {
    if (!TranslationReuseScope.TryCreateForPersistedRow(
            this.configuration, probe.OriginalLang, probe.TranslationLang,
            probe.TranslationEngine, out var scope))
    {
      return Task.FromResult<TextGimmickHintMessage?>(null);
    }

    return this.ReadSurfaceAsync(
        "gimmick-hint-read",
        new { probe.OriginalText, probe.TranslationLang, scope },
        async (context, token) =>
        {
          var rows = await context.TextGimmickHintMessage.AsNoTracking()
              .Where(row => row.OriginalText == probe.OriginalText &&
                            row.TranslationLang == probe.TranslationLang)
              .ToListAsync(token).ConfigureAwait(false);
          return rows.FirstOrDefault(row =>
              scope.Matches(row.OriginalLang, row.TranslationLang, row.TranslationEngine));
        });
  }

  /// <summary>Appends a hint translation to its historical table.</summary>
  internal async Task<string> PersistGimmickHintAsync(TextGimmickHintMessage row)
  {
    if (!ShouldSaveToDB(row.TranslatedText))
    {
      return "No data to save.";
    }

    var result = await this.WriteSurfaceAsync(
        "gimmick-hint-write",
        new { row.OriginalText, row.OriginalLang, row.TranslationLang, row.TranslationEngine, row.TranslatedText },
        (context, _) =>
        {
          context.TextGimmickHintMessage.Add(new TextGimmickHintMessage(
              row.OriginalText, row.OriginalLang, row.TranslatedText,
              row.TranslationLang, row.TranslationEngine, row.CreatedDate, row.UpdatedDate));
          return Task.FromResult(true);
        }).ConfigureAwait(false);

    this.CopySurfaceTranslationAfterCommit(row.ToString(), result);
    return FormatUiSurfacePersistenceResult(result, "TextGimmickHintMessages");
  }

  /// <summary>Dispatches clipboard publication to the framework after a successful commit.</summary>
  private void CopySurfaceTranslationAfterCommit(string? text, PersistenceWriteResult result)
  {
    if (result.Status != PersistenceCompletionStatus.Succeeded ||
        !this.configuration.CopyTranslationToClipboard ||
        FrameworkInterface is not { } framework)
    {
      return;
    }

    _ = framework.RunOnFrameworkThread(() =>
    {
      if (ReferenceEquals(activeInstance, this) && this.configuration.CopyTranslationToClipboard)
      {
        ImGui.SetClipboardText(text ?? string.Empty);
      }
    });
  }

  /// <summary>Reads a managed payload without converting a failed read into a DB miss.</summary>
  private async Task<T> ReadSurfaceAsync<T>(
      string domain,
      object identity,
      Func<EchoglossianDbContext, CancellationToken, Task<T>> read)
  {
    var coordinator = this.persistenceCoordinator ??
        throw new InvalidOperationException("Persistence is unavailable.");
    var key = new PersistenceWorkKey(domain, JsonConvert.SerializeObject(identity));
    while (true)
    {
      var admission = coordinator.TryScheduleRead(
          key, PersistencePriority.Interactive, read, publish: null, out var completion);
      if (admission == PersistenceAdmissionStatus.RejectedCapacity)
      {
        await Task.Delay(25).ConfigureAwait(false);
        continue;
      }

      var result = await completion.ConfigureAwait(false);
      return result.Status == PersistenceCompletionStatus.Succeeded
          ? result.Value!
          : throw new InvalidOperationException(
              $"Persistence read {domain} ended with {result.Status}.", result.Error);
    }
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

    var request = new PersistenceWriteRequest(
        new PersistenceWorkKey(domain, JsonConvert.SerializeObject(identity)),
        PersistencePriority.Interactive,
        async (context, token) =>
            new PersistenceWriteMutation(await mutate(context, token).ConfigureAwait(false)),
        publish ?? (static () => { }));
    while (true)
    {
      var admission = coordinator.TryScheduleWrite(request, out var completion);
      if (admission == PersistenceAdmissionStatus.RejectedCapacity)
      {
        await Task.Delay(25).ConfigureAwait(false);
        continue;
      }

      return await completion.ConfigureAwait(false);
    }
  }
}
