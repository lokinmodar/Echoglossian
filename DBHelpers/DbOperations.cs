// <copyright file="DbOperations.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;

using Dalamud.Game.Gui.NamePlate;

namespace Echoglossian;

/// <summary>
///     Identifies one exact versioned quest dialogue metadata row.
/// </summary>
public readonly record struct QuestDialogueMetadataLookup(
    uint QuestId,
    ushort QuestSequence,
    string SourceLanguageCode,
    string GameVersion,
    string SourceRowKey,
    string SourceTextHash,
    string DerivationVersion);

/// <summary>
///  Defines operations for managing and retrieving translation data
/// </summary>
public partial class Echoglossian
{
  public static TalkMessage? FoundTalkMessage { get; set; }

  public ToastMessage? FoundToastMessage { get; set; }

  public static NamePlateMessage? FoundNamePlateMessage { get; set; }

  public static BattleTalkMessage? FoundBattleTalkMessage { get; set; }

  public static TalkSubtitleMessage? FoundTalkSubtitleMessage { get; set; }

  public static MiniTalkMessage? FoundMiniTalkMessage { get; set; }

  public static TextGimmickHintMessage? FoundTextGimmickHintMessage { get; set; }

  public static SelectString? FoundSelectStringMessage { get; set; }

  public static SelectionDialogText? FoundSelectionDialogText { get; set; }

  public static GameWindow? FoundGameWindow { get; set; }

  /// <summary>
  ///     Returns the currently loaded live configuration without re-reading the
  ///     persisted plugin config file from disk.
  /// </summary>
  /// <returns>
  ///     The active configuration instance when the plugin is loaded;
  ///     otherwise, <see langword="null" />.
  /// </returns>
  private static Config? GetActiveConfiguration()
  {
    return activeInstance?.configuration;
  }

  /// <summary>
  ///     Returns whether DB lookups should filter by translation engine using
  ///     the current live configuration.
  /// </summary>
  /// <returns>
  ///     <see langword="true" /> when stored translations should be filtered
  ///     by engine; otherwise, <see langword="false" />.
  /// </returns>
  private static bool ShouldFilterStoredTranslationsByEngine()
  {
    return GetActiveConfiguration()?.TranslateAlreadyTranslatedTexts == true;
  }

  /// <summary>
  ///     Returns whether translated text should be copied to the clipboard
  ///     using the current live configuration.
  /// </summary>
  /// <returns>
  ///     <see langword="true" /> when clipboard copy is enabled; otherwise,
  ///     <see langword="false" />.
  /// </returns>
  private static bool ShouldCopyTranslationToClipboard()
  {
    return GetActiveConfiguration()?.CopyTranslationToClipboard == true;
  }

