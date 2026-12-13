// <copyright file="DialoguePersistenceWriter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Security.Cryptography;
using System.Text;

using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.Persistence;
using Newtonsoft.Json;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Routes dialogue reads and writes through the shared bounded persistence
///     coordinator and retains only committed or database-backed projections.
/// </summary>
internal sealed class DialoguePersistenceWriter
{
  private readonly IPersistenceCoordinator coordinator;
  private readonly CancellationTokenSource cancellation = new();
  private readonly object publicationGate = new();
  private readonly Dictionary<PersistenceWorkKey, object> cache = [];
  private readonly Dictionary<PersistenceWorkKey, long> publicationRevisions = [];
  private long generation;
  private bool publicationEnabled = true;

  /// <summary>Initializes a new instance of the <see cref="DialoguePersistenceWriter" /> class.</summary>
  /// <param name="coordinator">The process-lifetime persistence coordinator.</param>
  internal DialoguePersistenceWriter(IPersistenceCoordinator coordinator)
  {
    this.coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
  }

  /// <summary>Gets the owning plugin lifetime cancellation token.</summary>
  internal CancellationToken ShutdownToken => this.cancellation.Token;

  /// <summary>Prevents new admissions and late cache publication.</summary>
  internal void DisablePublication()
  {
    lock (this.publicationGate)
    {
      this.publicationEnabled = false;
      this.generation++;
      this.cache.Clear();
      this.publicationRevisions.Clear();
    }

    this.cancellation.Cancel();
  }

  /// <summary>Returns a cached Talk projection without database access.</summary>
  /// <param name="row">The requested Talk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal TalkMessage? TryFindCached(TalkMessage row, TranslationReuseScope scope) =>
      this.TryGetCached<TalkMessage>(BuildTalkKey(row, scope), Echoglossian.CloneTalkMessage);

  /// <summary>Returns a cached BattleTalk projection without database access.</summary>
  /// <param name="row">The requested BattleTalk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal BattleTalkMessage? TryFindCached(BattleTalkMessage row, TranslationReuseScope scope) =>
      this.TryGetCached<BattleTalkMessage>(BuildBattleTalkKey(row, scope), Echoglossian.CloneBattleTalkMessage);

  /// <summary>Returns a cached TalkSubtitle projection without database access.</summary>
  /// <param name="row">The requested TalkSubtitle identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal TalkSubtitleMessage? TryFindCached(TalkSubtitleMessage row, TranslationReuseScope scope) =>
      this.TryGetCached<TalkSubtitleMessage>(BuildTalkSubtitleKey(row, scope), Echoglossian.CloneTalkSubtitleMessage);

  /// <summary>Returns a cached MiniTalk projection without database access.</summary>
  /// <param name="row">The requested MiniTalk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal MiniTalkMessage? TryFindCached(MiniTalkMessage row, TranslationReuseScope scope) =>
      this.TryGetCached<MiniTalkMessage>(BuildMiniTalkKey(row, scope), Echoglossian.CloneMiniTalkMessage);

  /// <summary>Returns a cached SelectString projection without database access.</summary>
  /// <param name="row">The requested SelectString identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal SelectString? TryFindCached(SelectString row, TranslationReuseScope scope) =>
      this.TryGetCached<SelectString>(BuildSelectStringKey(row, scope), Echoglossian.CloneSelectString);

  /// <summary>Returns a cached selection-dialog projection without database access.</summary>
  /// <param name="row">The requested selection-dialog identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>A detached cached row, or <see langword="null" />.</returns>
  internal SelectionDialogText? TryFindCached(SelectionDialogText row, TranslationReuseScope scope) =>
      this.TryGetCached<SelectionDialogText>(BuildSelectionDialogKey(row, scope), Echoglossian.CloneSelectionDialogText);

