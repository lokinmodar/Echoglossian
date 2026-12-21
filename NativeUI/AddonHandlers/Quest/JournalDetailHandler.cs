// <copyright file="JournalDetailHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Handles the JournalDetail quest addon runtime inside the standalone
///     quest-handler model.
/// </summary>
internal sealed class JournalDetailHandler : QuestAddonHandlerBase
{
  private const string JournalAddonName = "Journal";

  private const string JournalDetailAddonName = "JournalDetail";

  private const string JournalDetailHoverPrefix = "JournalDetail-";

  private const int CheckIntervalMs = 250;
  private const int RetryIntervalMs = 2000;
  private const int HoverRenewalIntervalMs = 10000;

  private readonly JournalDetailNativeBodyFlowHelper bodyFlow = new();
  private readonly Dictionary<nint, JournalDetailField> fields = [];
  private JournalDetailNodes? capturedNodes;
  private JournalDetailNodes? selectedNodes;
  private (ClientLanguage Source, int Target, int Engine, bool MatchEngine)? currentScope;
  private JournalTranslationDisplayMode? lastAppliedDisplayMode;
  private bool lastRemoveDiacritics;
  private bool checkSelection;
  private long nextCheck;
  private long nextRetry;
  private long nextHoverRenewal;
  private string? requestedQuestScope;
  private string? translatedLayoutKey;
  private string? appliedLayoutKey;
  private (Vector2 TopLeft, Vector2 BottomRight, float TitleX, float TitleY)? hoverBounds;

  /// <summary>Initializes a new instance of the <see cref="JournalDetailHandler"/> class.</summary>
  /// <param name="dependencies">Shared quest lookup and presentation services.</param>
  public JournalDetailHandler(QuestAddonHandlerDependencies dependencies)
      : base(dependencies)
  {
    this.RegisterHandler(AddonEvent.PostRequestedUpdate, this.OnJournalDetailEvent);
    this.RegisterHandler(AddonEvent.PostRefresh, this.OnJournalDetailEvent);
    this.RegisterHandler(AddonEvent.PreDraw, this.OnJournalDetailPreDrawEvent);
    this.RegisterHandler(AddonEvent.PreHide, this.OnJournalDetailCleanupEvent);
    this.RegisterHandler(AddonEvent.PreFinalize, this.OnJournalDetailCleanupEvent);
  }