  /// <summary>
  ///     Finds and returns a TalkMessage from the database.
  /// </summary>
  /// <param name="talkMessage">TalkMessage to be found on the Database.</param>
  /// <returns>The found <see cref="TalkMessage" />.</returns>
  public TalkMessage? FindAndReturnTalkMessage(TalkMessage talkMessage)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            talkMessage.TranslationEngine,
            out var scope))
    {
      return null;
    }

    return this.dialoguePersistenceWriter?.TryFindCached(talkMessage, scope);
  }

  /// <summary>
  ///     Finds metadata that exactly matches one quest dialogue source row and
  ///     derivation version.
  /// </summary>
  /// <param name="lookup">The exact source row lookup values.</param>
  /// <param name="cancellationToken">The token that cancels the database lookup.</param>
  /// <returns>A matching metadata row; otherwise, <see langword="null" />.</returns>
  /// <exception cref="OperationCanceledException">
  ///     The database lookup is cancelled.
  /// </exception>
  public async Task<QuestDialogueMetadata?> FindQuestDialogueMetadataAsync(
      QuestDialogueMetadataLookup lookup,
      CancellationToken cancellationToken)
  {
    var writer = this.dialoguePersistenceWriter;
    return writer == null
        ? null
        : await writer.FindAsync(lookup, cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  ///     Replaces persisted metadata rows with the supplied exact logical rows.
  /// </summary>
  /// <param name="rows">The metadata rows to persist.</param>
  /// <param name="cancellationToken">The token that cancels the database operation.</param>
  /// <exception cref="OperationCanceledException">
  ///     The database operation is cancelled.
  /// </exception>
  public async Task UpsertQuestDialogueMetadataBatchAsync(
      IReadOnlyList<QuestDialogueMetadata> rows,
      CancellationToken cancellationToken)
  {
    if (rows.Count == 0)
    {
      return;
    }

    var writer = this.dialoguePersistenceWriter;
    if (writer == null)
    {
      return;
    }

    var result = await writer.PersistMetadataAsync(rows, cancellationToken)
        .ConfigureAwait(false);
    if (result.Status is PersistenceCompletionStatus.Failed or
        PersistenceCompletionStatus.Rejected)
    {
      throw result.Error ?? new InvalidOperationException(
          "Quest dialogue metadata persistence was not accepted.");
    }
  }

  /// <summary>
  ///     Asynchronously finds and returns a TalkMessage from the database.
  /// </summary>
  /// <param name="talkMessage">The TalkMessage to find in the database.</param>
  /// <param name="cancellationToken">The token that cancels the database lookup.</param>
  /// <returns>A matching <see cref="TalkMessage" />, or <see langword="null" />.</returns>
  /// <exception cref="OperationCanceledException">
  ///     The database lookup is cancelled.
  /// </exception>
  public async Task<TalkMessage?> FindAndReturnTalkMessageAsync(
      TalkMessage talkMessage,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            talkMessage.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    return await this.dialoguePersistenceWriter.FindAsync(
        talkMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  /// Finds and returns a ToastMessage from the database.
  /// </summary>
  /// <param name="toastMessage">Formatted ToastMessage to be found in the database</param>
  /// <returns></returns>
  public bool FindToastMessage(ToastMessage toastMessage)
  {
    try
    {
      if (!TranslationReuseScope.TryCreate(
              this.configuration,
              toastMessage.TranslationEngine,
              out var scope))
      {
        this.FoundToastMessage = null;
        return false;
      }

      var localFoundToastMessage = ToastMessageCacheManager.TryFindMatch(
          toastMessage,
          scope);

      PluginRuntimeLog.Debug($"localFoundToasMessage: {localFoundToastMessage}");

      if (localFoundToastMessage == null ||
          localFoundToastMessage.OriginalToastMessage !=
          toastMessage.OriginalToastMessage)
      {
        this.FoundToastMessage = null;
        return false;
      }

      this.FoundToastMessage = localFoundToastMessage;
      return true;
    }
    catch (Exception e)
    {
      PluginRuntimeLog.Debug($"FindToastMessage exception {e}");
      return false;
    }
  }

  /// <summary>
  /// Finds and returns a non-error ToastMessage using the in-memory toast cache when
  /// available.
  /// </summary>
  /// <param name="toastMessage">Formatted ToastMessage to be found in the database.</param>
  /// <returns>The matching <see cref="ToastMessage" />, or <see langword="null" />.</returns>
  public ToastMessage? FindAndReturnToastMessage(ToastMessage toastMessage)
  {
    try
    {
      if (!TranslationReuseScope.TryCreate(
              this.configuration,
              toastMessage.TranslationEngine,
              out var scope))
      {
        return null;
      }

      var found = ToastMessageCacheManager.TryFindMatch(toastMessage, scope);
      return !string.IsNullOrWhiteSpace(found?.TranslatedToastMessage)
          ? found
          : null;
    }
    catch (Exception e)
    {
      PluginRuntimeLog.Debug($"FindAndReturnToastMessage exception {e}");
      return null;
    }
  }

  /// <summary>
  ///     Finds and returns a translated world-object nameplate row using the
  ///     shared in-memory nameplate cache.
  /// </summary>
  /// <param name="namePlateMessage">Formatted nameplate message to find.</param>
  /// <returns>The matching row, or <see langword="null" />.</returns>
  public NamePlateMessage? FindAndReturnNamePlateMessage(
      NamePlateMessage namePlateMessage)
  {
    try
    {
      if (namePlateMessage.NamePlateKind == null ||
          string.IsNullOrWhiteSpace(namePlateMessage.OriginalNamePlateText) ||
          !TranslationReuseScope.TryCreate(
              this.configuration,
              namePlateMessage.TranslationEngine,
              out var scope))
      {
        FoundNamePlateMessage = null;
        return null;
      }

      FoundNamePlateMessage = NamePlateCacheManager.TryFindMatch(
          (NamePlateKind)namePlateMessage.NamePlateKind.Value,
          namePlateMessage.OriginalNamePlateText,
          scope);
      return FoundNamePlateMessage;
    }
    catch (Exception e)
    {
      PluginRuntimeLog.Debug($"FindAndReturnNamePlateMessage exception {e}");
      FoundNamePlateMessage = null;
      return null;
    }
  }

  /// <summary>
  /// Finds and returns an ErrorToastMessage from the database.
  /// </summary>
  /// <param name="toastMessage">Formatted ErrorToastMessage to be found in the database</param>
  /// <returns></returns>
  public bool FindErrorToastMessage(ToastMessage toastMessage)
  {
    try
    {
      if (!TranslationReuseScope.TryCreate(
              this.configuration,
              toastMessage.TranslationEngine,
              out var scope))
      {
        this.FoundToastMessage = null;
        return false;
      }

      var localFoundToastMessage = ToastMessageCacheManager.TryFindMatch(
          toastMessage,
          scope);

      if (localFoundToastMessage == null ||
          localFoundToastMessage.OriginalToastMessage !=
          toastMessage.OriginalToastMessage)
      {
        this.FoundToastMessage = null;
        return false;
      }

      this.FoundToastMessage = localFoundToastMessage;
      return true;
    }
    catch (Exception e)
    {
      PluginRuntimeLog.Debug($"FindErrorToastMessage exception {e}");
      return false;
    }
  }

  /// <summary>
  ///     Finds and returns a BattleTalkMessage from the database.
  /// </summary>
  /// <param name="battleTalkMessage">Formatted BattleTalkMessage to be found in the database</param>
  /// <returns></returns>
  public BattleTalkMessage? FindAndReturnBattleTalkMessage(
      BattleTalkMessage battleTalkMessage)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            battleTalkMessage.TranslationEngine,
            out var scope))
    {
      return null;
    }

    var found = this.dialoguePersistenceWriter?.TryFindCached(
        battleTalkMessage,
        scope);
    FoundBattleTalkMessage = found;
    return found;
  }

  /// <summary>
  ///     Asynchronously finds and returns a BattleTalkMessage from the
  ///     database.
  /// </summary>
  /// <param name="battleTalkMessage">The BattleTalkMessage to find in the database.</param>
  /// <param name="cancellationToken">The token that cancels the database lookup.</param>
  /// <returns>
  ///     A matching <see cref="BattleTalkMessage" />, or <see langword="null" />.
  /// </returns>
  /// <exception cref="OperationCanceledException">
  ///     The database lookup is cancelled.
  /// </exception>
  public async Task<BattleTalkMessage?> FindAndReturnBattleTalkMessageAsync(
      BattleTalkMessage battleTalkMessage,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            battleTalkMessage.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    var found = await this.dialoguePersistenceWriter.FindAsync(
        battleTalkMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
    FoundBattleTalkMessage = found;
    return found;
  }

  /// <summary>
  /// Finds and returns a TalkSubtitleMessage from the database.
  /// </summary>
  /// <param name="talkSubtitleMessage">Formatted TalkSubtitleMessage to be found in the database</param>
  /// <returns></returns>
  public TalkSubtitleMessage? FindAndReturnTalkSubtitleMessage(
      TalkSubtitleMessage talkSubtitleMessage)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            talkSubtitleMessage.TranslationEngine,
            out var scope))
    {
      return null;
    }

    return this.dialoguePersistenceWriter?.TryFindCached(
        talkSubtitleMessage,
        scope);
  }

  /// <summary>Asynchronously finds and returns a TalkSubtitle row.</summary>
  /// <param name="talkSubtitleMessage">The requested TalkSubtitle identity.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>A matching row, or <see langword="null" />.</returns>
  public async Task<TalkSubtitleMessage?> FindAndReturnTalkSubtitleMessageAsync(
      TalkSubtitleMessage talkSubtitleMessage,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            talkSubtitleMessage.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    return await this.dialoguePersistenceWriter.FindAsync(
        talkSubtitleMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
  }

  /// <summary>
  /// Finds and returns a MiniTalkMessage from the database.
  /// </summary>
  /// <param name="miniTalkMessage">Formatted MiniTalkMessage to be found in the database.</param>
  /// <returns>The found <see cref="MiniTalkMessage" /> or <see langword="null" />.</returns>
  public MiniTalkMessage? FindAndReturnMiniTalkMessage(
      MiniTalkMessage miniTalkMessage)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            miniTalkMessage.TranslationEngine,
            out var scope))
    {
      return null;
    }

    var found = this.dialoguePersistenceWriter?.TryFindCached(
        miniTalkMessage,
        scope);
    FoundMiniTalkMessage = found;
    return found;
  }

  /// <summary>Asynchronously finds and returns a MiniTalk row.</summary>
  /// <param name="miniTalkMessage">The requested MiniTalk identity.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>A matching row, or <see langword="null" />.</returns>
  public async Task<MiniTalkMessage?> FindAndReturnMiniTalkMessageAsync(
      MiniTalkMessage miniTalkMessage,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            miniTalkMessage.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    var found = await this.dialoguePersistenceWriter.FindAsync(
        miniTalkMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
    FoundMiniTalkMessage = found;
    return found;
  }

  /// <summary>
  /// Finds and returns a SelectString from the database.
  /// </summary>
  /// <param name="selectString">Formatted SelectString to be found in the database.</param>
  /// <returns>The found <see cref="SelectString" /> or <see langword="null" />.</returns>
  public SelectString? FindAndReturnCutSceneSelectStringMessage(
      SelectString selectString)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            selectString.TranslationEngine,
            out var scope))
    {
      return null;
    }

    var found = this.dialoguePersistenceWriter?.TryFindCached(
        selectString,
        scope);
    FoundSelectStringMessage = found;
    return found;
  }

  /// <summary>Asynchronously finds and returns a SelectString row.</summary>
  /// <param name="selectString">The requested SelectString identity.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>A matching row, or <see langword="null" />.</returns>
  public async Task<SelectString?> FindAndReturnCutSceneSelectStringMessageAsync(
      SelectString selectString,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            selectString.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    var found = await this.dialoguePersistenceWriter.FindAsync(
        selectString,
        scope,
        cancellationToken).ConfigureAwait(false);
    FoundSelectStringMessage = found;
    return found;
  }

  /// <summary>
  ///     Finds and returns a generic selection-dialog payload from the
  ///     dedicated selection-dialog table.
  /// </summary>
  /// <param name="selectionDialogText">
  ///     The formatted selection-dialog payload to find.
  /// </param>
  /// <returns>
  ///     The found <see cref="SelectionDialogText" />, or
  ///     <see langword="null" />.
  /// </returns>
  public SelectionDialogText? FindSelectionDialogText(
      SelectionDialogText selectionDialogText)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            selectionDialogText.TranslationEngine,
            out var scope) ||
        string.IsNullOrWhiteSpace(selectionDialogText.AddonName) ||
        string.IsNullOrWhiteSpace(selectionDialogText.OriginalTextsAsText))
    {
      FoundSelectionDialogText = null;
      return null;
    }

    FoundSelectionDialogText = this.dialoguePersistenceWriter?.TryFindCached(
        selectionDialogText,
        scope);
    return FoundSelectionDialogText;
  }

  /// <summary>Asynchronously finds one generic selection-dialog row.</summary>
  /// <param name="selectionDialogText">The requested selection-dialog identity.</param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>A matching row, or <see langword="null" />.</returns>
  public async Task<SelectionDialogText?> FindSelectionDialogTextAsync(
      SelectionDialogText selectionDialogText,
      CancellationToken cancellationToken)
  {
    if (!TranslationReuseScope.TryCreate(
            this.configuration,
            selectionDialogText.TranslationEngine,
            out var scope) ||
        this.dialoguePersistenceWriter == null)
    {
      return null;
    }

    FoundSelectionDialogText = await this.dialoguePersistenceWriter.FindAsync(
        selectionDialogText,
        scope,
        cancellationToken).ConfigureAwait(false);
    return FoundSelectionDialogText;
  }

  /// <summary>
  ///     Finds a dedicated ContextMenu payload scoped by addon, source hash,
  ///     game version, target language, and translation engine.
  /// </summary>
  /// <param name="contextMenuText">The ContextMenu payload to find.</param>
  /// <returns>
  ///     The matching <see cref="ContextMenuText" />, or
  ///     <see langword="null" />.
  /// </returns>
  public ContextMenuText? FindContextMenuText(ContextMenuText contextMenuText)
  {
    try
    {
      if (string.IsNullOrWhiteSpace(contextMenuText.AddonName) ||
          string.IsNullOrWhiteSpace(contextMenuText.OriginalTextsAsText) ||
          string.IsNullOrWhiteSpace(contextMenuText.GameVersion) ||
          string.IsNullOrWhiteSpace(contextMenuText.SourceContentHash))
      {
        return null;
      }

      var scope = new TranslationReuseScope(
          contextMenuText.OriginalLang!,
          contextMenuText.TranslationLang!,
          contextMenuText.TranslationEngine,
          this.configuration.TranslateAlreadyTranslatedTexts);
      return ContextMenuTextCacheManager.TryFindMatch(contextMenuText, scope);
    }
    catch (Exception e)
    {
      PluginRuntimeLog.Debug($"FindContextMenuText exception {e}");
      return null;
    }
  }

  /// <summary>
  /// Inserts a TalkMessage record into the database.
  /// </summary>
  /// <param name="talkMessage">Formatted TalkMessage to be inserted into the database</param>
  /// <returns></returns>
  public static async Task<string> InsertTalkData(
      TalkMessage talkMessage,
      CancellationToken cancellationToken = default)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(talkMessage.TranslatedTalkMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            talkMessage.OriginalTalkMessage,
            talkMessage.TranslatedTalkMessage,
            talkMessage.OriginalTalkMessageLang,
            talkMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            talkMessage.OriginalTalkMessageLang,
            talkMessage.TranslationLang,
            talkMessage.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        talkMessage,
        scope,
        upsert: false,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(talkMessage, result);
    return FormatDialoguePersistenceResult(result, "TalkMessages");
  }

  /// <summary>
  ///     Inserts or refreshes a TalkMessage record for the same source line and
  ///     engine, preserving other historical rows while making the refreshed row
  ///     the most recent candidate for future lookups.
  /// </summary>
  /// <param name="talkMessage">Formatted TalkMessage to be inserted or updated in the database.</param>
  /// <param name="cancellationToken">The owning dialogue scope's cancellation token.</param>
  /// <returns>A status string describing the persistence outcome.</returns>
  public static async Task<string> UpsertTalkDataAsync(
      TalkMessage talkMessage,
      CancellationToken cancellationToken = default)
  {
    return (await UpsertVisibleDialogueAsync(talkMessage, cancellationToken).ConfigureAwait(false)).Message;
  }

  /// <summary>Returns the coordinator outcome together with the legacy Talk status text.</summary>
  internal static async Task<(bool Saved, string Message)> UpsertVisibleDialogueAsync(
      TalkMessage talkMessage,
      CancellationToken cancellationToken)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(talkMessage.TranslatedTalkMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            talkMessage.OriginalTalkMessage,
            talkMessage.TranslatedTalkMessage,
            talkMessage.OriginalTalkMessageLang,
            talkMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            talkMessage.OriginalTalkMessageLang,
            talkMessage.TranslationLang,
            talkMessage.TranslationEngine,
            out var scope))
    {
      return (false, "No data to save.");
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        talkMessage,
        scope,
        upsert: true,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(talkMessage, result);
    return (WasDialogueSaved(result), FormatDialoguePersistenceResult(result, "TalkMessages"));
  }

  /// <summary>
  ///     Inserts or refreshes a BattleTalkMessage record for the same source
  ///     line and engine, preserving other historical rows while making the
  ///     refreshed row the most recent candidate for future lookups.
  /// </summary>
  /// <param name="battleTalkMessage">Formatted BattleTalkMessage to be inserted or updated in the database.</param>
  /// <param name="cancellationToken">The owning dialogue scope's cancellation token.</param>
  /// <returns>A status string describing the persistence outcome.</returns>
  public static async Task<string> UpsertBattleTalkDataAsync(
      BattleTalkMessage battleTalkMessage,
      CancellationToken cancellationToken = default)
  {
    return (await UpsertVisibleDialogueAsync(battleTalkMessage, cancellationToken).ConfigureAwait(false)).Message;
  }

  /// <summary>Returns the coordinator outcome together with the legacy BattleTalk status text.</summary>
  internal static async Task<(bool Saved, string Message)> UpsertVisibleDialogueAsync(
      BattleTalkMessage battleTalkMessage,
      CancellationToken cancellationToken)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(battleTalkMessage.TranslatedBattleTalkMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            battleTalkMessage.OriginalBattleTalkMessage,
            battleTalkMessage.TranslatedBattleTalkMessage,
            battleTalkMessage.OriginalBattleTalkMessageLang,
            battleTalkMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            battleTalkMessage.OriginalBattleTalkMessageLang,
            battleTalkMessage.TranslationLang,
            battleTalkMessage.TranslationEngine,
            out var scope))
    {
      return (false, "No data to save.");
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        battleTalkMessage,
        scope,
        upsert: true,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(battleTalkMessage, result);
    return (WasDialogueSaved(result), FormatDialoguePersistenceResult(result, "BattleTalkMessages"));
  }

  /// <summary>
  ///     Orders TalkMessage lookup candidates so the most recently refreshed row
  ///     wins when multiple historical rows exist for the same source line.
  /// </summary>
  /// <param name="query">The TalkMessage query to order.</param>
  /// <returns>The ordered TalkMessage query.</returns>
  public static IQueryable<TalkMessage> OrderTalkMessageLookupQuery(
      IQueryable<TalkMessage> query)
  {
    return query.OrderByDescending(t =>
            t.UpdatedDate ?? t.CreatedDate ?? DateTime.MinValue)
        .ThenByDescending(t => t.Id);
  }

  /// <summary>
  ///     Orders BattleTalkMessage lookup candidates so the most recently
  ///     refreshed row wins when multiple historical rows exist for the same
  ///     source line.
  /// </summary>
  /// <param name="query">The BattleTalkMessage query to order.</param>
  /// <returns>The ordered BattleTalkMessage query.</returns>
  public static IQueryable<BattleTalkMessage> OrderBattleTalkMessageLookupQuery(
      IQueryable<BattleTalkMessage> query)
  {
    return query.OrderByDescending(t =>
            t.UpdatedDate ?? t.CreatedDate ?? DateTime.MinValue)
        .ThenByDescending(t => t.Id);
  }

  /// <summary>
  /// Inserts a TalkSubtitleMessage record into the database.
  /// </summary>
  /// <param name="talkSubtitleMessage">Formatted TalkSubtitleMessage to be inserted into the database</param>
  /// <returns></returns>
  /// <summary>
  /// Inserts a BattleTalkMessage record asynchronously and observes operation
  /// cancellation before the database commit.
  /// </summary>
  /// <param name="battleTalkMessage">Formatted BattleTalkMessage to insert.</param>
  /// <param name="cancellationToken">The owning operation cancellation token.</param>
  /// <returns>A status string describing the persistence outcome.</returns>
  public static async Task<string> InsertBattleTalkDataAsync(
      BattleTalkMessage battleTalkMessage,
      CancellationToken cancellationToken)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(battleTalkMessage.TranslatedBattleTalkMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            battleTalkMessage.OriginalBattleTalkMessage,
            battleTalkMessage.TranslatedBattleTalkMessage,
            battleTalkMessage.OriginalBattleTalkMessageLang,
            battleTalkMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            battleTalkMessage.OriginalBattleTalkMessageLang,
            battleTalkMessage.TranslationLang,
            battleTalkMessage.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        battleTalkMessage,
        scope,
        upsert: false,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(battleTalkMessage, result);
    return FormatDialoguePersistenceResult(result, "BattleTalkMessages");
  }

  /// <summary>
  /// Inserts a TalkSubtitleMessage record asynchronously and observes operation
  /// cancellation before the database commit.
  /// </summary>
  /// <param name="talkSubtitleMessage">Formatted TalkSubtitleMessage to insert.</param>
  /// <param name="cancellationToken">The owning operation cancellation token.</param>
  /// <returns>A status string describing the persistence outcome.</returns>
  public static async Task<string> InsertTalkSubtitleDataAsync(
      TalkSubtitleMessage talkSubtitleMessage,
      CancellationToken cancellationToken)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(talkSubtitleMessage.TranslatedTalkSubtitleMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            talkSubtitleMessage.OriginalTalkSubtitleMessage,
            talkSubtitleMessage.TranslatedTalkSubtitleMessage,
            talkSubtitleMessage.OriginalTalkSubtitleMessageLang,
            talkSubtitleMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            talkSubtitleMessage.OriginalTalkSubtitleMessageLang,
            talkSubtitleMessage.TranslationLang,
            talkSubtitleMessage.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        talkSubtitleMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(talkSubtitleMessage, result);
    return FormatDialoguePersistenceResult(result, "TalkSubtitleMessages");
  }

  /// <summary>
  /// Inserts a MiniTalkMessage record into the database.
  /// </summary>
  /// <param name="miniTalkMessage">Formatted MiniTalkMessage to be inserted into the database</param>
  /// <returns></returns>
  public static async Task<string> InsertMiniTalkData(
      MiniTalkMessage miniTalkMessage,
      CancellationToken cancellationToken = default)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(miniTalkMessage.TranslatedMiniTalkMessage) ||
        !TranslationPersistenceGuard.IsUsableDialogueTranslation(
            miniTalkMessage.OriginalMiniTalkMessage,
            miniTalkMessage.TranslatedMiniTalkMessage,
            miniTalkMessage.OriginalMiniTalkMessageLang,
            miniTalkMessage.TranslationLang) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            miniTalkMessage.OriginalMiniTalkMessageLang,
            miniTalkMessage.TranslationLang,
            miniTalkMessage.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        miniTalkMessage,
        scope,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(miniTalkMessage, result);
    return FormatDialoguePersistenceResult(result, "MiniTalkMessages");
  }

  /// <summary>
  /// Inserts a SelectString record into the database.
  /// </summary>
  /// <param name="selectString">Formatted SelectString to be inserted into the database.</param>
  /// <returns></returns>
  public static async Task<string> InsertCutSceneSelectStringData(
      SelectString selectString,
      CancellationToken cancellationToken = default)
  {
    var instance = activeInstance;
    if (instance?.dialoguePersistenceWriter == null ||
        (!ShouldSaveToDB(selectString.TranslatedSelectString) &&
         !ShouldSaveToDB(selectString.TranslatedOptionsAsText)) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            instance.configuration,
            selectString.OriginalSelectStringLang,
            selectString.TranslationLang,
            selectString.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    var result = await instance.dialoguePersistenceWriter.PersistAsync(
        selectString,
        scope,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(selectString, result);
    return FormatDialoguePersistenceResult(result, "SelectStrings");
  }

  /// <summary>
  ///     Inserts or refreshes one generic selection-dialog row in the
  ///     dedicated selection-dialog table.
  /// </summary>
  /// <param name="selectionDialogText">
  ///     The generic selection-dialog row to save.
  /// </param>
  /// <param name="cancellationToken">The operation cancellation token.</param>
  /// <returns>A status message describing the persistence result.</returns>
  public async Task<string> InsertSelectionDialogTextData(
      SelectionDialogText selectionDialogText,
      CancellationToken cancellationToken)
  {
    if (this.dialoguePersistenceWriter == null ||
        !ShouldSaveToDB(selectionDialogText.TranslatedTextsAsText) ||
        !TranslationReuseScope.TryCreateForPersistedRow(
            this.configuration,
            selectionDialogText.OriginalLang,
            selectionDialogText.TranslationLang,
            selectionDialogText.TranslationEngine,
            out var scope))
    {
      return "No data to save.";
    }

    selectionDialogText.GameVersion ??= GetGameVersion();
    var result = await this.dialoguePersistenceWriter.PersistAsync(
        selectionDialogText,
        scope,
        cancellationToken).ConfigureAwait(false);
    PublishDialogueClipboardAfterCommit(selectionDialogText, result);
    return FormatDialoguePersistenceResult(result, "SelectionDialogTexts");
  }

  /// <summary>
  ///     Inserts or updates a dedicated ContextMenu payload without sharing
  ///     selection-dialog or game-window persistence.
  /// </summary>
  /// <param name="contextMenuText">The ContextMenu payload to persist.</param>
  /// <returns>A status message describing the persistence result.</returns>
  public async Task<string> InsertContextMenuTextData(
      ContextMenuText contextMenuText)
  {
    if (this.uiSurfacePersistenceWriter == null ||
        !ShouldSaveToDB(contextMenuText.TranslatedTextsAsText))
    {
      return "No data to save.";
    }

    contextMenuText.GameVersion ??= GetGameVersion();
    var result = await this.uiSurfacePersistenceWriter
        .PersistContextMenuAsync(contextMenuText)
        .ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "ContextMenuTexts");
  }

  /// <summary>
  ///  Inserts a ToastMessage record into the database.
  /// </summary>
  /// <param name="toastMessage">Formatted ToastMessage to be inserted into the database</param>
  /// <returns></returns>
  public async Task<string> InsertErrorToastMessageData(
      ToastMessage toastMessage,
      CancellationToken cancellationToken = default)
  {
    if (this.uiSurfacePersistenceWriter == null ||
        !ShouldSaveToDB(toastMessage.TranslatedToastMessage))
    {
      return "No data to save.";
    }

    var result = await this.uiSurfacePersistenceWriter.PersistToastAsync(
        toastMessage,
        cancellationToken).ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "ToastMessages");
  }

  /// <summary>
  ///  Inserts a ToastMessage record into the database.
  /// </summary>
  /// <param name="toastMessage">Formatted ToastMessage to be inserted into the database</param>
  /// <returns></returns>
  public async Task<string> InsertOtherToastMessageData(
      ToastMessage toastMessage,
      CancellationToken cancellationToken = default)
  {
    if (this.uiSurfacePersistenceWriter == null ||
        !ShouldSaveToDB(toastMessage.TranslatedToastMessage))
    {
      return "No data to save.";
    }

    var result = await this.uiSurfacePersistenceWriter.PersistToastAsync(
        toastMessage,
        cancellationToken).ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "ToastMessages");
  }

  /// <summary>
  ///     Inserts a world-object nameplate translation record into the database
  ///     and updates the in-memory nameplate cache.
  /// </summary>
  /// <param name="namePlateMessage">Formatted nameplate row to persist.</param>
  /// <returns>The persistence result message.</returns>
  public async Task<string> InsertNamePlateMessageData(
      NamePlateMessage namePlateMessage,
      CancellationToken cancellationToken = default)
  {
    if (this.uiSurfacePersistenceWriter == null ||
        !ShouldSaveToDB(namePlateMessage.TranslatedNamePlateText))
    {
      return "No data to save.";
    }

    var result = await this.uiSurfacePersistenceWriter.PersistNamePlateAsync(
        namePlateMessage,
        cancellationToken).ConfigureAwait(false);
    return FormatUiSurfacePersistenceResult(result, "NamePlateMessages");
  }

  /// <summary>
  ///     Selects the preferred persisted quest plate for runtime reads,
  ///     favoring canonical rows with a matching hash and the most complete
  ///     translated payload when duplicates exist.
  /// </summary>
  /// <param name="candidateQuestPlates">The candidate persisted quest plates.</param>
  /// <param name="requestedQuestPlate">The requested quest plate.</param>
  /// <param name="scope">The resolved translation reuse scope.</param>
  /// <returns>The preferred persisted quest plate, or <see langword="null" />.</returns>
  internal static QuestPlate? SelectPreferredQuestPlate(
      IEnumerable<QuestPlate> candidateQuestPlates,
      QuestPlate requestedQuestPlate,
      TranslationReuseScope scope)
  {
    QuestPlate? preferredQuestPlate = null;
    var preferredIdentityScore = int.MinValue;
    var preferredCompletenessScore = int.MinValue;
    var preferredUpdatedDate = DateTime.MinValue;
    var preferredId = int.MinValue;

    foreach (var candidateQuestPlate in candidateQuestPlates)
    {
      if (!scope.Matches(
              candidateQuestPlate.OriginalLang,
              candidateQuestPlate.TranslationLang,
              candidateQuestPlate.TranslationEngine) ||
          !LegacyWriteSourceLanguagesMatch(
              candidateQuestPlate.OriginalLang,
              requestedQuestPlate.OriginalLang) ||
          !IsQuestPlateContentHashCompatible(
              candidateQuestPlate,
              requestedQuestPlate))
      {
        continue;
      }

      candidateQuestPlate.UpdateFieldsFromText();
      RemoveFailedQuestTranslations(candidateQuestPlate);

      var identityScore = ComputeQuestPlateIdentityScore(
          candidateQuestPlate,
          requestedQuestPlate);
      var completenessScore = ComputeQuestPlateCompletenessScore(
          candidateQuestPlate);
      var updatedDate = candidateQuestPlate.UpdatedDate ??
                        candidateQuestPlate.CreatedDate ??
                        DateTime.MinValue;

      if (preferredQuestPlate != null &&
          identityScore < preferredIdentityScore)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore < preferredCompletenessScore)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate < preferredUpdatedDate)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate == preferredUpdatedDate &&
          candidateQuestPlate.Id <= preferredId)
      {
        continue;
      }

      preferredQuestPlate = candidateQuestPlate;
      preferredIdentityScore = identityScore;
      preferredCompletenessScore = completenessScore;
      preferredUpdatedDate = updatedDate;
      preferredId = candidateQuestPlate.Id;
    }

    return preferredQuestPlate;
  }

  /// <summary>
  ///     Selects the preferred persisted quest plate for save/merge
  ///     operations, favoring canonical rows and the most complete payload when
  ///     duplicate candidates exist.
  /// </summary>
  /// <param name="candidateQuestPlates">The candidate persisted quest plates.</param>
  /// <param name="requestedQuestPlate">The incoming quest plate.</param>
  /// <returns>The preferred persisted quest plate, or <see langword="null" />.</returns>
  internal static QuestPlate? SelectPreferredQuestPlateForSave(
      IEnumerable<QuestPlate> candidateQuestPlates,
      QuestPlate requestedQuestPlate)
  {
    QuestPlate? preferredQuestPlate = null;
    var preferredIdentityScore = int.MinValue;
    var preferredCompletenessScore = int.MinValue;
    var preferredUpdatedDate = DateTime.MinValue;
    var preferredId = int.MinValue;

    foreach (var candidateQuestPlate in candidateQuestPlates)
    {
      if (!RuntimeLanguageHelper.LanguagesMatch(
              candidateQuestPlate.TranslationLang,
              requestedQuestPlate.TranslationLang) ||
          !LegacyWriteSourceLanguagesMatch(
              candidateQuestPlate.OriginalLang,
              requestedQuestPlate.OriginalLang))
      {
        continue;
      }

      candidateQuestPlate.UpdateFieldsFromText();

      var identityScore = ComputeQuestPlateIdentityScore(
          candidateQuestPlate,
          requestedQuestPlate);
      var completenessScore = ComputeQuestPlateCompletenessScore(
          candidateQuestPlate);
      var updatedDate = candidateQuestPlate.UpdatedDate ??
                        candidateQuestPlate.CreatedDate ??
                        DateTime.MinValue;

      if (preferredQuestPlate != null &&
          identityScore < preferredIdentityScore)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore < preferredCompletenessScore)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate < preferredUpdatedDate)
      {
        continue;
      }

      if (preferredQuestPlate != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate == preferredUpdatedDate &&
          candidateQuestPlate.Id <= preferredId)
      {
        continue;
      }

      preferredQuestPlate = candidateQuestPlate;
      preferredIdentityScore = identityScore;
      preferredCompletenessScore = completenessScore;
      preferredUpdatedDate = updatedDate;
      preferredId = candidateQuestPlate.Id;
    }

    return preferredQuestPlate;
  }

  /// <summary>
  ///     Gets the identity score for one candidate quest plate relative to the
  ///     requested quest plate.
  /// </summary>
  /// <param name="candidateQuestPlate">The candidate persisted quest plate.</param>
  /// <param name="requestedQuestPlate">The requested quest plate.</param>
  /// <returns>The identity score. Higher values are preferred.</returns>
  private static int ComputeQuestPlateIdentityScore(
      QuestPlate candidateQuestPlate,
      QuestPlate requestedQuestPlate)
  {
    var identityScore = 0;

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.QuestId) &&
        string.Equals(
            candidateQuestPlate.QuestId,
            requestedQuestPlate.QuestId,
            StringComparison.Ordinal))
    {
      identityScore += 256;
    }

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.SourceContentHash) &&
        string.Equals(
            candidateQuestPlate.SourceContentHash,
            requestedQuestPlate.SourceContentHash,
            StringComparison.Ordinal))
    {
      identityScore += 128;
    }

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.QuestTextSheetName) &&
        string.Equals(
            candidateQuestPlate.QuestTextSheetName,
            requestedQuestPlate.QuestTextSheetName,
            StringComparison.Ordinal))
    {
      identityScore += 64;
    }

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.GameVersion) &&
        string.Equals(
            candidateQuestPlate.GameVersion,
            requestedQuestPlate.GameVersion,
            StringComparison.Ordinal))
    {
      identityScore += 32;
    }

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.OriginalQuestMessage) &&
        string.Equals(
            candidateQuestPlate.OriginalQuestMessage,
            requestedQuestPlate.OriginalQuestMessage,
            StringComparison.Ordinal))
    {
      identityScore += 16;
    }

    if (!string.IsNullOrWhiteSpace(requestedQuestPlate.QuestName) &&
        string.Equals(
            candidateQuestPlate.QuestName,
            requestedQuestPlate.QuestName,
            StringComparison.Ordinal))
    {
      identityScore += 8;
    }

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.QuestId))
    {
      identityScore += 4;
    }

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.SourceContentHash))
    {
      identityScore += 2;
    }

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.QuestTextSheetName))
    {
      identityScore += 1;
    }

    return identityScore;
  }

  /// <summary>
  ///     Gets the completeness score for one candidate quest plate.
  /// </summary>
  /// <param name="candidateQuestPlate">The candidate persisted quest plate.</param>
  /// <returns>The completeness score. Higher values are preferred.</returns>
  private static int ComputeQuestPlateCompletenessScore(
      QuestPlate candidateQuestPlate)
  {
    var completenessScore = 0;

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.TranslatedQuestName))
    {
      completenessScore += 64;
    }

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.TranslatedQuestMessage))
    {
      completenessScore += 64;
    }

    completenessScore += Math.Min(
        candidateQuestPlate.TranslatedObjectiveRowsByKey.Count,
        32) * 4;
    completenessScore += Math.Min(
        candidateQuestPlate.TranslatedSummaryRowsByKey.Count,
        32) * 4;
    completenessScore += Math.Min(
        candidateQuestPlate.TranslatedSystemRowsByKey.Count,
        32) * 4;
    completenessScore += Math.Min(
        candidateQuestPlate.CanonicalRows.Count,
        32) * 2;

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.QuestTextSheetName))
    {
      completenessScore += 8;
    }

    if (!string.IsNullOrWhiteSpace(candidateQuestPlate.SourceContentHash))
    {
      completenessScore += 8;
    }

    return completenessScore;
  }

  /// <summary>
  ///     Selects the preferred dedicated quest-popup row for runtime reads.
  /// </summary>
  /// <param name="candidateQuestPopupTexts">The candidate popup rows.</param>
  /// <param name="requestedQuestPopupText">The requested popup row.</param>
  /// <param name="scope">The resolved translation reuse scope.</param>
  /// <returns>The preferred popup row, or <see langword="null" />.</returns>
  private static QuestPopupText? SelectPreferredQuestPopupText(
      IEnumerable<QuestPopupText> candidateQuestPopupTexts,
      QuestPopupText requestedQuestPopupText,
      TranslationReuseScope scope)
  {
    QuestPopupText? preferredQuestPopupText = null;
    var preferredIdentityScore = int.MinValue;
    var preferredCompletenessScore = int.MinValue;
    var preferredUpdatedDate = DateTime.MinValue;
    var preferredId = int.MinValue;

    foreach (var candidateQuestPopupText in candidateQuestPopupTexts)
    {
      if (!scope.Matches(
              candidateQuestPopupText.OriginalLang,
              candidateQuestPopupText.TranslationLang,
              candidateQuestPopupText.TranslationEngine) ||
          !LegacyWriteSourceLanguagesMatch(
              candidateQuestPopupText.OriginalLang,
              requestedQuestPopupText.OriginalLang))
      {
        continue;
      }

      candidateQuestPopupText.TranslatedTitle = UsableQuestField(candidateQuestPopupText.TranslatedTitle);
      candidateQuestPopupText.TranslatedBody = UsableQuestField(candidateQuestPopupText.TranslatedBody);
      var identityScore = 0;
      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.QuestId) &&
          string.Equals(
              candidateQuestPopupText.QuestId,
              requestedQuestPopupText.QuestId,
              StringComparison.Ordinal))
      {
        identityScore += 16;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.SourceContentHash) &&
          string.Equals(
              candidateQuestPopupText.SourceContentHash,
              requestedQuestPopupText.SourceContentHash,
              StringComparison.Ordinal))
      {
        identityScore += 8;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.OriginalBody) &&
          string.Equals(
              candidateQuestPopupText.OriginalBody,
              requestedQuestPopupText.OriginalBody,
              StringComparison.Ordinal))
      {
        identityScore += 4;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.OriginalTitle) &&
          string.Equals(
              candidateQuestPopupText.OriginalTitle,
              requestedQuestPopupText.OriginalTitle,
              StringComparison.Ordinal))
      {
        identityScore += 2;
      }

      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.QuestId))
      {
        identityScore += 1;
      }

      var completenessScore = 0;
      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.TranslatedTitle))
      {
        completenessScore += 8;
      }

      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.TranslatedBody))
      {
        completenessScore += 8;
      }

      var updatedDate = candidateQuestPopupText.UpdatedDate ??
                        candidateQuestPopupText.CreatedDate ??
                        DateTime.MinValue;

      if (preferredQuestPopupText != null &&
          identityScore < preferredIdentityScore)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore < preferredCompletenessScore)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate < preferredUpdatedDate)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate == preferredUpdatedDate &&
          candidateQuestPopupText.Id <= preferredId)
      {
        continue;
      }

      preferredQuestPopupText = candidateQuestPopupText;
      preferredIdentityScore = identityScore;
      preferredCompletenessScore = completenessScore;
      preferredUpdatedDate = updatedDate;
      preferredId = candidateQuestPopupText.Id;
    }

    return preferredQuestPopupText;
  }

  /// <summary>
  ///     Gets whether one persisted quest plate is compatible with the
  ///     requested quest plate's content hash semantics.
  /// </summary>
  /// <param name="candidateQuestPlate">The candidate persisted quest plate.</param>
  /// <param name="requestedQuestPlate">The requested quest plate.</param>
  /// <returns>
  ///     <see langword="true" /> when the candidate may be reused; otherwise,
  ///     <see langword="false" />.
  /// </returns>
  private static bool IsQuestPlateContentHashCompatible(
      QuestPlate candidateQuestPlate,
      QuestPlate requestedQuestPlate)
  {
    if (string.IsNullOrWhiteSpace(requestedQuestPlate.SourceContentHash))
    {
      return true;
    }

    return string.Equals(
        candidateQuestPlate.SourceContentHash,
        requestedQuestPlate.SourceContentHash,
        StringComparison.Ordinal);
  }

  /// <summary>
  ///     Selects the preferred popup row for save/merge operations.
  /// </summary>
  /// <param name="candidateQuestPopupTexts">The candidate popup rows.</param>
  /// <param name="requestedQuestPopupText">The incoming popup row.</param>
  /// <returns>The preferred popup row, or <see langword="null" />.</returns>
  private static QuestPopupText? SelectPreferredQuestPopupTextForSave(
      IEnumerable<QuestPopupText> candidateQuestPopupTexts,
      QuestPopupText requestedQuestPopupText)
  {
    QuestPopupText? preferredQuestPopupText = null;
    var preferredIdentityScore = int.MinValue;
    var preferredCompletenessScore = int.MinValue;
    var preferredUpdatedDate = DateTime.MinValue;
    var preferredId = int.MinValue;

    foreach (var candidateQuestPopupText in candidateQuestPopupTexts)
    {
      if (!RuntimeLanguageHelper.LanguagesMatch(
              candidateQuestPopupText.TranslationLang,
              requestedQuestPopupText.TranslationLang) ||
          !LegacyWriteSourceLanguagesMatch(
              candidateQuestPopupText.OriginalLang,
              requestedQuestPopupText.OriginalLang))
      {
        continue;
      }

      var identityScore = 0;
      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.QuestId) &&
          string.Equals(
              candidateQuestPopupText.QuestId,
              requestedQuestPopupText.QuestId,
              StringComparison.Ordinal))
      {
        identityScore += 16;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.SourceContentHash) &&
          string.Equals(
              candidateQuestPopupText.SourceContentHash,
              requestedQuestPopupText.SourceContentHash,
              StringComparison.Ordinal))
      {
        identityScore += 8;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.OriginalBody) &&
          string.Equals(
              candidateQuestPopupText.OriginalBody,
              requestedQuestPopupText.OriginalBody,
              StringComparison.Ordinal))
      {
        identityScore += 4;
      }

      if (!string.IsNullOrWhiteSpace(requestedQuestPopupText.OriginalTitle) &&
          string.Equals(
              candidateQuestPopupText.OriginalTitle,
              requestedQuestPopupText.OriginalTitle,
              StringComparison.Ordinal))
      {
        identityScore += 2;
      }

      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.QuestId))
      {
        identityScore += 1;
      }

      var completenessScore = 0;
      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.TranslatedTitle))
      {
        completenessScore += 8;
      }

      if (!string.IsNullOrWhiteSpace(candidateQuestPopupText.TranslatedBody))
      {
        completenessScore += 8;
      }

      var updatedDate = candidateQuestPopupText.UpdatedDate ??
                        candidateQuestPopupText.CreatedDate ??
                        DateTime.MinValue;

      if (preferredQuestPopupText != null &&
          identityScore < preferredIdentityScore)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore < preferredCompletenessScore)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate < preferredUpdatedDate)
      {
        continue;
      }

      if (preferredQuestPopupText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate == preferredUpdatedDate &&
          candidateQuestPopupText.Id <= preferredId)
      {
        continue;
      }

      preferredQuestPopupText = candidateQuestPopupText;
      preferredIdentityScore = identityScore;
      preferredCompletenessScore = completenessScore;
      preferredUpdatedDate = updatedDate;
      preferredId = candidateQuestPopupText.Id;
    }

    return preferredQuestPopupText;
  }

  /// <summary>
  ///     Selects the preferred generic selection-dialog lookup candidate.
  /// </summary>
  /// <param name="candidateSelectionDialogTexts">
  ///     The candidate selection-dialog rows.
  /// </param>
  /// <param name="requestedSelectionDialogText">
  ///     The requested selection-dialog row.
  /// </param>
  /// <returns>The preferred row, or <see langword="null" />.</returns>
  private static SelectionDialogText? SelectPreferredSelectionDialogText(
      IEnumerable<SelectionDialogText> candidateSelectionDialogTexts,
      SelectionDialogText requestedSelectionDialogText)
  {
    SelectionDialogText? preferredSelectionDialogText = null;
    var preferredIdentityScore = int.MinValue;
    var preferredCompletenessScore = int.MinValue;
    var preferredUpdatedDate = DateTime.MinValue;
    var preferredId = int.MinValue;

    foreach (var candidateSelectionDialogText in candidateSelectionDialogTexts)
    {
      if (!RuntimeLanguageHelper.LanguagesMatch(
              candidateSelectionDialogText.TranslationLang,
              requestedSelectionDialogText.TranslationLang) ||
          !LegacyWriteSourceLanguagesMatch(
              candidateSelectionDialogText.OriginalLang,
              requestedSelectionDialogText.OriginalLang))
      {
        continue;
      }

      var identityScore = 0;
      if (!string.IsNullOrWhiteSpace(requestedSelectionDialogText.SourceContentHash) &&
          string.Equals(
              candidateSelectionDialogText.SourceContentHash,
              requestedSelectionDialogText.SourceContentHash,
              StringComparison.Ordinal))
      {
        identityScore += 8;
      }

      if (!string.IsNullOrWhiteSpace(requestedSelectionDialogText.GameVersion) &&
          string.Equals(
              candidateSelectionDialogText.GameVersion,
              requestedSelectionDialogText.GameVersion,
              StringComparison.Ordinal))
      {
        identityScore += 4;
      }

      var completenessScore = 0;
      if (ShouldSaveToDB(candidateSelectionDialogText.TranslatedTextsAsText))
      {
        completenessScore += 4;
      }

      var updatedDate = candidateSelectionDialogText.UpdatedDate ??
                        candidateSelectionDialogText.CreatedDate ??
                        DateTime.MinValue;
      if (preferredSelectionDialogText != null &&
          identityScore < preferredIdentityScore)
      {
        continue;
      }

      if (preferredSelectionDialogText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore < preferredCompletenessScore)
      {
        continue;
      }

      if (preferredSelectionDialogText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate < preferredUpdatedDate)
      {
        continue;
      }

      if (preferredSelectionDialogText != null &&
          identityScore == preferredIdentityScore &&
          completenessScore == preferredCompletenessScore &&
          updatedDate == preferredUpdatedDate &&
          candidateSelectionDialogText.Id <= preferredId)
      {
        continue;
      }

      preferredSelectionDialogText = candidateSelectionDialogText;
      preferredIdentityScore = identityScore;
      preferredCompletenessScore = completenessScore;
      preferredUpdatedDate = updatedDate;
      preferredId = candidateSelectionDialogText.Id;
    }

    return preferredSelectionDialogText;
  }

  /// <summary>
  ///     Compares write-side source identities while recognizing only the four
  ///     historical display names persisted by supported game languages.
  /// </summary>
  /// <param name="left">The persisted source identity.</param>
  /// <param name="right">The incoming source identity.</param>
  /// <returns>True when both values identify the same write-side source.</returns>
  internal static bool LegacyWriteSourceLanguagesMatch(
      string? left,
      string? right)
  {
    var normalizedLeft = NormalizeLegacyWriteSourceLanguage(left);
    var normalizedRight = NormalizeLegacyWriteSourceLanguage(right);

    return !string.IsNullOrWhiteSpace(normalizedLeft) &&
           string.Equals(
               normalizedLeft,
               normalizedRight,
               StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>
  ///     Normalizes only approved legacy display names for write identity.
  /// </summary>
  /// <param name="language">The source identity to normalize.</param>
  /// <returns>The approved canonical identity or the trimmed input.</returns>
  private static string NormalizeLegacyWriteSourceLanguage(string? language)
  {
    if (string.IsNullOrWhiteSpace(language))
    {
      return string.Empty;
    }

    var trimmed = language.Trim();
    return trimmed.ToLowerInvariant() switch
    {
      "english" or "en" => "en",
      "deutsch" or "de" => "de",
      "french" or "fr" => "fr",
      "japanese" or "ja" => "ja",
      _ => trimmed,
    };
  }

  /// <summary>
  ///     Merges quest plate data without overwriting already populated fields.
  /// </summary>
  /// <param name="target">The database record to be enriched.</param>
  /// <param name="source">The newer quest plate values.</param>
  internal static void MergeQuestPlateValues(
        QuestPlate target,
        QuestPlate source)
    {
      if (target == null || source == null)
    {
      return;
    }

    target.QuestId = string.IsNullOrWhiteSpace(source.QuestId)
        ? target.QuestId
        : source.QuestId;
    target.QuestName = string.IsNullOrWhiteSpace(source.QuestName)
        ? target.QuestName
        : source.QuestName;
    target.OriginalQuestMessage =
        string.IsNullOrWhiteSpace(source.OriginalQuestMessage)
            ? target.OriginalQuestMessage
            : source.OriginalQuestMessage;
    target.OriginalLang = string.IsNullOrWhiteSpace(source.OriginalLang)
        ? target.OriginalLang
        : source.OriginalLang;
    target.TranslatedQuestName =
        string.IsNullOrWhiteSpace(source.TranslatedQuestName)
            ? target.TranslatedQuestName
            : source.TranslatedQuestName;
    target.TranslatedQuestMessage =
        string.IsNullOrWhiteSpace(source.TranslatedQuestMessage)
            ? target.TranslatedQuestMessage
            : source.TranslatedQuestMessage;
    target.TranslationLang = string.IsNullOrWhiteSpace(source.TranslationLang)
        ? target.TranslationLang
        : source.TranslationLang;
    target.TranslationEngine = source.TranslationEngine ?? target.TranslationEngine;
    target.GameVersion = string.IsNullOrWhiteSpace(source.GameVersion)
        ? target.GameVersion
        : source.GameVersion;
    target.QuestTextSheetName =
        string.IsNullOrWhiteSpace(source.QuestTextSheetName)
            ? target.QuestTextSheetName
            : source.QuestTextSheetName;
      target.SourceContentHash =
          string.IsNullOrWhiteSpace(source.SourceContentHash)
              ? target.SourceContentHash
              : source.SourceContentHash;
      target.CreatedDate ??= source.CreatedDate;
      target.UpdatedDate = DateTime.Now;

      source.UpdateFieldsFromText();
      target.UpdateFieldsFromText();

      if (source.CanonicalRows.Count != 0)
      {
        target.MergeCanonicalPayloadFrom(source);
      }

      target.TranslatedQuestName =
          string.IsNullOrWhiteSpace(source.TranslatedQuestName)
              ? target.TranslatedQuestName
              : source.TranslatedQuestName;
      target.TranslatedQuestMessage =
          string.IsNullOrWhiteSpace(source.TranslatedQuestMessage)
              ? target.TranslatedQuestMessage
              : source.TranslatedQuestMessage;

      if (source.CanonicalRows.Count == 0)
      {
        // JournalAccept supplies a flat body. Repair its matching SEQ before
        // the canonical projection rebuilds the body from the stored row.
        if (!string.IsNullOrWhiteSpace(source.OriginalQuestMessage) &&
            TranslationResultGuard.IsPersistableTranslation(source.TranslatedQuestMessage))
        {
          var current = target.CanonicalRows.FirstOrDefault(row =>
              row.Section == QuestPlateCanonicalRowSection.Summary && row.IsCurrentSequence);
          if (current != null &&
              string.Equals(current.OriginalText, source.OriginalQuestMessage, StringComparison.Ordinal) &&
              !TranslationResultGuard.IsPersistableTranslation(current.TranslatedText))
          {
            current.TranslatedText = source.TranslatedQuestMessage;
          }
        }

        target.SynchronizeLegacyTextProjections();
      }

      target.PruneTranslatedRowsToCanonicalPayload();
    }

  /// <summary>
  ///     Merges generic selection-dialog values without overwriting populated
  ///     translated fields with empties.
  /// </summary>
  /// <param name="target">The existing selection-dialog row.</param>
  /// <param name="source">The incoming selection-dialog row.</param>
  private static void MergeSelectionDialogTextValues(
      SelectionDialogText target,
      SelectionDialogText source)
  {
    if (target == null || source == null)
    {
      return;
    }

    target.AddonName = string.IsNullOrWhiteSpace(source.AddonName)
        ? target.AddonName
        : source.AddonName;
    target.OriginalTextsAsText =
        string.IsNullOrWhiteSpace(source.OriginalTextsAsText)
            ? target.OriginalTextsAsText
            : source.OriginalTextsAsText;
    target.OriginalLang = string.IsNullOrWhiteSpace(source.OriginalLang)
        ? target.OriginalLang
        : source.OriginalLang;
    target.TranslatedTextsAsText =
        string.IsNullOrWhiteSpace(source.TranslatedTextsAsText)
            ? target.TranslatedTextsAsText
            : source.TranslatedTextsAsText;
    target.TranslationLang = string.IsNullOrWhiteSpace(source.TranslationLang)
        ? target.TranslationLang
        : source.TranslationLang;
    target.TranslationEngine = source.TranslationEngine ??
                               target.TranslationEngine;
    target.GameVersion = string.IsNullOrWhiteSpace(source.GameVersion)
        ? target.GameVersion
        : source.GameVersion;
    target.SourceContentHash = string.IsNullOrWhiteSpace(source.SourceContentHash)
        ? target.SourceContentHash
        : source.SourceContentHash;
    target.CreatedDate ??= source.CreatedDate;
    target.UpdatedDate = DateTime.Now;
  }

  /// <summary>
  ///     Merges popup-table values without overwriting already populated
  ///     translated fields with empties.
  /// </summary>
  /// <param name="target">The existing popup row.</param>
  /// <param name="source">The incoming popup row.</param>
  private static void MergeQuestPopupTextValues(
      QuestPopupText target,
      QuestPopupText source)
  {
    if (target == null || source == null)
    {
      return;
    }

    target.SurfaceName = string.IsNullOrWhiteSpace(source.SurfaceName)
        ? target.SurfaceName
        : source.SurfaceName;
    target.QuestId = string.IsNullOrWhiteSpace(source.QuestId)
        ? target.QuestId
        : source.QuestId;
    target.OriginalTitle = string.IsNullOrWhiteSpace(source.OriginalTitle)
        ? target.OriginalTitle
        : source.OriginalTitle;
    target.OriginalBody = string.IsNullOrWhiteSpace(source.OriginalBody)
        ? target.OriginalBody
        : source.OriginalBody;
    target.OriginalLang = string.IsNullOrWhiteSpace(source.OriginalLang)
        ? target.OriginalLang
        : source.OriginalLang;
    target.TranslatedTitle = string.IsNullOrWhiteSpace(source.TranslatedTitle)
        ? target.TranslatedTitle
        : source.TranslatedTitle;
    target.TranslatedBody = string.IsNullOrWhiteSpace(source.TranslatedBody)
        ? target.TranslatedBody
        : source.TranslatedBody;
    target.TranslationLang = string.IsNullOrWhiteSpace(source.TranslationLang)
        ? target.TranslationLang
        : source.TranslationLang;
    target.TranslationEngine = source.TranslationEngine ??
                               target.TranslationEngine;
    target.GameVersion = string.IsNullOrWhiteSpace(source.GameVersion)
        ? target.GameVersion
        : source.GameVersion;
    target.SourceContentHash = string.IsNullOrWhiteSpace(source.SourceContentHash)
        ? target.SourceContentHash
        : source.SourceContentHash;
    target.CreatedDate ??= source.CreatedDate;
    target.UpdatedDate = DateTime.Now;
  }

  /// <summary>
  /// Inserts or updates a GameWindow record in the database, ensuring uniqueness
  /// per AddonName + Lang + Engine + Version + OriginalWindowStrings.
  /// Updates the in-memory cache accordingly.
  /// </summary>
  /// <param name="gameWindow">The GameWindow entity to insert or update.</param>
  /// <returns>Status message indicating result.</returns>
  public static async Task<string> InsertGameWindowAsync(GameWindow gameWindow)
  {
    return await PersistGameWindowAsync(gameWindow).ConfigureAwait(false)
        ? "Record persisted."
        : "Persistence failed.";
  }

  /// <summary>
  ///     Requests the asynchronous committed toast, nameplate, and context-menu
  ///     startup projection.
  /// </summary>
  /// <returns>A task completed after all UI-surface caches are preloaded.</returns>
  public Task LoadAllErrorToasts()
  {
    return this.uiSurfacePersistenceWriter?.PreloadAsync() ?? Task.CompletedTask;
  }

  /// <summary>
  ///     Requests the asynchronous committed toast, nameplate, and context-menu
  ///     startup projection.
  /// </summary>
  /// <returns>A task completed after all UI-surface caches are preloaded.</returns>
  public Task LoadAllOtherToasts()
  {
    return this.uiSurfacePersistenceWriter?.PreloadAsync() ?? Task.CompletedTask;
  }

  /// <summary>Formats one coordinated UI-surface persistence result.</summary>
  /// <param name="result">The terminal coordinator result.</param>
  /// <param name="tableName">The historical table name.</param>
  /// <returns>A compatibility status message.</returns>
  private static string FormatUiSurfacePersistenceResult(
      PersistenceWriteResult result,
      string tableName)
  {
    return result.Status switch
    {
      PersistenceCompletionStatus.Succeeded =>
          $"Data persisted in {tableName} table.",
      PersistenceCompletionStatus.Unchanged => "Data already in the Db.",
      PersistenceCompletionStatus.Cancelled => "Persistence cancelled.",
      PersistenceCompletionStatus.Rejected => "Persistence rejected.",
      PersistenceCompletionStatus.Failed => $"ErrorSavingData: {result.Error}",
      _ => "Persistence rejected.",
    };
  }

  /// <summary>
  /// Checks if the text should be saved to the database.
  /// </summary>
  /// <param name="text"></param>
  /// <returns></returns>
  public static bool ShouldSaveToDB(string? text)
    {
      return TranslationResultGuard.IsPersistableTranslation(text);
    }

}