  /// <summary>Returns a committed quest popup without blocking a lifecycle callback.</summary>
  internal QuestPopupText? TryFindCached(QuestPopupText row, TranslationReuseScope scope) =>
      this.TryGetCached<QuestPopupText>(BuildPopupKey(row, scope), Echoglossian.CloneQuestPopupText);

  /// <summary>Finds a popup on a bounded reader using its captured lookup policy.</summary>
  internal Task<QuestPopupText?> FindAsync(
      QuestPopupText row, TranslationReuseScope scope, bool requireSuccessfulRead) =>
      this.FindAsync<QuestPopupText>(
          BuildPopupKey(row, scope),
          (context, token) => Echoglossian.ReadQuestPopupAsync(context, row, scope, token),
          Echoglossian.CloneQuestPopupText,
          CancellationToken.None,
          requireSuccessfulRead,
          retryOnCapacity: requireSuccessfulRead);

  /// <summary>Persists a popup using the writer and publishes an exact projection after commit.</summary>
  internal Task<PersistenceWriteResult> PersistPopupAsync(QuestPopupText row, TranslationReuseScope scope) =>
      this.PersistAsync<QuestPopupText>(
          BuildPopupKey(row, scope),
          (context, token) => Echoglossian.ApplyQuestPopupAsync(context, row, token),
          Echoglossian.CloneQuestPopupText,
          CancellationToken.None,
          alternateCacheKey: BuildPopupKey(row, BuildAlternateLookupScope(scope)));

  /// <summary>Identifies a popup lookup including its legacy fallback inputs.</summary>
  private static PersistenceWorkKey BuildPopupKey(QuestPopupText row, TranslationReuseScope scope) =>
      BuildKey("quest-popup", new
      {
        row.SurfaceName, row.QuestId, row.OriginalTitle, row.OriginalBody,
        row.SourceContentHash, row.GameVersion, scope,
      });

  /// <summary>Finds one Talk row on a bounded reader.</summary>
  /// <param name="row">The requested Talk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<TalkMessage?> FindAsync(
      TalkMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<TalkMessage>(
          BuildTalkKey(row, scope),
          (context, token) => Echoglossian.FindTalkMessageAsync(context, row, scope, token),
          Echoglossian.CloneTalkMessage,
          cancellationToken);

  /// <summary>Finds one BattleTalk row on a bounded reader.</summary>
  /// <param name="row">The requested BattleTalk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<BattleTalkMessage?> FindAsync(
      BattleTalkMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<BattleTalkMessage>(
          BuildBattleTalkKey(row, scope),
          (context, token) => Echoglossian.FindBattleTalkMessageAsync(context, row, scope, token),
          Echoglossian.CloneBattleTalkMessage,
          cancellationToken);

  /// <summary>Finds one TalkSubtitle row on a bounded reader.</summary>
  /// <param name="row">The requested TalkSubtitle identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<TalkSubtitleMessage?> FindAsync(
      TalkSubtitleMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<TalkSubtitleMessage>(
          BuildTalkSubtitleKey(row, scope),
          (context, token) => Echoglossian.FindTalkSubtitleMessageAsync(context, row, scope, token),
          Echoglossian.CloneTalkSubtitleMessage,
          cancellationToken);

  /// <summary>Finds one MiniTalk row on a bounded reader.</summary>
  /// <param name="row">The requested MiniTalk identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<MiniTalkMessage?> FindAsync(
      MiniTalkMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<MiniTalkMessage>(
          BuildMiniTalkKey(row, scope),
          (context, token) => Echoglossian.FindMiniTalkMessageAsync(context, row, scope, token),
          Echoglossian.CloneMiniTalkMessage,
          cancellationToken);

  /// <summary>Finds one SelectString row on a bounded reader.</summary>
  /// <param name="row">The requested SelectString identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<SelectString?> FindAsync(
      SelectString row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<SelectString>(
          BuildSelectStringKey(row, scope),
          (context, token) => Echoglossian.FindSelectStringAsync(context, row, scope, token),
          Echoglossian.CloneSelectString,
          cancellationToken);

