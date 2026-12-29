// <copyright file="DialoguePersistenceOperations.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.EFCoreSqlite.Models.Journal;
using Echoglossian.Persistence;
using Echoglossian.Translators.Helpers;
using Microsoft.EntityFrameworkCore;

namespace Echoglossian;

/// <summary>Defines coordinator-owned dialogue database operations.</summary>
public partial class Echoglossian
{
  /// <summary>Finds one reusable Talk row using the historical lookup contract.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested Talk row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<TalkMessage?> FindTalkMessageAsync(
      EchoglossianDbContext context,
      TalkMessage requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await context.TalkMessage.AsNoTracking()
        .Where(row => row.SenderName == requested.SenderName &&
                      row.OriginalTalkMessage == requested.OriginalTalkMessage &&
                      row.TranslationLang == requested.TranslationLang)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = OrderTalkMessageLookupQuery(rows
            .Where(row => scope.Matches(
                row.OriginalTalkMessageLang,
                row.TranslationLang,
                row.TranslationEngine))
            .AsQueryable())
        .FirstOrDefault();
    if (found == null ||
        found.OriginalTalkMessage != requested.OriginalTalkMessage ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            found.OriginalTalkMessage,
            found.TranslatedTalkMessage,
            found.OriginalTalkMessageLang,
            found.TranslationLang) ||
        !HasValidStoredDialogueFormat(found.OriginalTalkMessage, found.TranslatedTalkMessage))
    {
      return null;
    }

    var projection = CloneTalkMessage(found);
    projection.TranslatedSenderName = ReadStoredSpeaker(found.SenderName, found.TranslatedSenderName);
    return projection;
  }

  /// <summary>Finds one reusable BattleTalk row using the historical lookup contract.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested BattleTalk row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<BattleTalkMessage?> FindBattleTalkMessageAsync(
      EchoglossianDbContext context,
      BattleTalkMessage requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await context.BattleTalkMessage.AsNoTracking()
        .Where(row => row.SenderName == requested.SenderName &&
                      row.OriginalBattleTalkMessage == requested.OriginalBattleTalkMessage &&
                      row.TranslationLang == requested.TranslationLang &&
                      row.TranslatedBattleTalkMessage != null &&
                      row.TranslatedBattleTalkMessage != string.Empty)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = OrderBattleTalkMessageLookupQuery(rows
            .Where(row => scope.Matches(
                row.OriginalBattleTalkMessageLang,
                row.TranslationLang,
                row.TranslationEngine))
            .AsQueryable())
        .FirstOrDefault();
    if (found == null ||
        found.OriginalBattleTalkMessage != requested.OriginalBattleTalkMessage ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            found.OriginalBattleTalkMessage,
            found.TranslatedBattleTalkMessage,
            found.OriginalBattleTalkMessageLang,
            found.TranslationLang) ||
        !HasValidStoredDialogueFormat(found.OriginalBattleTalkMessage, found.TranslatedBattleTalkMessage))
    {
      return null;
    }

    var projection = CloneBattleTalkMessage(found);
    projection.TranslatedSenderName = ReadStoredSpeaker(found.SenderName, found.TranslatedSenderName);
    return projection;
  }

  /// <summary>Applies the live dialogue format checks to fields from older database rows.</summary>
  private static bool HasValidStoredDialogueFormat(string? original, string? translated) =>
      !StructuredDialogueTranslationResponseValidator.ContainsProtocolMarkup(translated) &&
      DialogueGlossaryTermProtector.PreservesMarkers(original, translated);

  /// <summary>Discards an invalid name independently of the line. Proper names can stay unchanged.</summary>
  private static string? ReadStoredSpeaker(string? original, string? translated) =>
      string.IsNullOrEmpty(translated) ||
      (TranslationResultGuard.IsPersistableTranslation(translated) &&
       HasValidStoredDialogueFormat(original, translated))
          ? translated
          : null;

  /// <summary>Finds one reusable TalkSubtitle row using the historical lookup contract.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested TalkSubtitle row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<TalkSubtitleMessage?> FindTalkSubtitleMessageAsync(
      EchoglossianDbContext context,
      TalkSubtitleMessage requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await context.TalkSubtitleMessage.AsNoTracking()
        .Where(row => row.OriginalTalkSubtitleMessage == requested.OriginalTalkSubtitleMessage &&
                      row.TranslationLang == requested.TranslationLang)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = rows.FirstOrDefault(row => scope.Matches(
        row.OriginalTalkSubtitleMessageLang,
        row.TranslationLang,
        row.TranslationEngine));
    return found != null &&
           found.OriginalTalkSubtitleMessage == requested.OriginalTalkSubtitleMessage &&
           TranslationPersistenceGuard.IsUsableDialogueTranslation(
               found.OriginalTalkSubtitleMessage,
               found.TranslatedTalkSubtitleMessage,
               found.OriginalTalkSubtitleMessageLang,
               found.TranslationLang)
        ? CloneTalkSubtitleMessage(found)
        : null;
  }

  /// <summary>Finds one reusable MiniTalk row using the historical lookup contract.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested MiniTalk row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<MiniTalkMessage?> FindMiniTalkMessageAsync(
      EchoglossianDbContext context,
      MiniTalkMessage requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await context.MiniTalkMessage.AsNoTracking()
        .Where(row => row.OriginalMiniTalkMessage == requested.OriginalMiniTalkMessage &&
                      row.TranslationLang == requested.TranslationLang)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = rows.FirstOrDefault(row => scope.Matches(
        row.OriginalMiniTalkMessageLang,
        row.TranslationLang,
        row.TranslationEngine));
    return found != null &&
           found.OriginalMiniTalkMessage == requested.OriginalMiniTalkMessage &&
           TranslationPersistenceGuard.IsUsableDialogueTranslation(
               found.OriginalMiniTalkMessage,
               found.TranslatedMiniTalkMessage,
               found.OriginalMiniTalkMessageLang,
               found.TranslationLang)
        ? CloneMiniTalkMessage(found)
        : null;
  }

  /// <summary>Finds one reusable SelectString row using the historical lookup contract.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested SelectString row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<SelectString?> FindSelectStringAsync(
      EchoglossianDbContext context,
      SelectString requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    var rows = await context.SelectString.AsNoTracking()
        .Where(row => row.OriginalSelectString == requested.OriginalSelectString &&
                      row.OriginalOptionsAsText == requested.OriginalOptionsAsText &&
                      row.TranslationLang == requested.TranslationLang)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = rows.FirstOrDefault(row => scope.Matches(
        row.OriginalSelectStringLang,
        row.TranslationLang,
        row.TranslationEngine));
    return found != null &&
           found.OriginalSelectString == requested.OriginalSelectString &&
           found.OriginalOptionsAsText == requested.OriginalOptionsAsText
        ? CloneSelectString(found)
        : null;
  }

  /// <summary>Finds one reusable generic selection-dialog row.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="requested">The requested selection-dialog row.</param>
  /// <param name="scope">The captured reuse scope.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<SelectionDialogText?> FindSelectionDialogTextAsync(
      EchoglossianDbContext context,
      SelectionDialogText requested,
      TranslationReuseScope scope,
      CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(requested.AddonName) ||
        string.IsNullOrWhiteSpace(requested.OriginalTextsAsText))
    {
      return null;
    }

    var rows = await context.SelectionDialogTexts.AsNoTracking()
        .Where(row => row.AddonName == requested.AddonName &&
                      row.OriginalTextsAsText == requested.OriginalTextsAsText)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = SelectPreferredSelectionDialogText(
        rows.Where(row => RuntimeLanguageHelper.LanguagesMatch(
                              row.TranslationLang,
                              requested.TranslationLang) &&
                          scope.Matches(
                              row.OriginalLang,
                              row.TranslationLang,
                              row.TranslationEngine)),
        requested);
    return found != null && ShouldSaveToDB(found.TranslatedTextsAsText)
        ? CloneSelectionDialogText(found)
        : null;
  }

  /// <summary>Finds one exact quest dialogue metadata row.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="lookup">The exact logical lookup.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A detached matching row, or <see langword="null" />.</returns>
  internal static async Task<QuestDialogueMetadata?> FindQuestDialogueMetadataAsync(
      EchoglossianDbContext context,
      QuestDialogueMetadataLookup lookup,
      CancellationToken cancellationToken)
  {
    if (string.IsNullOrWhiteSpace(lookup.SourceRowKey))
    {
      return null;
    }

    var matches = await context.QuestDialogueMetadata.AsNoTracking()
        .Where(row => row.QuestId == lookup.QuestId &&
                      row.QuestSequence == lookup.QuestSequence &&
                      row.SourceLanguageCode == lookup.SourceLanguageCode &&
                      row.GameVersion == lookup.GameVersion &&
                      row.SourceRowKey == lookup.SourceRowKey &&
                      row.SourceTextHash == lookup.SourceTextHash &&
                      row.DerivationVersion == lookup.DerivationVersion)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var found = matches.SingleOrDefault();
    return found == null ? null : CloneQuestDialogueMetadata(found);
  }

  /// <summary>Creates one tracked Talk insert from a caller-owned snapshot.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static (TalkMessage Row, bool Changed) InsertTalkMessage(
      EchoglossianDbContext context,
      TalkMessage snapshot)
  {
    var inserted = CloneTalkMessage(snapshot);
    inserted.Id = 0;
    inserted.RowVersion = null;
    context.TalkMessage.Add(inserted);
    return (inserted, true);
  }

  /// <summary>Creates one tracked BattleTalk insert from a caller-owned snapshot.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static (BattleTalkMessage Row, bool Changed) InsertBattleTalkMessage(
      EchoglossianDbContext context,
      BattleTalkMessage snapshot)
  {
    var inserted = CloneBattleTalkMessage(snapshot);
    inserted.Id = 0;
    inserted.RowVersion = null;
    context.BattleTalkMessage.Add(inserted);
    return (inserted, true);
  }

  /// <summary>Creates one tracked TalkSubtitle insert from a caller-owned snapshot.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static (TalkSubtitleMessage Row, bool Changed) InsertTalkSubtitleMessage(
      EchoglossianDbContext context,
      TalkSubtitleMessage snapshot)
  {
    var inserted = CloneTalkSubtitleMessage(snapshot);
    inserted.Id = 0;
    inserted.RowVersion = null;
    context.TalkSubtitleMessage.Add(inserted);
    return (inserted, true);
  }

  /// <summary>Creates one tracked MiniTalk insert from a caller-owned snapshot.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static (MiniTalkMessage Row, bool Changed) InsertMiniTalkMessage(
      EchoglossianDbContext context,
      MiniTalkMessage snapshot)
  {
    var inserted = CloneMiniTalkMessage(snapshot);
    inserted.Id = 0;
    inserted.RowVersion = null;
    context.MiniTalkMessage.Add(inserted);
    return (inserted, true);
  }

  /// <summary>Creates one tracked SelectString insert from a caller-owned snapshot.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static (SelectString Row, bool Changed) InsertSelectString(
      EchoglossianDbContext context,
      SelectString snapshot)
  {
    var inserted = CloneSelectString(snapshot);
    inserted.Id = 0;
    inserted.RowVersion = null;
    context.SelectString.Add(inserted);
    return (inserted, true);
  }

  /// <summary>Upserts the most recent exact-engine Talk row.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static async Task<(TalkMessage Row, bool Changed)> UpsertTalkMessageAsync(
      EchoglossianDbContext context,
      TalkMessage snapshot,
      CancellationToken cancellationToken)
  {
    var rows = await context.TalkMessage
        .Where(row => row.SenderName == snapshot.SenderName &&
                      row.OriginalTalkMessage == snapshot.OriginalTalkMessage &&
                      row.TranslationLang == snapshot.TranslationLang &&
                      row.TranslationEngine == snapshot.TranslationEngine)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var existing = OrderTalkMessageLookupQuery(rows.AsQueryable())
        .FirstOrDefault(row => LegacyWriteSourceLanguagesMatch(
            row.OriginalTalkMessageLang,
            snapshot.OriginalTalkMessageLang));
    if (existing == null)
    {
      var inserted = CloneTalkMessage(snapshot);
      inserted.Id = 0;
      inserted.RowVersion = null;
      inserted.CreatedDate ??= DateTime.Now;
      inserted.UpdatedDate ??= inserted.CreatedDate;
      context.TalkMessage.Add(inserted);
      return (inserted, true);
    }

    var changed = existing.TranslatedSenderName != snapshot.TranslatedSenderName ||
                  existing.TranslatedTalkMessage != snapshot.TranslatedTalkMessage ||
                  !ByteArraysEqual(
                      existing.RTLLangTranslationImageData,
                      snapshot.RTLLangTranslationImageData);
    if (changed)
    {
      existing.TranslatedSenderName = snapshot.TranslatedSenderName;
      existing.TranslatedTalkMessage = snapshot.TranslatedTalkMessage;
      existing.RTLLangTranslationImageData = snapshot.RTLLangTranslationImageData?.ToArray();
      existing.UpdatedDate = DateTime.Now;
    }

    return (existing, changed);
  }

  /// <summary>Upserts the most recent exact-engine BattleTalk row.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static async Task<(BattleTalkMessage Row, bool Changed)> UpsertBattleTalkMessageAsync(
      EchoglossianDbContext context,
      BattleTalkMessage snapshot,
      CancellationToken cancellationToken)
  {
    var rows = await context.BattleTalkMessage
        .Where(row => row.SenderName == snapshot.SenderName &&
                      row.OriginalBattleTalkMessage == snapshot.OriginalBattleTalkMessage &&
                      row.TranslationLang == snapshot.TranslationLang &&
                      row.TranslationEngine == snapshot.TranslationEngine)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var existing = OrderBattleTalkMessageLookupQuery(rows.AsQueryable())
        .FirstOrDefault(row => LegacyWriteSourceLanguagesMatch(
            row.OriginalBattleTalkMessageLang,
            snapshot.OriginalBattleTalkMessageLang));
    if (existing == null)
    {
      var inserted = CloneBattleTalkMessage(snapshot);
      inserted.Id = 0;
      inserted.RowVersion = null;
      inserted.CreatedDate ??= DateTime.Now;
      inserted.UpdatedDate ??= inserted.CreatedDate;
      context.BattleTalkMessage.Add(inserted);
      return (inserted, true);
    }

    var changed = existing.TranslatedSenderName != snapshot.TranslatedSenderName ||
                  existing.TranslatedBattleTalkMessage != snapshot.TranslatedBattleTalkMessage ||
                  !ByteArraysEqual(
                      existing.RTLLangTranslationImageData,
                      snapshot.RTLLangTranslationImageData);
    if (changed)
    {
      existing.TranslatedSenderName = snapshot.TranslatedSenderName;
      existing.TranslatedBattleTalkMessage = snapshot.TranslatedBattleTalkMessage;
      existing.RTLLangTranslationImageData = snapshot.RTLLangTranslationImageData?.ToArray();
      existing.UpdatedDate = DateTime.Now;
    }

    return (existing, changed);
  }

  /// <summary>Upserts one generic selection-dialog row.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="snapshot">The detached row snapshot.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>The tracked row and changed state.</returns>
  internal static async Task<(SelectionDialogText Row, bool Changed)> UpsertSelectionDialogTextAsync(
      EchoglossianDbContext context,
      SelectionDialogText snapshot,
      CancellationToken cancellationToken)
  {
    var rows = await context.SelectionDialogTexts
        .Where(row => row.AddonName == snapshot.AddonName &&
                      row.OriginalTextsAsText == snapshot.OriginalTextsAsText)
        .ToListAsync(cancellationToken)
        .ConfigureAwait(false);
    var existing = SelectSelectionDialogTextForSave(rows, snapshot);
    if (existing == null)
    {
      var inserted = CloneSelectionDialogText(snapshot);
      inserted.Id = 0;
      inserted.RowVersion = null;
      context.SelectionDialogTexts.Add(inserted);
      return (inserted, true);
    }

    var before = CloneSelectionDialogText(existing);
    MergeSelectionDialogTextValues(existing, snapshot);
    var changed = !SelectionDialogValuesEqual(before, existing);
    if (!changed)
    {
      existing.UpdatedDate = before.UpdatedDate;
    }

    return (existing, changed);
  }

  /// <summary>Upserts exact quest dialogue metadata rows inside the coordinator transaction.</summary>
  /// <param name="context">The coordinator-owned context.</param>
  /// <param name="rows">The detached metadata rows.</param>
  /// <param name="cancellationToken">The worker cancellation token.</param>
  /// <returns>A task completed when the SQL mutations have been staged.</returns>
  internal static async Task UpsertQuestDialogueMetadataBatchAsync(
      EchoglossianDbContext context,
      IReadOnlyList<QuestDialogueMetadata> rows,
      CancellationToken cancellationToken)
  {
    var rowsByLogicalKey = rows
        .GroupBy(row => new
        {
          row.QuestId,
          row.QuestSequence,
          row.SourceLanguageCode,
          row.GameVersion,
          row.SourceRowKey,
          row.SourceTextHash,
          row.DerivationVersion,
        })
        .Select(group => group.MaxBy(row => row.UpdatedAtUtc)!);
    foreach (var row in rowsByLogicalKey)
    {
      await context.Database.ExecuteSqlInterpolatedAsync(
          $"""
          INSERT INTO questdialoguemetadata (
              QuestId, QuestSequence, SourceLanguageCode, GameVersion,
              QuestSheetId, QuestTextSheetName, SourceRowKey, SourceTextHash,
              SourceTextPreview, SpeakerHint, AddresseeHint, SpeakerRoleHint,
              AddresseeRoleHint, Provenance, ConfidenceTier, DerivationVersion,
              CreatedAtUtc, UpdatedAtUtc)
          VALUES (
              {row.QuestId}, {row.QuestSequence}, {row.SourceLanguageCode}, {row.GameVersion},
              {row.QuestSheetId}, {row.QuestTextSheetName}, {row.SourceRowKey}, {row.SourceTextHash},
              {row.SourceTextPreview}, {row.SpeakerHint}, {row.AddresseeHint}, {row.SpeakerRoleHint},
              {row.AddresseeRoleHint}, {row.Provenance}, {row.ConfidenceTier}, {row.DerivationVersion},
              {row.CreatedAtUtc}, {row.UpdatedAtUtc})
          ON CONFLICT (
              QuestId, QuestSequence, SourceLanguageCode, GameVersion,
              SourceRowKey, SourceTextHash, DerivationVersion)
          DO UPDATE SET
              QuestSheetId = excluded.QuestSheetId,
              QuestTextSheetName = excluded.QuestTextSheetName,
              SourceTextPreview = excluded.SourceTextPreview,
              SpeakerHint = excluded.SpeakerHint,
              AddresseeHint = excluded.AddresseeHint,
              SpeakerRoleHint = excluded.SpeakerRoleHint,
              AddresseeRoleHint = excluded.AddresseeRoleHint,
              Provenance = excluded.Provenance,
              ConfidenceTier = excluded.ConfidenceTier,
              UpdatedAtUtc = excluded.UpdatedAtUtc
          WHERE excluded.UpdatedAtUtc >= questdialoguemetadata.UpdatedAtUtc;
          """,
          cancellationToken).ConfigureAwait(false);
    }
  }

  /// <summary>Copies one Talk row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static TalkMessage CloneTalkMessage(TalkMessage row) => new(
      row.SenderName,
      row.OriginalTalkMessage,
      row.OriginalTalkMessageLang,
      row.OriginalSenderNameLang,
      row.TranslatedSenderName,
      row.TranslatedTalkMessage,
      row.TranslationLang,
      row.TranslationEngine,
      row.RTLLangTranslationImageData?.ToArray(),
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one BattleTalk row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static BattleTalkMessage CloneBattleTalkMessage(BattleTalkMessage row) => new(
      row.SenderName,
      row.OriginalBattleTalkMessage,
      row.OriginalBattleTalkMessageLang,
      row.OriginalSenderNameLang,
      row.TranslatedSenderName,
      row.TranslatedBattleTalkMessage,
      row.TranslationLang,
      row.TranslationEngine,
      row.RTLLangTranslationImageData?.ToArray(),
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one TalkSubtitle row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static TalkSubtitleMessage CloneTalkSubtitleMessage(TalkSubtitleMessage row) => new(
      row.OriginalTalkSubtitleMessage,
      row.OriginalTalkSubtitleMessageLang,
      row.TranslatedTalkSubtitleMessage,
      row.TranslationLang,
      row.TranslationEngine,
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one MiniTalk row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static MiniTalkMessage CloneMiniTalkMessage(MiniTalkMessage row) => new(
      row.OriginalMiniTalkMessage,
      row.OriginalMiniTalkMessageLang,
      row.TranslatedMiniTalkMessage,
      row.TranslationLang,
      row.TranslationEngine,
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one SelectString row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static SelectString CloneSelectString(SelectString row) => new(
      row.OriginalSelectString,
      row.OriginalSelectStringLang,
      row.OriginalOptionsAsText,
      row.TranslatedSelectString,
      row.TranslatedOptionsAsText,
      row.TranslationLang,
      row.TranslationEngine,
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one generic selection-dialog row without sharing caller-owned mutable state.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static SelectionDialogText CloneSelectionDialogText(SelectionDialogText row) => new(
      row.AddonName,
      row.OriginalTextsAsText,
      row.OriginalLang,
      row.TranslatedTextsAsText,
      row.TranslationLang,
      row.TranslationEngine,
      row.GameVersion,
      row.SourceContentHash,
      row.CreatedDate,
      row.UpdatedDate)
  {
    Id = row.Id,
    RowVersion = row.RowVersion?.ToArray(),
  };

  /// <summary>Copies one quest dialogue metadata row.</summary>
  /// <param name="row">The source row.</param>
  /// <returns>The detached copy.</returns>
  internal static QuestDialogueMetadata CloneQuestDialogueMetadata(QuestDialogueMetadata row) => new()
  {
    Id = row.Id,
    QuestId = row.QuestId,
    QuestSequence = row.QuestSequence,
    SourceLanguageCode = row.SourceLanguageCode,
    GameVersion = row.GameVersion,
    QuestSheetId = row.QuestSheetId,
    QuestTextSheetName = row.QuestTextSheetName,
    SourceRowKey = row.SourceRowKey,
    SourceTextHash = row.SourceTextHash,
    SourceTextPreview = row.SourceTextPreview,
    SpeakerHint = row.SpeakerHint,
    AddresseeHint = row.AddresseeHint,
    SpeakerRoleHint = row.SpeakerRoleHint,
    AddresseeRoleHint = row.AddresseeRoleHint,
    Provenance = row.Provenance,
    ConfidenceTier = row.ConfidenceTier,
    DerivationVersion = row.DerivationVersion,
    CreatedAtUtc = row.CreatedAtUtc,
    UpdatedAtUtc = row.UpdatedAtUtc,
  };

  private static SelectionDialogText? SelectSelectionDialogTextForSave(
      IEnumerable<SelectionDialogText> rows,
      SelectionDialogText requested)
  {
    return rows
        .Where(row => RuntimeLanguageHelper.LanguagesMatch(
                          row.TranslationLang,
                          requested.TranslationLang) &&
                      LegacyWriteSourceLanguagesMatch(
                          row.OriginalLang,
                          requested.OriginalLang))
        .OrderByDescending(row =>
            !string.IsNullOrWhiteSpace(requested.SourceContentHash) &&
            string.Equals(
                row.SourceContentHash,
                requested.SourceContentHash,
                StringComparison.Ordinal))
        .ThenByDescending(row =>
            !string.IsNullOrWhiteSpace(requested.GameVersion) &&
            string.Equals(
                row.GameVersion,
                requested.GameVersion,
                StringComparison.Ordinal))
        .ThenByDescending(row => row.UpdatedDate ?? row.CreatedDate ?? DateTime.MinValue)
        .ThenByDescending(row => row.Id)
        .FirstOrDefault();
  }

  private static bool SelectionDialogValuesEqual(
      SelectionDialogText left,
      SelectionDialogText right)
  {
    return left.AddonName == right.AddonName &&
           left.OriginalTextsAsText == right.OriginalTextsAsText &&
           left.OriginalLang == right.OriginalLang &&
           left.TranslatedTextsAsText == right.TranslatedTextsAsText &&
           left.TranslationLang == right.TranslationLang &&
           left.TranslationEngine == right.TranslationEngine &&
           left.GameVersion == right.GameVersion &&
           left.SourceContentHash == right.SourceContentHash &&
           left.CreatedDate == right.CreatedDate;
  }

  private static bool ByteArraysEqual(byte[]? left, byte[]? right)
  {
    return ReferenceEquals(left, right) ||
           (left != null && right != null && left.AsSpan().SequenceEqual(right));
  }

  /// <summary>Formats one coordinator result for compatibility callers.</summary>
  /// <param name="result">The terminal persistence result.</param>
  /// <param name="tableName">The logical table name.</param>
  /// <returns>The compatibility status string.</returns>
  private static string FormatDialoguePersistenceResult(
      PersistenceWriteResult result,
      string tableName)
  {
    return result.Status switch
    {
      PersistenceCompletionStatus.Succeeded => $"Data persisted to {tableName} table.",
      PersistenceCompletionStatus.Unchanged => $"Data unchanged in {tableName} table.",
      PersistenceCompletionStatus.Cancelled => "Persistence cancelled.",
      PersistenceCompletionStatus.Rejected => "Persistence rejected.",
      _ => $"ErrorSavingData: {result.Error}",
    };
  }

  /// <summary>Only committed writes or matching existing rows count as saved dialogue.</summary>
  internal static bool WasDialogueSaved(PersistenceWriteResult result)
  {
    return result.Status is PersistenceCompletionStatus.Succeeded or PersistenceCompletionStatus.Unchanged;
  }

  /// <summary>Publishes the optional clipboard side effect after persistence succeeds.</summary>
  /// <typeparam name="T">The dialogue row type.</typeparam>
  /// <param name="row">The detached caller-owned row.</param>
  /// <param name="result">The terminal persistence result.</param>
  private static void PublishDialogueClipboardAfterCommit<T>(
      T row,
      PersistenceWriteResult result)
  {
    if (WasDialogueSaved(result) && ShouldCopyTranslationToClipboard())
    {
      ImGui.SetClipboardText(row?.ToString() ?? string.Empty);
    }
  }
}