  /// <summary>
  ///     Gets whether JournalDetail should use hover tooltips.
  /// </summary>
  private bool JournalDetailUsesHoverTooltips =>
      QuestAddonModeHelpers.UsesHoverTooltips(
          this.Config.JournalDetailTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether JournalDetail should write translated text into the
  ///     native addon.
  /// </summary>
  private bool JournalDetailWritesNativeTranslation =>
      QuestAddonModeHelpers.WritesNativeTranslation(
          this.Config.JournalDetailTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether JournalDetail hover tooltips should show the original
  ///     text.
  /// </summary>
  private bool JournalDetailHoverShowsOriginal =>
      QuestAddonModeHelpers.ShowsOriginalTooltips(
          this.Config.JournalDetailTranslationDisplayMode,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether JournalDetail may render a hover tooltip for a payload
  ///     whose translated content is ready.
  /// </summary>
  /// <param name="translatedPayloadReady">
  ///     Whether the translated payload required by the current mode is ready.
  /// </param>
  /// <returns><c>true</c> when the hover tooltip may be rendered.</returns>
  private bool CanRenderJournalDetailHoverTooltip(bool translatedPayloadReady) =>
      QuestAddonModeHelpers.CanRenderHoverTooltip(
          this.Config.JournalDetailTranslationDisplayMode,
          translatedPayloadReady,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Gets whether translated JournalDetail text should be normalized before
  ///     being written into the native UI.
  /// </summary>
  private bool JournalDetailShouldRemoveDiacritics =>
      QuestAddonModeHelpers.ShouldRemoveDiacritics(
          this.Config.JournalDetailTranslationDisplayMode,
          this.Config.RemoveDiacriticsWhenUsingReplacementQuest,
          this.Config.OverlayOnlyLanguage);

  /// <summary>
  ///     Resolves the native mutation action allowed for the current
  ///     JournalDetail display mode, payload readiness, and mutation ownership
  ///     state.
  /// </summary>
  /// <param name="writesNativeTranslation">
  ///     Whether the current mode writes translated text into the addon.
  /// </param>
  /// <param name="nativeTranslationReady">
  ///     Whether every visible native text section has a translation.
  /// </param>
  /// <param name="ownsNativeMutation">
  ///     Whether this handler previously wrote the visible native state.
  /// </param>
  /// <returns>The native mutation action allowed for this refresh.</returns>
  internal static JournalDetailNativeMutationAction ResolveNativeMutationAction(
      bool writesNativeTranslation,
      bool nativeTranslationReady,
      bool ownsNativeMutation)
  {
    if (writesNativeTranslation && nativeTranslationReady)
    {
      return JournalDetailNativeMutationAction.ApplyTranslation;
    }

    return ownsNativeMutation
        ? JournalDetailNativeMutationAction.RestoreOriginal
        : JournalDetailNativeMutationAction.None;
  }

  /// <summary>
  ///     Determines whether the native summary can be replaced without
  ///     leaving untranslated supplemental source text in the visible pane.
  /// </summary>
  /// <param name="primarySummaryReady">
  ///     Whether the primary summary has a translation.
  /// </param>
  /// <param name="additionalCanonicalSummariesReady">
  ///     Whether every additional canonical summary has a translation.
  /// </param>
  /// <param name="canonicalSummaryCount">
  ///     The canonical summary rows backing the visible pane.
  /// </param>
  /// <param name="hasVisibleAdditionalSummaryText">
  ///     Whether the pane includes supplemental visible summary text.
  /// </param>
  /// <returns>
  ///     <c>true</c> when all visible native summary text is covered by a
  ///     translated canonical or primary payload.
  /// </returns>
  internal static bool IsNativeSummaryTranslationReady(
      bool primarySummaryReady,
      bool additionalCanonicalSummariesReady,
      int canonicalSummaryCount,
      bool hasVisibleAdditionalSummaryText)
  {
    return primarySummaryReady &&
           additionalCanonicalSummariesReady &&
           (canonicalSummaryCount > 0 || !hasVisibleAdditionalSummaryText);
  }

  /// <summary>
  ///     Builds the current JournalDetail cache scope key so each quest detail
  ///     view can keep its own local runtime state.
  /// </summary>
  /// <param name="questProgressSnapshot">The resolved quest progress snapshot, if any.</param>
  /// <param name="questName">The current quest name.</param>
  /// <param name="questMessage">The current quest message.</param>
  /// <returns>A stable scope key for the current quest detail body.</returns>
  private static string BuildJournalDetailScopeKey(
      QuestProgressSnapshot? questProgressSnapshot,
      string questName,
      string questMessage)
  {
    if (questProgressSnapshot is { } snapshot)
    {
      return string.IsNullOrWhiteSpace(snapshot.ContentHash)
          ? snapshot.CacheKey
          : $"{snapshot.CacheKey}:{snapshot.ContentHash}";
    }

    return $"{questName}|{questMessage}";
  }

  /// <summary>
  ///     Builds one stable native-layout cache key from the current scope and
  ///     visible translated payload sections.
  /// </summary>
  /// <param name="scopeKey">The active quest-detail scope key.</param>
  /// <param name="textSections">The ordered native text payload sections.</param>
  /// <returns>The stable layout-identity key.</returns>
  internal static string BuildJournalDetailNativeLayoutKey(
      string scopeKey,
      IEnumerable<string?> textSections)
  {
    StringBuilder builder = new();
    builder.Append(scopeKey ?? string.Empty);

    foreach (var textSection in textSections)
    {
      builder.Append('\u001F');
      builder.Append(textSection?.Trim() ?? string.Empty);
    }

    return builder.ToString();
  }

  /// <summary>
  ///     Builds a single multi-paragraph tooltip body from the quest plate text
  ///     sections that are currently visible.
  /// </summary>
  /// <param name="sections">Quest plate text sections to join.</param>
  /// <returns>A multi-paragraph tooltip body.</returns>
  private static string BuildQuestPlateHoverBody(params string?[] sections)
  {
    List<string> lines = [];
    HashSet<string> seenSections = new(StringComparer.Ordinal);
    foreach (var section in sections)
    {
      if (string.IsNullOrWhiteSpace(section))
      {
        continue;
      }

      var normalizedSection = section.Trim();
      if (!seenSections.Add(normalizedSection))
      {
        continue;
      }

      lines.Add(normalizedSection);
    }

    return string.Join(Environment.NewLine + Environment.NewLine, lines);
  }

  /// <summary>
  ///     Determines whether a JournalDetail sibling follows the primary summary
  ///     component template. Supplemental rows deliberately have zero-width
  ///     text nodes, so their text width is not a valid discriminator.
  /// </summary>
  /// <param name="summaryContainerX">The primary summary container x coordinate.</param>
  /// <param name="summaryContainerWidth">The primary summary container width.</param>
  /// <param name="summaryTextX">The primary summary text x coordinate.</param>
  /// <param name="summaryTextY">The primary summary text y coordinate.</param>
  /// <param name="candidateContainerX">The candidate summary container x coordinate.</param>
  /// <param name="candidateContainerWidth">The candidate summary container width.</param>
  /// <param name="candidateTextX">The candidate summary text x coordinate.</param>
  /// <param name="candidateTextY">The candidate summary text y coordinate.</param>
  /// <returns><c>true</c> when the candidate has the supplemental summary layout.</returns>
  internal static bool IsSupplementalSummaryNodeLayout(
      float summaryContainerX,
      float summaryContainerWidth,
      float summaryTextX,
      float summaryTextY,
      float candidateContainerX,
      float candidateContainerWidth,
      float candidateTextX,
      float candidateTextY)
  {
    const float layoutTolerance = 1f;

    return Math.Abs(candidateContainerX - summaryContainerX) <= layoutTolerance &&
           Math.Abs(candidateContainerWidth - summaryContainerWidth) <= layoutTolerance &&
           Math.Abs(candidateTextX - summaryTextX) <= layoutTolerance &&
           Math.Abs(candidateTextY - summaryTextY) <= layoutTolerance;
  }
  /// <summary>
  ///     Resolves canonical TODO rows for a visible objective, including text
  ///     wrapped by the game.
  /// </summary>
  /// <param name="questCanonicalData">The canonical quest payload.</param>
  /// <param name="sourceText">The visible objective text.</param>
  /// <returns>The matching TODO row keys in canonical order.</returns>
  internal static IEnumerable<string> ResolveObjectiveRowKeysByVisibleText(
      QuestCanonicalData? questCanonicalData,
      string sourceText)
  {
    if (questCanonicalData == null)
    {
      return [];
    }

    var matches = questCanonicalData.EnumerateObjectiveEntriesByVisibleText(sourceText);
    if (sourceText.AsSpan().ContainsAny('\r', '\n'))
    {
      // Prefer the shared word-boundary match. The journal can also split
      // a name in the middle, as it did for Julchiezain in quest 69495.
      var wrapped = matches.ToArray();
      matches = wrapped.Length > 0
          ? wrapped
          : questCanonicalData.EnumerateObjectiveEntriesByVisibleText(sourceText.ReplaceLineEndings(string.Empty));
    }

    return matches
        .Select(static entry => entry.KeyText)
        .Distinct(StringComparer.Ordinal);
  }

  /// <summary>Coalesces Journal selection and detail refreshes until the game has assigned its nodes.</summary>
  private void OnJournalDetailEvent(AddonEvent type, AddonArgs args)
  {
    if (args.AddonName is JournalAddonName or JournalDetailAddonName)
    {
      this.checkSelection = true;
    }
  }

  /// <summary>Reads the live detail instance only after the native update.</summary>
  private unsafe void OnJournalDetailPreDrawEvent(AddonEvent type, AddonArgs args)
  {
    if (args.AddonName == JournalDetailAddonName)
    {
      this.RefreshJournalDetail(
          (AddonJournalDetail*)args.Addon.Address,
          ClientStateInterface.ClientLanguage,
          Environment.TickCount64);
    }
  }

  /// <summary>Releases only the instance whose lifecycle is ending.</summary>
  private unsafe void OnJournalDetailCleanupEvent(AddonEvent type, AddonArgs args)
  {
    if (args.AddonName == JournalDetailAddonName &&
        this.capturedNodes?.Owner == args.Addon.Address)
    {
      this.ResetJournalDetail((AddonJournalDetail*)args.Addon.Address);
    }
  }

  /// <inheritdoc />
  public override unsafe void OnPluginUnload()
  {
    if (this.capturedNodes != null)
    {
      this.ResetJournalDetail(GameGuiInterface.GetAddonByName<AddonJournalDetail>(JournalDetailAddonName));
    }
  }

  /// <summary>Checks for a new quest, display mode or native repaint without redoing a warm lookup.</summary>
  /// <param name="addon">The JournalDetail instance from this draw event.</param>
  /// <param name="language">Current game language.</param>
  /// <param name="now">Monotonic milliseconds.</param>
  internal unsafe void RefreshJournalDetail(AddonJournalDetail* addon, ClientLanguage language, long now)
  {
    if (addon == null || !addon->IsReady || !addon->IsVisible)
    {
      return;
    }

    if (this.capturedNodes != null && this.capturedNodes.Owner != (nint)addon)
    {
      this.ClearJournalDetail();
    }

    if (!this.Config.TranslateJournalDetail || this.DisableTranslationAccordingToState())
    {
      if (this.capturedNodes != null)
      {
        this.ResetJournalDetail(addon);
      }

      return;
    }

    var scope = (language, this.Config.Lang, this.Config.ChosenTransEngine, this.Config.TranslateAlreadyTranslatedTexts);
    var mode = TranslationDisplayModeHelper.GetEffectiveDisplayMode(
        this.Config.JournalDetailTranslationDisplayMode,
        this.Config.OverlayOnlyLanguage);
    var removeDiacritics = this.JournalDetailShouldRemoveDiacritics;
    var changedMode = this.lastAppliedDisplayMode != mode || this.lastRemoveDiacritics != removeDiacritics;
    if (now < this.nextCheck && (this.capturedNodes == null || (this.currentScope == scope && !changedMode)))
    {
      if (!this.checkSelection)
      {
        return;
      }

      this.checkSelection = false;
      var title = GetTextNode(addon->GetNodeById(38));
      if (title != null && this.capturedNodes?.Title == (nint)title &&
          this.fields[(nint)title].IsDisplayed(title))
      {
        return;
      }
    }

    this.checkSelection = false;
    this.nextCheck = now + CheckIntervalMs;
    var nodes = JournalDetailNodes.Capture(addon);
    if (nodes == null)
    {
      // A transiently incomplete canvas must never select the hidden completed-quest copy.
      if (this.capturedNodes != null && (changedMode || this.currentScope != scope))
      {
        this.ResetJournalDetail(addon);
      }

      return;
    }

    if (this.currentScope != scope || !nodes.Matches(this.capturedNodes) ||
        !this.MatchesCurrentContent(nodes))
    {
      this.RestoreJournalDetailOriginals(addon);
      this.ClearJournalDetail();
      this.currentScope = scope;
      this.capturedNodes = nodes;
      this.nextCheck = now + CheckIntervalMs;
      foreach (var address in nodes.TextNodes())
      {
        this.fields.Add(address, new JournalDetailField((AtkTextNode*)address));
      }
    }
    else if (changedMode)
    {
      // Native and swap share the very same text and geometry.
      if (!this.JournalDetailWritesNativeTranslation || this.lastRemoveDiacritics != removeDiacritics)
      {
        this.RestoreJournalDetailOriginals(addon);
      }

      this.ClearHover();
    }

    this.lastAppliedDisplayMode = mode;
    this.lastRemoveDiacritics = removeDiacritics;
    if (this.translatedLayoutKey == null && now >= this.nextRetry)
    {
      if (!RuntimeLanguageHelper.TryResolveSourceLanguage(language, out var sourceLanguage))
      {
        return;
      }

      this.TranslateJournalBox(nodes, sourceLanguage);
      this.nextHoverRenewal = 0;
      this.nextRetry = now + RetryIntervalMs;
    }

    this.PresentJournalDetail(this.selectedNodes ?? nodes, addon, now);
  }

  /// <summary>Detects node reuse, including an objective change within the same quest.</summary>
  private unsafe bool MatchesCurrentContent(JournalDetailNodes nodes)
  {
    foreach (var address in nodes.TextNodes())
    {
      if (!this.fields[address].Matches((AtkTextNode*)address))
      {
        return false;
      }
    }

    return true;
  }

  /// <summary>Resolves a quest from its original title, even after a native replacement.</summary>
  /// <param name="nodes">The live, verified detail fields.</param>
  /// <param name="sourceLanguage">Source language captured for this lookup.</param>
  private void TranslateJournalBox(JournalDetailNodes nodes, SourceClientLanguage sourceLanguage)
  {
    var title = this.fields[nodes.Title];
    var description = this.fields[nodes.Description];
    var lookup = this.CreateQuestPlate(sourceLanguage, title.Source, description.Source, string.Empty);
    QuestCanonicalData? canonical = null;
    if (QuestProgressResolver.TryResolveQuestProgress(lookup, out var progress))
    {
      if (nodes.Canvas != 0)
      {
        // Use the same unwrapped current SEQ and key as ToDoList, independent of HUD scale.
        canonical = QuestCanonicalData.Create(progress, lookup.GameVersion ?? string.Empty);
        lookup = canonical.ToQuestPlate(
            sourceLanguage.PersistenceCode,
            RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(this.Config.Lang),
            this.Config.ChosenTransEngine,
            DateTime.Now);
      }
      else
      {
        lookup.SourceContentHash = progress.ContentHash;
      }
    }

    var plate = this.FindQuestPlateCacheFirst(lookup, sourceLanguage);
    if (plate != null)
    {
      if (!string.Equals(plate.GameVersion, lookup.GameVersion, StringComparison.Ordinal))
      {
        this.UpdateQuestPlateGameVersion(plate.Id, lookup.GameVersion);
      }

      if (canonical != null)
      {
        this.EnsureQuestPlateMetadataPersisted(plate, canonical);
      }

      title.Translation = plate.TranslatedQuestName;
      description.Translation = ResolveDescription(plate, canonical);
      // Hidden clones retain both text and Y from other quests. Keep the full
      // capture for repaint detection and cleanup, but present only rows of
      // this quest. Scrolling can hide a legitimate row as well.
      var summaries = canonical?.GetSummaryEntriesBeforeCurrentSequence();
      var selected = nodes with { Objectives = [], Summaries = [] };
      foreach (var address in nodes.Objectives)
      {
        if (ResolveObjective(plate, canonical, this.fields[address]))
        {
          selected.Objectives.Add(address);
        }
      }

      foreach (var address in nodes.Summaries)
      {
        if (ResolveSummary(plate, summaries, this.fields[address]))
        {
          selected.Summaries.Add(address);
        }
      }

      selected.SortForDisplay();
      this.selectedNodes = selected;
      nodes = selected;
    }

    var key = BuildJournalDetailScopeKey(canonical?.QuestProgressSnapshot, title.Source, description.Source);
    if (title.IsReady && this.IsBodyReady(nodes))
    {
      this.translatedLayoutKey = BuildJournalDetailNativeLayoutKey(
          key,
          nodes.TextNodes().Select(address => this.fields[address].Translation));
    }
    else if (canonical != null && this.requestedQuestScope != key)
    {
      this.RequestAcceptedQuestPrefetch(progress.QuestId);
      this.requestedQuestScope = key;
    }
  }

  /// <summary>Prefers the canonical current phase over the legacy message projection.</summary>
  private static string? ResolveDescription(QuestPlate plate, QuestCanonicalData? canonical)
  {
    if (canonical != null && canonical.TryGetCurrentSequenceEntry(out var current) &&
        plate.TryGetTranslatedSummaryText(current.KeyText, current.Text, out var translated))
    {
      return translated;
    }

    return plate.TranslatedQuestMessage;
  }

  /// <summary>Retains matching TODO rows even while their translation is pending.</summary>
  private static bool ResolveObjective(QuestPlate plate, QuestCanonicalData? canonical, JournalDetailField field)
  {
    var belongsToQuest = canonical == null;
    foreach (var key in ResolveObjectiveRowKeysByVisibleText(canonical, field.Source))
    {
      belongsToQuest = true;
      if (plate.TryGetTranslatedObjectiveText(key, field.Source, out var translated))
      {
        field.Translation = translated;
        return true;
      }
    }

    field.Translation = plate.TryGetTranslatedObjectiveText(null, field.Source, out var fallback) ? fallback : null;
    return belongsToQuest || field.IsReady;
  }

  /// <summary>Matches the current quest's history, independent of the visible scroll region.</summary>
  private static bool ResolveSummary(
      QuestPlate plate,
      IReadOnlyList<QuestProgressEntry>? entries,
      JournalDetailField field)
  {
    var normalized = NormalizeJournalLineBreaks(field.Source);
    var belongsToQuest = entries == null;
    foreach (var entry in entries ?? [])
    {
      if (NormalizeJournalLineBreaks(entry.Text) != normalized)
      {
        continue;
      }

      belongsToQuest = true;
      if (plate.TryGetTranslatedSummaryText(entry.KeyText, entry.Text, out var translated))
      {
        field.Translation = translated;
        return true;
      }
    }

    field.Translation = plate.TryGetTranslatedSummaryText(null, field.Source, out var fallback) ? fallback : null;
    return belongsToQuest || field.IsReady;
  }

  /// <summary>
  /// Ignores whitespace only for matching within this quest. A native soft break
  /// can follow punctuation with no corresponding space in the sheet.
  /// </summary>
  private static string NormalizeJournalLineBreaks(string text) =>
      System.Text.RegularExpressions.Regex.Replace(text, @"\s+", string.Empty);

  /// <summary>Empty sections are optional. A populated row must have a corresponding translation.</summary>
  private bool IsBodyReady(JournalDetailNodes nodes)
  {
    return this.fields[nodes.Description].IsReady &&
           nodes.Objectives.All(address => this.fields[address].IsReady) &&
           IsNativeSummaryTranslationReady(
               nodes.Summaries.Count == 0 || this.fields[nodes.Summaries[0]].IsReady,
               nodes.Summaries.Skip(1).All(address => this.fields[address].IsReady),
               nodes.Summaries.Count(address => this.fields[address].IsReady),
               nodes.Summaries.Count > 1);
  }

  /// <summary>Promotes a legacy row once using the same canonical data as the shared lookup.</summary>
  private void EnsureQuestPlateMetadataPersisted(QuestPlate plate, QuestCanonicalData canonical)
  {
    var progress = canonical.QuestProgressSnapshot;
    if (plate.QuestId == progress.QuestId.ToString(CultureInfo.InvariantCulture) &&
        plate.QuestTextSheetName == progress.QuestSheetName &&
        plate.SourceContentHash == progress.ContentHash)
    {
      return;
    }

    var updated = plate.Clone();
    updated.ApplyCanonicalPayload(canonical);
    updated.UpdatedDate = DateTime.Now;
    _ = this.UpdateQuestPlate(updated);
    plate.ApplyCanonicalPayload(canonical);
  }

  /// <summary>Applies a complete native payload once and publishes the matching hover for the selected mode.</summary>
  private unsafe void PresentJournalDetail(JournalDetailNodes nodes, AddonJournalDetail* addon, long now)
  {
    var action = ResolveNativeMutationAction(
        this.JournalDetailWritesNativeTranslation,
        this.translatedLayoutKey != null,
        this.appliedLayoutKey != null);
    if (action == JournalDetailNativeMutationAction.ApplyTranslation)
    {
      if (this.appliedLayoutKey != this.translatedLayoutKey)
      {
        this.RestoreJournalDetailOriginals(addon);
        this.appliedLayoutKey = this.translatedLayoutKey;
        foreach (var address in nodes.TextNodes())
        {
          var field = this.fields[address];
          var replacement = this.lastRemoveDiacritics
              ? this.NormalizeQuestText(field.Translation!)
              : field.Translation!;
          field.Apply((AtkTextNode*)address, replacement, address != nodes.Title);
        }

        if (nodes.Canvas != 0)
        {
          this.bodyFlow.Apply(
              (AtkResNode*)nodes.Canvas,
              (AtkTextNode*)nodes.Description,
              nodes.Objectives,
              nodes.Summaries,
              (AtkResNode*)nodes.Footer,
              addon->ScrollBarNode);
        }
      }
      else
      {
        foreach (var address in nodes.TextNodes())
        {
          this.fields[address].Repair((AtkTextNode*)address);
        }

        this.bodyFlow.Synchronize(
            (AtkResNode*)nodes.Canvas,
            (AtkTextNode*)nodes.Description,
            nodes.Objectives,
            nodes.Summaries,
            (AtkResNode*)nodes.Footer,
            addon->ScrollBarNode,
            restore: false);
      }
    }
    else if (action == JournalDetailNativeMutationAction.RestoreOriginal)
    {
      this.RestoreJournalDetailOriginals(addon);
    }

    if (this.JournalDetailUsesHoverTooltips)
    {
      this.PublishHover(nodes, addon->Scale, now);
    }
  }

  /// <summary>Uses the fixed viewport as the hit area even when the canvas scrolls beyond it.</summary>
  private unsafe void PublishHover(JournalDetailNodes nodes, float scale, long now)
  {
    var titleNode = (AtkTextNode*)nodes.Title;
    var body = nodes.Canvas != 0 ? (AtkResNode*)nodes.Canvas : (AtkResNode*)nodes.Description;
    var viewport = body->ParentNode != null ? body->ParentNode : body;
    var top = new Vector2(viewport->ScreenX, viewport->ScreenY);
    var bottom = top + (new Vector2(viewport->Width, viewport->Height) * (scale > 0 ? scale : 1f));
    var bounds = (top, bottom, titleNode->ScreenX, titleNode->ScreenY);
    if (this.hoverBounds == bounds && now < this.nextHoverRenewal)
    {
      return;
    }

    this.hoverBounds = bounds;
    this.nextHoverRenewal = now + HoverRenewalIntervalMs;
    var title = this.fields[nodes.Title];
    this.RegisterTranslatedHoverTooltip(
        $"{JournalDetailHoverPrefix}QuestName",
        titleNode,
        title.Source,
        title.Translation ?? title.Source,
        translatedPayloadReady: this.CanRenderJournalDetailHoverTooltip(title.IsReady),
        swapEnabled: this.JournalDetailHoverShowsOriginal,
        forceEnabled: true,
        denseHitbox: true);

    string BuildBody(bool translated)
    {
      string Text(nint address)
      {
        var field = this.fields[address];
        return translated ? field.Translation ?? field.Source : field.Source;
      }

      return BuildQuestPlateHoverBody(
          Text(nodes.Description),
          string.Join(Environment.NewLine, nodes.Objectives.Select(Text)),
          string.Join(Environment.NewLine + Environment.NewLine, nodes.Summaries.Select(Text)));
    }

    this.RegisterTranslatedHoverTooltip(
        $"{JournalDetailHoverPrefix}QuestBody",
        top,
        bottom,
        BuildBody(false),
        BuildBody(true),
        translatedPayloadReady: this.CanRenderJournalDetailHoverTooltip(this.IsBodyReady(nodes)),
        swapEnabled: this.JournalDetailHoverShowsOriginal,
        forceEnabled: true);
  }

  /// <summary>Reacquires the live nodes before cleanup, including when the canvas is only partially populated.</summary>
  private unsafe void ResetJournalDetail(AddonJournalDetail* addon)
  {
    this.RestoreJournalDetailOriginals(addon);
    this.ClearJournalDetail();
  }

  /// <summary>Restores only still-owned replacements from the live instance.</summary>
  private unsafe void RestoreJournalDetailOriginals(AddonJournalDetail* addon)
  {
    if (this.appliedLayoutKey == null || addon == null || !addon->IsReady ||
        this.capturedNodes?.Owner != (nint)addon)
    {
      return;
    }

    // The game may already have hidden the old panel when changing selection.
    // Reacquire the panel we changed, even if the other one is now visible.
    var nodes = JournalDetailNodes.Capture(addon, restoreCanvas: this.capturedNodes.Canvas != 0);
    if (nodes == null)
    {
      return;
    }

    foreach (var address in nodes.TextNodes())
    {
      if (this.fields.TryGetValue(address, out var field))
      {
        field.Restore((AtkTextNode*)address);
      }
    }

    this.bodyFlow.Synchronize(
        (AtkResNode*)nodes.Canvas,
        (AtkTextNode*)nodes.Description,
        nodes.Objectives,
        nodes.Summaries,
        (AtkResNode*)nodes.Footer,
        addon->ScrollBarNode,
        restore: true);
    this.appliedLayoutKey = null;
  }

  /// <summary>Forgets the previous selection without keeping pointers to a retired addon.</summary>
  private void ClearJournalDetail()
  {
    this.ClearHover();
    this.fields.Clear();
    this.bodyFlow.Clear();
    this.capturedNodes = null;
    this.selectedNodes = null;
    this.currentScope = null;
    this.lastAppliedDisplayMode = null;
    this.requestedQuestScope = null;
    this.translatedLayoutKey = null;
    this.appliedLayoutKey = null;
    this.nextCheck = 0;
    this.nextRetry = 0;
  }

  /// <summary>Removes hover entries once when the mode or the selection changes.</summary>
  private void ClearHover()
  {
    if (this.hoverBounds != null)
    {
      this.RemoveHoverTooltipsByPrefix(JournalDetailHoverPrefix);
      this.hoverBounds = null;
    }
  }

  /// <summary>Returns a typed text node after validating the node kind.</summary>
  private static unsafe AtkTextNode* GetTextNode(AtkResNode* node) =>
      node != null && node->Type == NodeType.Text ? (AtkTextNode*)node : null;

  /// <summary>Returns the component belonging to a live row or canvas.</summary>
  private static unsafe AtkComponentBase* GetComponent(AtkResNode* node) =>
      node != null && (ushort)node->Type >= 1000 ? ((AtkComponentNode*)node)->Component : null;

  /// <summary>Captures the fields assigned by the journal, independent of scroll clipping.</summary>
  private sealed record JournalDetailNodes(
      nint Owner,
      nint Title,
      nint Canvas,
      nint Description,
      List<nint> Objectives,
      List<nint> Summaries,
      nint Footer)
  {
    /// <summary>Uses the active canvas whenever present. Node 46 belongs to a separate, often hidden panel.</summary>
    internal static unsafe JournalDetailNodes? Capture(AddonJournalDetail* addon, bool? restoreCanvas = null)
    {
      var restoring = restoreCanvas.HasValue;
      var title = GetTextNode(addon->GetNodeById(38));
      if (!restoring && (title == null || title->NodeText.AsSpan().IsEmpty))
      {
        return null;
      }

      var canvas = addon->GetNodeById(43);
      if (restoreCanvas ?? (canvas != null && canvas->IsVisible()))
      {
        var journal = GetComponent(canvas);
        var description = journal == null ? null : GetTextNode(journal->GetNodeById(8));
        if (!restoring && (description == null || description->NodeText.AsSpan().IsEmpty))
        {
          return null;
        }

        return new JournalDetailNodes(
            (nint)addon,
            (nint)title,
            (nint)canvas,
            (nint)description,
            CollectRows(journal, 12, 3),
            CollectRows(journal, 52, 2),
            journal == null ? 0 : (nint)journal->GetNodeById(53));
      }

      var completed = GetTextNode(addon->GetNodeById(46));
      if (!restoring && (completed == null || completed->NodeText.AsSpan().IsEmpty ||
          !completed->IsVisible() || completed->ParentNode == null || !completed->ParentNode->IsVisible()))
      {
        return null;
      }

      return new JournalDetailNodes((nint)addon, (nint)title, 0, (nint)completed, [], [], 0);
    }

    /// <summary>Identifies rebuilt rows even if the quest title has stayed the same.</summary>
    internal bool Matches(JournalDetailNodes? previous) =>
        previous != null && this.Owner == previous.Owner && this.Title == previous.Title &&
        this.Canvas == previous.Canvas && this.Description == previous.Description && this.Footer == previous.Footer &&
        this.Objectives.SequenceEqual(previous.Objectives) && this.Summaries.SequenceEqual(previous.Summaries);

    /// <summary>Enumerates only the live text nodes in this instance.</summary>
    internal IEnumerable<nint> TextNodes()
    {
      if (this.Title != 0)
      {
        yield return this.Title;
      }

      if (this.Description != 0)
      {
        yield return this.Description;
      }

      foreach (var address in this.Objectives)
      {
        yield return address;
      }

      foreach (var address in this.Summaries)
      {
        yield return address;
      }
    }

    /// <summary>Orders only the selected rows. Reflow may move them past retired siblings.</summary>
    internal unsafe void SortForDisplay()
    {
      static int CompareRows(nint a, nint b) =>
          ((AtkTextNode*)a)->ParentNode->Y.CompareTo(((AtkTextNode*)b)->ParentNode->Y);

      this.Objectives.Sort(CompareRows);
      this.Summaries.Sort(CompareRows);
    }

    /// <summary>Captures populated rows in stable sibling order, including rows clipped by scrolling.</summary>
    private static unsafe List<nint> CollectRows(AtkComponentBase* journal, uint rowId, uint textId)
    {
      List<nint> result = [];
      var first = journal == null ? null : journal->GetNodeById(rowId);
      var component = GetComponent(first);
      if (component == null)
      {
        return result;
      }

      var template = GetTextNode(component->GetNodeById(textId));
      if (template == null)
      {
        return result;
      }

      // A parked clone can also retain an old Y and string. These are only
      // candidates until they have been matched to the current quest.
      var remaining = (int)journal->UldManager.NodeListCount;
      for (var row = first; row != null && row->ParentNode == first->ParentNode && remaining-- > 0;
           row = row->NextSiblingNode)
      {
        if (row->Type != first->Type || (row != first && row->Y <= first->Y))
        {
          continue;
        }

        var owner = GetComponent(row);
        var text = row == first ? template : owner == null ? null : GetTextNode(owner->GetNodeById(textId));
        if (text == null || text->NodeText.AsSpan().IsEmpty || text->ParentNode != row ||
            (rowId == 52 && row != first && !IsSupplementalSummaryNodeLayout(
                first->X, first->Width, template->X, template->Y, row->X, row->Width, text->X, text->Y)))
        {
          continue;
        }

        result.Add((nint)text);
      }

      return result;
    }
  }

  /// <summary>Keeps original SeString bytes separate from the translated projection for one active field.</summary>
  private sealed class JournalDetailField
  {
    private readonly byte[] original;
    private readonly ushort width;
    private readonly ushort height;
    private readonly TextFlags flags;
    private byte[]? applied;
    private ushort appliedWidth;
    private ushort appliedHeight;
    private TextFlags appliedFlags;

    /// <summary>Captures the unmodified native payload and the plain text used for quest matching.</summary>
    internal unsafe JournalDetailField(AtkTextNode* node)
    {
      this.original = [.. node->NodeText.AsSpan(), 0];
      this.Source = node->NodeText.StringPtr.AsReadOnlySeStringSpan().ExtractText();
      this.width = node->Width;
      this.height = node->Height;
      this.flags = node->TextFlags;
    }

    /// <summary>Gets the original visible text.</summary>
    internal string Source { get; }

    /// <summary>Gets or sets the translated row from the shared quest projection.</summary>
    internal string? Translation { get; set; }

    /// <summary>Gets a value indicating whether the field has a usable translation.</summary>
    internal bool IsReady => !string.IsNullOrWhiteSpace(this.Translation);

    /// <summary>Checks the current display without decoding a managed string.</summary>
    internal unsafe bool IsDisplayed(AtkTextNode* node) =>
        node->NodeText.AsSpan().SequenceEqual((this.applied ?? this.original).AsSpan()[..^1]);

    /// <summary>Accepts the original after a repaint, but never treats a new quest as our replacement.</summary>
    internal unsafe bool Matches(AtkTextNode* node) =>
        this.IsDisplayed(node) || node->NodeText.AsSpan().SequenceEqual(this.original.AsSpan()[..^1]);

    /// <summary>Lets the game wrap and measure each replacement at its native width.</summary>
    internal unsafe void Apply(AtkTextNode* node, string replacement, bool wrap)
    {
      if (replacement == this.Source)
      {
        return;
      }

      if (wrap)
      {
        var wrapWidth = this.width;
        // After auto-adjust, Width is the last string's extent. The row
        // still exposes the full space allocated by the journal.
        if ((wrapWidth == 0 || (this.flags & TextFlags.AutoAdjustNodeSize) != 0) &&
            node->ParentNode != null && node->X >= 0 && node->ParentNode->Width > node->X)
        {
          wrapWidth = (ushort)(node->ParentNode->Width - node->X);
        }

        var measured = NativeTextNodeLayoutHelper.ApplyWrappedTextAndMeasure(node, replacement, wrapWidth);
        // Keep that wrap width when the game assigns the next quest.
        node->TextFlags = NativeTextNodeLayoutHelper.ResolveSuspendedAutoAdjustTextFlags(node->TextFlags);
        if (measured.Height > node->Height)
        {
          node->SetHeight(measured.Height);
        }
      }
      else
      {
        node->SetText(replacement);
      }

      this.applied = [.. node->NodeText.AsSpan(), 0];
      this.appliedWidth = node->Width;
      this.appliedHeight = node->Height;
      this.appliedFlags = node->TextFlags;
    }

    /// <summary>Repairs a repaint using the last measured bounds without repeating the lookup or measurement.</summary>
    internal unsafe void Repair(AtkTextNode* node)
    {
      if (this.applied == null)
      {
        return;
      }

      if (node->TextFlags == this.flags && this.flags != this.appliedFlags)
      {
        node->TextFlags = this.appliedFlags;
      }

      if (!this.IsDisplayed(node))
      {
        node->SetText(this.applied);
      }

      if (node->Width == this.width && this.width != this.appliedWidth)
      {
        node->SetWidth(this.appliedWidth);
      }

      if (node->Height == this.height && this.height != this.appliedHeight)
      {
        node->SetHeight(this.appliedHeight);
      }
    }

    /// <summary>Restores the original payload and dimensions only while this field still belongs to us.</summary>
    internal unsafe void Restore(AtkTextNode* node)
    {
      if (this.applied == null)
      {
        return;
      }

      if (node->TextFlags == this.appliedFlags && this.flags != this.appliedFlags)
      {
        node->TextFlags = this.flags;
      }

      if (!this.Matches(node))
      {
        return;
      }

      if (this.IsDisplayed(node))
      {
        node->SetText(this.original);
      }

      if (node->Width == this.appliedWidth && this.appliedWidth != this.width)
      {
        node->SetWidth(this.width);
      }

      if (node->Height == this.appliedHeight && this.appliedHeight != this.height)
      {
        node->SetHeight(this.height);
      }

      this.applied = null;
    }
  }

}

/// <summary>
///     Describes the native JournalDetail mutation allowed for one refresh.
/// </summary>
internal enum JournalDetailNativeMutationAction
{
  /// <summary>
  ///     Leaves every native node, flag, and dimension untouched.
  /// </summary>
  None,

  /// <summary>
  ///     Applies translated text through the native replacement path.
  /// </summary>
  ApplyTranslation,

  /// <summary>
  ///     Restores state previously mutated by this handler.
  /// </summary>
  RestoreOriginal,
}