  /// <summary>Finds one generic selection-dialog row on a bounded reader.</summary>
  /// <param name="row">The requested selection-dialog identity.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<SelectionDialogText?> FindAsync(
      SelectionDialogText row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken) => this.FindAsync<SelectionDialogText>(
          BuildSelectionDialogKey(row, scope),
          (context, token) => Echoglossian.FindSelectionDialogTextAsync(context, row, scope, token),
          Echoglossian.CloneSelectionDialogText,
          cancellationToken);

  /// <summary>Finds one exact quest dialogue metadata row on a bounded reader.</summary>
  /// <param name="lookup">The exact metadata lookup.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal Task<QuestDialogueMetadata?> FindAsync(
      QuestDialogueMetadataLookup lookup,
      CancellationToken cancellationToken) => this.FindAsync<QuestDialogueMetadata>(
          BuildQuestDialogueMetadataKey(lookup),
          (context, token) => Echoglossian.FindQuestDialogueMetadataAsync(context, lookup, token),
          Echoglossian.CloneQuestDialogueMetadata,
          cancellationToken);

  /// <summary>Persists one Talk row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="upsert">Whether the latest exact-engine row may be refreshed.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      TalkMessage row,
      TranslationReuseScope scope,
      bool upsert,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneTalkMessage(row);
    var key = BuildTalkKey(snapshot, scope);
    return this.PersistAsync(
        key,
        async (context, token) => upsert
            ? await Echoglossian.UpsertTalkMessageAsync(context, snapshot, token).ConfigureAwait(false)
            : Echoglossian.InsertTalkMessage(context, snapshot),
        Echoglossian.CloneTalkMessage,
        cancellationToken,
        alternateCacheKey: BuildTalkKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one BattleTalk row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="upsert">Whether the latest exact-engine row may be refreshed.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      BattleTalkMessage row,
      TranslationReuseScope scope,
      bool upsert,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneBattleTalkMessage(row);
    var key = BuildBattleTalkKey(snapshot, scope);
    return this.PersistAsync(
        key,
        async (context, token) => upsert
            ? await Echoglossian.UpsertBattleTalkMessageAsync(context, snapshot, token).ConfigureAwait(false)
            : Echoglossian.InsertBattleTalkMessage(context, snapshot),
        Echoglossian.CloneBattleTalkMessage,
        cancellationToken,
        alternateCacheKey: BuildBattleTalkKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one TalkSubtitle row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      TalkSubtitleMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneTalkSubtitleMessage(row);
    return this.PersistAsync(
        BuildTalkSubtitleKey(snapshot, scope),
        (context, _) => Task.FromResult<(TalkSubtitleMessage? Row, bool Changed)>(
            Echoglossian.InsertTalkSubtitleMessage(context, snapshot)),
        Echoglossian.CloneTalkSubtitleMessage,
        cancellationToken,
        alternateCacheKey: BuildTalkSubtitleKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one MiniTalk row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      MiniTalkMessage row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneMiniTalkMessage(row);
    return this.PersistAsync(
        BuildMiniTalkKey(snapshot, scope),
        (context, _) => Task.FromResult<(MiniTalkMessage? Row, bool Changed)>(
            Echoglossian.InsertMiniTalkMessage(context, snapshot)),
        Echoglossian.CloneMiniTalkMessage,
        cancellationToken,
        alternateCacheKey: BuildMiniTalkKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one SelectString row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      SelectString row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneSelectString(row);
    return this.PersistAsync(
        BuildSelectStringKey(snapshot, scope),
        (context, _) => Task.FromResult<(SelectString? Row, bool Changed)>(
            Echoglossian.InsertSelectString(context, snapshot)),
        Echoglossian.CloneSelectString,
        cancellationToken,
        alternateCacheKey: BuildSelectStringKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one generic selection-dialog row through the serialized writer.</summary>
  /// <param name="row">The caller-owned row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistAsync(
      SelectionDialogText row,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var snapshot = Echoglossian.CloneSelectionDialogText(row);
    return this.PersistAsync(
        BuildSelectionDialogKey(snapshot, scope),
        async (context, token) =>
        {
          var result = await Echoglossian.UpsertSelectionDialogTextAsync(
                  context,
                  snapshot,
                  token)
              .ConfigureAwait(false);
          return (Row: (SelectionDialogText?)result.Row, result.Changed);
        },
        Echoglossian.CloneSelectionDialogText,
        cancellationToken,
        alternateCacheKey: BuildSelectionDialogKey(
            snapshot,
            BuildAlternateLookupScope(scope)));
  }

  /// <summary>Persists one metadata batch through the serialized background writer.</summary>
  /// <param name="rows">The caller-owned metadata rows.</param>
  /// <param name="cancellationToken">The caller cancellation token.</param>
  /// <returns>The terminal persistence result.</returns>
  internal Task<PersistenceWriteResult> PersistMetadataAsync(
      IReadOnlyList<QuestDialogueMetadata> rows,
      CancellationToken cancellationToken)
  {
    var snapshots = rows.Select(Echoglossian.CloneQuestDialogueMetadata).ToArray();
    return this.PersistAsync(
        BuildQuestDialogueMetadataBatchKey(snapshots),
        async (context, token) =>
        {
          await Echoglossian.UpsertQuestDialogueMetadataBatchAsync(context, snapshots, token)
              .ConfigureAwait(false);
          return (Row: (QuestDialogueMetadata?)null, Changed: true);
        },
        Echoglossian.CloneQuestDialogueMetadata,
        cancellationToken,
        PersistencePriority.Background,
        () => this.RemoveMetadataCacheEntries(snapshots));
  }

  /// <summary>Builds the stable cache/coalescing identity for one Talk row.</summary>
  /// <param name="row">The requested row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>The stable work key.</returns>
  internal static PersistenceWorkKey BuildTalkKey(TalkMessage row, TranslationReuseScope scope) =>
      BuildKey("dialogue-talk", new
      {
        row.SenderName,
        row.OriginalTalkMessage,
        Scope = BuildScopeIdentity(scope),
      });

  /// <summary>Builds the stable cache/coalescing identity for one BattleTalk row.</summary>
  /// <param name="row">The requested row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <returns>The stable work key.</returns>
  internal static PersistenceWorkKey BuildBattleTalkKey(BattleTalkMessage row, TranslationReuseScope scope) =>
      BuildKey("dialogue-battle-talk", new
      {
        row.SenderName,
        row.OriginalBattleTalkMessage,
        Scope = BuildScopeIdentity(scope),
      });

  private static PersistenceWorkKey BuildTalkSubtitleKey(
      TalkSubtitleMessage row,
      TranslationReuseScope scope) => BuildKey("dialogue-talk-subtitle", new
      {
        row.OriginalTalkSubtitleMessage,
        Scope = BuildScopeIdentity(scope),
      });

  private static PersistenceWorkKey BuildMiniTalkKey(
      MiniTalkMessage row,
      TranslationReuseScope scope) => BuildKey("dialogue-mini-talk", new
      {
        row.OriginalMiniTalkMessage,
        Scope = BuildScopeIdentity(scope),
      });

  private static PersistenceWorkKey BuildSelectStringKey(
      SelectString row,
      TranslationReuseScope scope) => BuildKey("dialogue-select-string", new
      {
        row.OriginalSelectString,
        row.OriginalOptionsAsText,
        Scope = BuildScopeIdentity(scope),
      });

  private static PersistenceWorkKey BuildSelectionDialogKey(
      SelectionDialogText row,
      TranslationReuseScope scope) => BuildKey("dialogue-selection-dialog", new
      {
        row.AddonName,
        row.OriginalTextsAsText,
        row.GameVersion,
        row.SourceContentHash,
        Scope = BuildScopeIdentity(scope),
      });

  private static PersistenceWorkKey BuildQuestDialogueMetadataKey(
      QuestDialogueMetadataLookup lookup) => BuildKey("quest-dialogue-metadata-read", lookup);

  private static PersistenceWorkKey BuildQuestDialogueMetadataBatchKey(
      IReadOnlyList<QuestDialogueMetadata> rows)
  {
    var identity = JsonConvert.SerializeObject(rows
        .OrderBy(row => row.QuestId)
        .ThenBy(row => row.QuestSequence)
        .ThenBy(row => row.SourceRowKey)
        .ThenBy(row => row.SourceTextHash)
        .Select(row => new
        {
          row.QuestId,
          row.QuestSequence,
          row.SourceLanguageCode,
          row.GameVersion,
          row.SourceRowKey,
          row.SourceTextHash,
          row.DerivationVersion,
        }));
    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    return new PersistenceWorkKey("quest-dialogue-metadata-write", hash);
  }

  private static object BuildScopeIdentity(TranslationReuseScope scope) => new
  {
    Source = RuntimeLanguageHelper.NormalizeLanguage(scope.SourceLanguageCode),
    Target = RuntimeLanguageHelper.NormalizeLanguage(scope.TargetLanguageCode),
    Engine = scope.RequireMatchingEngine ? scope.TranslationEngine?.ToString() ?? "<none>" : "*",
  };

  /// <summary>
  ///     Builds the complementary strict or engine-compatible lookup scope.
  /// </summary>
  /// <param name="scope">The persistence operation's captured reuse scope.</param>
  /// <returns>The complementary cache lookup scope.</returns>
  private static TranslationReuseScope BuildAlternateLookupScope(
      TranslationReuseScope scope)
  {
    return scope with
    {
      RequireMatchingEngine = !scope.RequireMatchingEngine,
    };
  }

  private static PersistenceWorkKey BuildKey(string domain, object identity) =>
      new(domain, JsonConvert.SerializeObject(identity));

  private T? TryGetCached<T>(PersistenceWorkKey key, Func<T, T> clone)
      where T : class
  {
    lock (this.publicationGate)
    {
      if (!this.publicationEnabled ||
          !this.cache.TryGetValue(key, out var cached) ||
          cached is not T typed)
      {
        return null;
      }

      return clone(typed);
    }
  }

  private async Task<T?> FindAsync<T>(
      PersistenceWorkKey key,
      Func<EchoglossianDbContext, CancellationToken, Task<T?>> readAsync,
      Func<T, T> clone,
      CancellationToken cancellationToken,
      bool requireSuccessfulRead = false,
      bool retryOnCapacity = true)
      where T : class
  {
    var cached = this.TryGetCached(key, clone);
    if (cached != null)
    {
      return cached;
    }

    while (true)
    {
      long capturedGeneration;
      long capturedRevision;
      lock (this.publicationGate)
      {
        if (!this.publicationEnabled)
        {
          return null;
        }

        capturedGeneration = this.generation;
        capturedRevision = this.GetPublicationRevision(key);
      }

      var admission = this.coordinator.TryScheduleRead(
          key,
          PersistencePriority.Interactive,
          async (context, token) =>
          {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, this.ShutdownToken);
            return await readAsync(context, linked.Token).ConfigureAwait(false);
          },
          row =>
          {
            if (row != null)
            {
              this.PublishRead(
                  capturedGeneration,
                  capturedRevision,
                  key,
                  clone(row));
            }
          },
          out var completion);

      if (admission == PersistenceAdmissionStatus.RejectedCapacity)
      {
        if (!retryOnCapacity)
        {
          return null;
        }

        await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        continue;
      }

      var result = await completion.WaitAsync(cancellationToken).ConfigureAwait(false);
      if (requireSuccessfulRead && result.Status != PersistenceCompletionStatus.Succeeded)
      {
        throw new InvalidOperationException($"Persistence read {key.Domain} ended with {result.Status}.", result.Error);
      }

      return result.Status == PersistenceCompletionStatus.Succeeded && result.Value != null
          ? clone(result.Value)
          : null;
    }
  }

  private async Task<PersistenceWriteResult> PersistAsync<T>(
      PersistenceWorkKey key,
      Func<EchoglossianDbContext, CancellationToken, Task<(T? Row, bool Changed)>> applyAsync,
      Func<T, T> clone,
      CancellationToken cancellationToken,
      PersistencePriority priority = PersistencePriority.Interactive,
      Action? publishAfterCommit = null,
      PersistenceWorkKey? alternateCacheKey = null)
      where T : class
  {
    cancellationToken.ThrowIfCancellationRequested();
    while (true)
    {
      cancellationToken.ThrowIfCancellationRequested();
      long capturedGeneration;
      lock (this.publicationGate)
      {
        if (!this.publicationEnabled)
        {
          return new PersistenceWriteResult(PersistenceCompletionStatus.Rejected, 0, null);
        }

        capturedGeneration = this.generation;
      }

      T? persisted = null;
      var admission = this.coordinator.TryScheduleWrite(
          new PersistenceWriteRequest(
              key,
              priority,
              async (context, token) =>
              {
                var result = await applyAsync(context, token).ConfigureAwait(false);
                persisted = result.Row;
                return new PersistenceWriteMutation(result.Changed);
              },
              () =>
              {
                if (persisted != null)
                {
                  this.PublishCommitted(
                      capturedGeneration,
                      key,
                      clone(persisted));
                  if (alternateCacheKey is { } alternateKey &&
                      alternateKey != key)
                  {
                      this.PublishCommitted(
                         capturedGeneration,
                         alternateKey,
                         clone(persisted));
                  }
                }

                publishAfterCommit?.Invoke();
              })
              {
                CancellationToken = cancellationToken,
              },
          out var completion);

      if (admission == PersistenceAdmissionStatus.RejectedCapacity)
      {
        await Task.Delay(25, cancellationToken).ConfigureAwait(false);
        continue;
      }

      return await completion.ConfigureAwait(false);
    }
  }

  /// <summary>Publishes a read only when no newer committed write won the key.</summary>
  private void PublishRead(
      long capturedGeneration,
      long capturedRevision,
      PersistenceWorkKey key,
      object value)
  {
    lock (this.publicationGate)
    {
      if (this.publicationEnabled &&
          this.generation == capturedGeneration &&
          this.GetPublicationRevision(key) == capturedRevision)
      {
        this.cache[key] = value;
      }
    }
  }

  /// <summary>Publishes one committed row and advances its ordering revision.</summary>
  private void PublishCommitted(
      long capturedGeneration,
      PersistenceWorkKey key,
      object value)
  {
    lock (this.publicationGate)
    {
      if (this.publicationEnabled && this.generation == capturedGeneration)
      {
        this.publicationRevisions[key] = this.GetPublicationRevision(key) + 1;
        this.cache[key] = value;
      }
    }
  }

  /// <summary>Gets the current committed-publication revision for one key.</summary>
  private long GetPublicationRevision(PersistenceWorkKey key) =>
      this.publicationRevisions.GetValueOrDefault(key);

  private void RemoveMetadataCacheEntries(IReadOnlyList<QuestDialogueMetadata> rows)
  {
    lock (this.publicationGate)
    {
      if (!this.publicationEnabled)
      {
        return;
      }

      foreach (var row in rows)
      {
        var key = BuildQuestDialogueMetadataKey(new QuestDialogueMetadataLookup(
            row.QuestId,
            row.QuestSequence,
            row.SourceLanguageCode,
            row.GameVersion,
            row.SourceRowKey,
            row.SourceTextHash,
            row.DerivationVersion));
        this.publicationRevisions[key] = this.GetPublicationRevision(key) + 1;
        this.cache.Remove(key);
      }
    }
  }
}
