// <copyright file="CutSceneSelectStringHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.CutSceneSelectString;

/// <summary>
///     Synchronizes the overlay bounds for the visible CutSceneSelectString addon.
/// </summary>
/// <param name="addon">The visible addon instance.</param>
public unsafe delegate void SyncCutSceneSelectStringOverlayBoundsDelegate(
    AtkUnitBase* addon);

/// <summary>
///     Handles the CutSceneSelectString addon runtime inside the new addon-handler model.
///     The first readable text node becomes the question/title and the remaining
///     text nodes become the selectable options.
/// </summary>
public sealed class CutSceneSelectStringHandler :
    IAddonTranslationHandler,
    IVisibleDialogueRetranslationHandler
{
  private const string AddonName = "CutSceneSelectString";

  private readonly Action clearOverlay;
  private readonly Config config;
  private readonly Dictionary<AddonEvent, List<LocalAddonHandlerDelegate>> eventHandlers = new();
  private readonly Func<SelectString, SelectString?> findCutSceneSelectStringMessage;
  private readonly Func<SelectString, CancellationToken, Task<SelectString?>>
      findCutSceneSelectStringMessageAsync;
  private readonly Func<SelectString, CancellationToken, Task<string>>
      insertCutSceneSelectStringMessageAsync;
  private readonly Func<string, string> normalizeReplacementText;
  private readonly object stateGate = new();
  private readonly Action<string, string, string> updateOverlay;
  private readonly TranslationService translationService;
  private readonly SyncCutSceneSelectStringOverlayBoundsDelegate syncOverlayBounds;

  private DialogState state = new();

  /// <summary>
  ///     In-memory state for the currently visible CutSceneSelectString dialog.
  /// </summary>
  private sealed class DialogState
  {
    public int ActiveRequestId;

    public string CurrentOriginalQuestion { get; set; } = string.Empty;

    public List<string> CurrentOriginalOptions { get; set; } = [];

    public string CurrentReplacementQuestion { get; set; } = string.Empty;

    public List<string> CurrentReplacementOptions { get; set; } = [];

    public string CurrentTranslatedQuestion { get; set; } = string.Empty;

    public List<string> CurrentTranslatedOptions { get; set; } = [];

    public string LastFailedSourceKey { get; set; } = string.Empty;

    public bool TranslationInFlight { get; set; }
  }

  /// <summary>
  ///     Initializes a new instance of the <see cref="CutSceneSelectStringHandler" /> class.
  /// </summary>
  public CutSceneSelectStringHandler(
      Config config,
      TranslationService translationService,
      Func<SelectString, SelectString?> findCutSceneSelectStringMessage,
      Func<SelectString, Task<string>> insertCutSceneSelectStringMessageAsync,
      Action<string, string, string> updateOverlay,
      Action clearOverlay,
      SyncCutSceneSelectStringOverlayBoundsDelegate syncOverlayBounds,
      Func<string, string> normalizeReplacementText)
    : this(
        config,
        translationService,
        findCutSceneSelectStringMessage,
        (message, _) => Task.FromResult(findCutSceneSelectStringMessage(message)),
        (message, _) => insertCutSceneSelectStringMessageAsync(message),
        updateOverlay,
        clearOverlay,
        syncOverlayBounds,
        normalizeReplacementText)
  {
  }

  /// <summary>
  ///     Initializes a handler with cache-only callback lookup and a bounded
  ///     asynchronous database lookup.
  /// </summary>
  /// <param name="config">The active plugin configuration.</param>
  /// <param name="translationService">The shared translation service.</param>
  /// <param name="findCachedCutSceneSelectStringMessage">The callback-safe cache lookup.</param>
  /// <param name="findCutSceneSelectStringMessageAsync">The bounded asynchronous database lookup.</param>
  /// <param name="insertCutSceneSelectStringMessageAsync">The asynchronous persistence delegate.</param>
  /// <param name="updateOverlay">The overlay publication callback.</param>
  /// <param name="clearOverlay">The overlay clear callback.</param>
  /// <param name="syncOverlayBounds">The overlay bounds callback.</param>
  /// <param name="normalizeReplacementText">The native replacement normalizer.</param>
  internal CutSceneSelectStringHandler(
      Config config,
      TranslationService translationService,
      Func<SelectString, SelectString?> findCachedCutSceneSelectStringMessage,
      Func<SelectString, CancellationToken, Task<SelectString?>>
          findCutSceneSelectStringMessageAsync,
      Func<SelectString, CancellationToken, Task<string>>
          insertCutSceneSelectStringMessageAsync,
      Action<string, string, string> updateOverlay,
      Action clearOverlay,
      SyncCutSceneSelectStringOverlayBoundsDelegate syncOverlayBounds,
      Func<string, string> normalizeReplacementText)
  {
    this.config = config;
    this.translationService = translationService;
    this.findCutSceneSelectStringMessage = findCachedCutSceneSelectStringMessage;
    this.findCutSceneSelectStringMessageAsync = findCutSceneSelectStringMessageAsync;
    this.insertCutSceneSelectStringMessageAsync = insertCutSceneSelectStringMessageAsync;
    this.updateOverlay = updateOverlay;
    this.clearOverlay = clearOverlay;
    this.syncOverlayBounds = syncOverlayBounds;
    this.normalizeReplacementText = normalizeReplacementText;

    this.Trace(
        $"handler initialized translate={this.config.TranslateCutSceneSelectString} " +
        $"overlay={this.ShouldUseOverlay()} swap={this.ShouldSwapTexts()}");

    this.RegisterHandler(AddonEvent.PreSetup, this.OnCaptureDialog);
    this.RegisterHandler(AddonEvent.PreRefresh, this.OnCaptureDialog);
    this.RegisterHandler(AddonEvent.PreRequestedUpdate, this.OnCaptureDialog);
    this.RegisterHandler(AddonEvent.PostUpdate, this.OnUpdateVisibleAddon);
    this.RegisterHandler(AddonEvent.PreDraw, this.OnUpdateVisibleAddon);
    this.RegisterHandler(AddonEvent.PreHide, this.OnResetState);
    this.RegisterHandler(AddonEvent.PreFinalize, this.OnResetState);
  }

  /// <summary>
  ///     Returns the event handlers required to drive the CutSceneSelectString addon flow.
  /// </summary>
  /// <returns>
  ///     A dictionary mapping addon events to combined delegates.
  /// </returns>
  public Dictionary<AddonEvent, IAddonLifecycle.AddonEventDelegate> GetEventHandlers()
  {
    return this.eventHandlers.ToDictionary(
        kvp => kvp.Key,
        kvp => new IAddonLifecycle.AddonEventDelegate((evt, args) =>
        {
          foreach (var handler in kvp.Value)
          {
            handler(evt, args);
          }
        }));
  }

  /// <inheritdoc />
  public async Task<VisibleDialogueRetranslationResult>
      RetranslateVisibleTextAndPersistAsync()
  {
    const VisibleStorySurfaceKind surface =
        VisibleStorySurfaceKind.CutSceneSelectString;
    var surfaceName = VisibleStorySurfaceText.ResolveSurfaceName(surface);
    string originalQuestion;
    List<string> originalOptions;
    int requestId;
    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage))
    {
      return new VisibleDialogueRetranslationResult(
          false,
          false,
          surface,
          surfaceName,
          VisibleStorySurfaceText.GetNoVisibleTextMessage(surface));
    }

    var sourceLang = sourceLanguage.ProviderCode;
    var targetLang = LangDict[LanguageInt].Code;

    lock (this.stateGate)
    {
      originalQuestion = this.state.CurrentOriginalQuestion;
      originalOptions = [.. this.state.CurrentOriginalOptions];
      if (string.IsNullOrWhiteSpace(originalQuestion))
      {
        return new VisibleDialogueRetranslationResult(
            false,
            false,
            surface,
            surfaceName,
            VisibleStorySurfaceText.GetNoVisibleTextMessage(surface));
      }

      this.state.ActiveRequestId++;
      requestId = this.state.ActiveRequestId;
      this.state.TranslationInFlight = true;
      this.state.CurrentTranslatedQuestion = string.Empty;
      this.state.CurrentTranslatedOptions = [];
      this.state.CurrentReplacementQuestion = string.Empty;
      this.state.CurrentReplacementOptions = [];
    }

    try
    {
      var (translatedQuestion, translatedOptions) = await this.TranslateDialogAsync(
              originalQuestion,
              originalOptions,
              sourceLanguage,
              TranslationSurfaceGroup.Dialogue)
          .ConfigureAwait(false);

      if (!this.HasUsableTranslatedDialogPayload(
              originalQuestion,
              originalOptions,
              translatedQuestion,
              translatedOptions,
              sourceLang,
              targetLang))
      {
        lock (this.stateGate)
        {
          if (this.state.ActiveRequestId == requestId)
          {
            this.state.TranslationInFlight = false;
            this.state.LastFailedSourceKey = this.BuildSourceKey(
                originalQuestion,
                originalOptions);
          }
        }

        return new VisibleDialogueRetranslationResult(
            true,
            false,
            surface,
            surfaceName,
            VisibleStorySurfaceText.GetNoUsableTranslationMessage(surface));
      }

      var dialogueTranslationEngine = this.GetDialogueTranslationEngineId();
      var replacementQuestion = this.NormalizeForReplacement(translatedQuestion);
      var replacementOptions = translatedOptions
          .Select(this.NormalizeForReplacement)
          .ToList();
      var selectString = new SelectString(
          originalQuestion,
          sourceLanguage.PersistenceCode,
          JsonConvert.SerializeObject(originalOptions),
          translatedQuestion,
          JsonConvert.SerializeObject(translatedOptions),
          targetLang,
          dialogueTranslationEngine,
          DateTime.Now,
          DateTime.Now);
      var persistenceResult = await this.insertCutSceneSelectStringMessageAsync(
              selectString,
              CancellationToken.None)
          .ConfigureAwait(false);
      var persistenceSucceeded = !persistenceResult.StartsWith(
          "ErrorSavingData:",
          StringComparison.Ordinal) &&
                                 !string.Equals(
                                     persistenceResult,
                                     "No data to save.",
                                     StringComparison.Ordinal);
      var sourceChangedBeforeApply = false;
      lock (this.stateGate)
      {
        sourceChangedBeforeApply = this.state.ActiveRequestId != requestId;
        if (!sourceChangedBeforeApply)
        {
          this.state.CurrentOriginalQuestion = originalQuestion;
          this.state.CurrentOriginalOptions = [.. originalOptions];
          this.state.CurrentTranslatedQuestion = translatedQuestion;
          this.state.CurrentTranslatedOptions = [.. translatedOptions];
          this.state.CurrentReplacementQuestion = replacementQuestion;
          this.state.CurrentReplacementOptions = [.. replacementOptions];
          this.state.TranslationInFlight = false;
          this.state.LastFailedSourceKey = string.Empty;
        }
      }

      if (!sourceChangedBeforeApply)
      {
        this.RecordDiagnosticsSnapshot(
            VisibleStorySurfaceProvenanceKind.FreshLiveTranslation,
            originalQuestion,
            originalOptions,
            translatedQuestion,
            translatedOptions,
            dialogueTranslationEngine);
        this.PublishOverlay();
      }

      if (!persistenceSucceeded)
      {
        return new VisibleDialogueRetranslationResult(
            true,
            false,
            surface,
            surfaceName,
            VisibleStorySurfaceText.GetPersistenceFailedMessage(
                surface,
                persistenceResult));
      }

      if (sourceChangedBeforeApply)
      {
        return new VisibleDialogueRetranslationResult(
            true,
            true,
            surface,
            surfaceName,
            VisibleStorySurfaceText.GetPersistedButVisibleChangedMessage(
                surface));
      }

      return new VisibleDialogueRetranslationResult(
          true,
          true,
          surface,
          surfaceName,
          VisibleStorySurfaceText.GetRetranslatedAndPersistedMessage(surface));
    }
    catch (Exception ex)
    {
      lock (this.stateGate)
      {
        if (this.state.ActiveRequestId == requestId)
        {
          this.state.TranslationInFlight = false;
          this.state.LastFailedSourceKey = this.BuildSourceKey(
              originalQuestion,
              originalOptions);
        }
      }

      PluginRuntimeLog.Error(
          $"[{AddonName}] Error retranslating visible CutSceneSelectString text: {ex}");
      return new VisibleDialogueRetranslationResult(
          true,
          false,
          surface,
          surfaceName,
          VisibleStorySurfaceText.GetRetranslationFailedMessage(surface));
    }
  }

  /// <summary>
  ///     Registers a local delegate for the specified addon event.
  /// </summary>
  /// <param name="evt">The lifecycle event to handle.</param>
  /// <param name="handler">The delegate invoked for that event.</param>
  private void RegisterHandler(
      AddonEvent evt,
      LocalAddonHandlerDelegate handler)
  {
    if (!this.eventHandlers.TryGetValue(evt, out var handlers))
    {
      handlers = [];
      this.eventHandlers[evt] = handlers;
    }

    handlers.Add(handler);
  }

  /// <summary>
  ///     Captures CutSceneSelectString source text early in the lifecycle so a
  ///     translation can be queued before the first draw pass completes.
  /// </summary>
  private unsafe void OnCaptureDialog(AddonEvent type, AddonArgs args)
  {
    if (!this.ShouldHandleCutSceneSelectString(args, out var addon))
    {
      return;
    }

    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage))
    {
      return;
    }

    var textNodes = CutSceneSelectStringNodeResolvers.ResolveReadableTextNodes(addon);
    if (textNodes.Count == 0)
    {
      return;
    }

    if (!this.TryReadDialogSource(
            textNodes,
            out var originalQuestion,
            out var originalOptions))
    {
      this.Trace(
          $"trigger={type} source read failed addon='{args.AddonName}' visibleNodes={textNodes.Count}");
      return;
    }

    this.Trace(
        $"trigger={type} captured source question='{this.Preview(originalQuestion)}' " +
        $"options={originalOptions.Count} overlay={this.ShouldUseOverlay()} " +
        $"swap={this.ShouldSwapTexts()} native={this.ShouldApplyNativeText()}");
    this.syncOverlayBounds(addon);

    var sourceKey = this.BuildSourceKey(originalQuestion, originalOptions);
    if (this.TryGetCachedTranslation(
            originalQuestion,
            originalOptions,
            sourceLanguage,
            out var translatedQuestion,
            out var translatedOptions,
            out var replacementQuestion,
            out var replacementOptions))
    {
      this.Trace(
          $"trigger={type} cache-hit question='{this.Preview(originalQuestion)}' " +
          $"options={originalOptions.Count} translatedOptions={translatedOptions.Count}");
      this.SetResolvedState(
          originalQuestion,
          originalOptions,
          translatedQuestion,
          translatedOptions,
          replacementQuestion,
          replacementOptions);
      this.PublishOverlay();
      return;
    }

    if (this.ShouldUseOverlay())
    {
      this.Trace(
          $"trigger={type} waiting overlay question='{this.Preview(originalQuestion)}' " +
          $"options={originalOptions.Count} swap={this.ShouldSwapTexts()}");
      this.updateOverlay(
          string.Empty,
          string.Join('\n', originalOptions),
          originalQuestion);
    }

    if (this.TryQueueTranslation(sourceKey, originalQuestion, originalOptions, out var requestId))
    {
      this.Trace(
          $"trigger={type} queued translation request={requestId} " +
          $"source='{this.Preview(originalQuestion)}' options={originalOptions.Count}");
      Task.Run(() => this.ResolveTranslationAsync(
          originalQuestion,
          originalOptions,
          requestId,
          sourceLanguage));
    }
  }

  /// <summary>
  ///     Updates the visible CutSceneSelectString addon when translated text
  ///     is available.
  /// </summary>
  private unsafe void OnUpdateVisibleAddon(AddonEvent type, AddonArgs args)
  {
    if (!this.ShouldHandleCutSceneSelectString(args, out var addon))
    {
      return;
    }

    if (!RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(out _))
    {
      return;
    }

    var textNodes = CutSceneSelectStringNodeResolvers.ResolveReadableTextNodes(addon);
    if (textNodes.Count == 0)
    {
      return;
    }

    if (!this.TryReadDialogSource(
            textNodes,
            out var originalQuestion,
            out var originalOptions))
    {
      return;
    }

    this.syncOverlayBounds(addon);

    if (!this.TryGetCurrentResolvedTranslation(
            originalQuestion,
            originalOptions,
            out var translatedQuestion,
            out var translatedOptions,
            out var replacementQuestion,
            out var replacementOptions))
    {
      return;
    }

    if (this.ShouldUseOverlay())
    {
      this.PublishOverlay();
      if (!this.ShouldSwapTexts())
      {
        return;
      }
    }

    if (!this.ShouldApplyNativeText())
    {
      return;
    }

    this.ApplyNativeTranslation(
        textNodes,
        replacementQuestion,
        replacementOptions);
  }

  /// <summary>
  ///     Clears the in-memory CutSceneSelectString state when the addon hides or is finalized.
  /// </summary>
  private void OnResetState(AddonEvent type, AddonArgs args)
  {
    lock (this.stateGate)
    {
      this.state = new DialogState();
    }

    VisibleStorySurfaceDiagnosticsStore.Clear(
        VisibleStorySurfaceKind.CutSceneSelectString);
    this.clearOverlay();
  }

  /// <summary>
  ///     Reads the current question/title and option list from the live addon tree.
  /// </summary>
  private unsafe bool TryReadDialogSource(
      IReadOnlyList<nint> textNodes,
      out string originalQuestion,
      out List<string> originalOptions)
  {
    originalQuestion = string.Empty;
    originalOptions = [];

    if (textNodes.Count == 0)
    {
      return false;
    }

    originalQuestion = CutSceneSelectStringNodeResolvers.ReadTextNode((AtkTextNode*)textNodes[0]);
    if (string.IsNullOrWhiteSpace(originalQuestion))
    {
      return false;
    }

    for (var i = 1; i < textNodes.Count; i++)
    {
      var optionText = CutSceneSelectStringNodeResolvers.ReadTextNode((AtkTextNode*)textNodes[i]);
      if (string.IsNullOrWhiteSpace(optionText))
      {
        continue;
      }

      originalOptions.Add(optionText);
    }

    return true;
  }

  /// <summary>
  ///     Resolves a CutSceneSelectString translation without blocking the game UI.
  /// </summary>
  /// <param name="originalQuestion">The original dialog question.</param>
  /// <param name="originalOptions">The original dialog options.</param>
  /// <param name="requestId">The active request identifier.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <returns>A task that completes after the translation attempt.</returns>
  private async Task ResolveTranslationAsync(
      string originalQuestion,
      List<string> originalOptions,
      int requestId,
      SourceClientLanguage sourceLanguage)
  {
    var sourceLang = sourceLanguage.ProviderCode;
    var targetLang = LangDict[LanguageInt].Code;
    string translatedQuestion;
    List<string> translatedOptions;

    var lookup = await this.findCutSceneSelectStringMessageAsync(
        this.BuildLookupSelectString(
            originalQuestion,
            originalOptions,
            sourceLanguage),
        CancellationToken.None).ConfigureAwait(false);
    if (lookup != null &&
        !string.IsNullOrWhiteSpace(lookup.TranslatedSelectString))
    {
      var storedQuestion = lookup.TranslatedSelectString!;
      var storedOptions = this.DeserializeOptions(lookup.TranslatedOptionsAsText);
      var storedReplacementQuestion = this.NormalizeForReplacement(storedQuestion);
      var storedReplacementOptions = storedOptions
          .Select(this.NormalizeForReplacement)
          .ToList();
      lock (this.stateGate)
      {
        if (this.state.ActiveRequestId != requestId)
        {
          return;
        }

        this.SetResolvedState(
            originalQuestion,
            originalOptions,
            storedQuestion,
            storedOptions,
            storedReplacementQuestion,
            storedReplacementOptions);
        this.state.TranslationInFlight = false;
      }

      this.RecordDiagnosticsSnapshot(
          VisibleStorySurfaceProvenanceKind.DbReuse,
          originalQuestion,
          originalOptions,
          storedQuestion,
          storedOptions,
          lookup.TranslationEngine ?? this.GetDialogueTranslationEngineId());
      this.PublishOverlay();
      return;
    }

    try
    {
      this.Trace(
          $"request={requestId} translating question='{this.Preview(originalQuestion)}' " +
          $"options={originalOptions.Count}");
      (translatedQuestion, translatedOptions) =
          await this.TranslateDialogAsync(
              originalQuestion,
              originalOptions,
              sourceLanguage,
              TranslationSurfaceGroup.Dialogue).ConfigureAwait(false);
    }
    catch (Exception e)
    {
      this.Trace(
          $"request={requestId} translation failed question='{this.Preview(originalQuestion)}' " +
          $"options={originalOptions.Count} error='{e.GetType().Name}: {e.Message}'");
      lock (this.stateGate)
      {
        if (this.state.ActiveRequestId == requestId)
        {
          this.state.TranslationInFlight = false;
          this.state.LastFailedSourceKey = this.BuildSourceKey(originalQuestion, originalOptions);
        }
      }

      return;
    }

    if (!this.HasUsableTranslatedDialogPayload(
            originalQuestion,
            originalOptions,
            translatedQuestion,
            translatedOptions,
            sourceLang,
            targetLang))
    {
      lock (this.stateGate)
      {
        if (this.state.ActiveRequestId == requestId)
        {
          this.state.TranslationInFlight = false;
          this.state.LastFailedSourceKey = this.BuildSourceKey(
              originalQuestion,
              originalOptions);
        }
      }

      return;
    }

    var dialogueTranslationEngine = this.GetDialogueTranslationEngineId();
    var replacementQuestion = this.NormalizeForReplacement(translatedQuestion);
    var replacementOptions = translatedOptions
        .Select(this.NormalizeForReplacement)
        .ToList();

    this.Trace(
        $"request={requestId} translation resolved question='{this.Preview(originalQuestion)}' " +
        $"translatedQuestion='{this.Preview(translatedQuestion)}' translatedOptions={translatedOptions.Count}");

    var selectString = new SelectString(
        originalQuestion,
        sourceLanguage.PersistenceCode,
        JsonConvert.SerializeObject(originalOptions),
        translatedQuestion,
        JsonConvert.SerializeObject(translatedOptions),
        targetLang,
        dialogueTranslationEngine,
        DateTime.Now,
        DateTime.Now);

    try
    {
      await this.insertCutSceneSelectStringMessageAsync(
          selectString,
          CancellationToken.None);
      this.Trace(
          $"request={requestId} translation stored question='{this.Preview(originalQuestion)}' " +
          $"options={originalOptions.Count}");
    }
    catch (Exception e)
    {
      this.Trace(
          $"request={requestId} translation store failed question='{this.Preview(originalQuestion)}' " +
          $"error='{e.GetType().Name}: {e.Message}'");
    }

    lock (this.stateGate)
    {
      if (this.state.ActiveRequestId != requestId)
      {
        return;
      }

      this.state.CurrentOriginalQuestion = originalQuestion;
      this.state.CurrentOriginalOptions = [.. originalOptions];
      this.state.CurrentTranslatedQuestion = translatedQuestion;
      this.state.CurrentTranslatedOptions = [.. translatedOptions];
      this.state.CurrentReplacementQuestion = replacementQuestion;
      this.state.CurrentReplacementOptions = [.. replacementOptions];
      this.state.TranslationInFlight = false;
      this.state.LastFailedSourceKey = string.Empty;
    }

    this.RecordDiagnosticsSnapshot(
        VisibleStorySurfaceProvenanceKind.FreshLiveTranslation,
        originalQuestion,
        originalOptions,
        translatedQuestion,
        translatedOptions,
        dialogueTranslationEngine);
  }

  /// <summary>
  ///     Translates the question and all options in a single batched request
  ///     when possible, falling back to per-item translation if the batch
  ///     parsing fails.
  /// </summary>
  /// <param name="originalQuestion">The original dialog question.</param>
  /// <param name="originalOptions">The original dialog options.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <returns>The translated question and options.</returns>
  private async Task<(string TranslatedQuestion, List<string> TranslatedOptions)>
      TranslateDialogAsync(
          string originalQuestion,
          IReadOnlyList<string> originalOptions,
          SourceClientLanguage sourceLanguage,
          TranslationSurfaceGroup surfaceGroup)
  {
    var sourceLang = sourceLanguage.ProviderCode;
    var targetLang = LangDict[LanguageInt].Code;
    var translatedMap = new Dictionary<int, string>();

    var indexedEntries = new List<(int Index, string Text)>(originalOptions.Count + 1)
    {
      (0, originalQuestion),
    };

    for (var i = 0; i < originalOptions.Count; i++)
    {
      indexedEntries.Add((i + 1, originalOptions[i]));
    }

    foreach (var chunk in BuildIndexedTranslationChunks(indexedEntries))
    {
      var translatedChunk = await this.translationService.TranslateAsync(
          chunk,
          sourceLanguage,
          targetLang,
          surfaceGroup,
          originContext: "CutSceneSelectString/Chunk").ConfigureAwait(false);

      if (string.IsNullOrWhiteSpace(translatedChunk))
      {
        continue;
      }

      foreach (var (index, value) in ParseIndexedTranslationPairs(translatedChunk))
      {
        translatedMap[index] = value;
      }
    }

    if (translatedMap.Count == 0 || !translatedMap.ContainsKey(0))
    {
      return await this.TranslateDialogIndividuallyAsync(
          originalQuestion,
          originalOptions,
          sourceLanguage,
          surfaceGroup).ConfigureAwait(false);
    }

    var translatedQuestion = translatedMap.TryGetValue(0, out var questionText) &&
                             !string.IsNullOrWhiteSpace(questionText)
        ? questionText
        : originalQuestion;

    var translatedOptions = new List<string>(originalOptions.Count);
    for (var i = 0; i < originalOptions.Count; i++)
    {
      var optionIndex = i + 1;
      if (translatedMap.TryGetValue(optionIndex, out var optionText) &&
          !string.IsNullOrWhiteSpace(optionText))
      {
        translatedOptions.Add(optionText);
        continue;
      }

      translatedOptions.Add(originalOptions[i]);
    }

    return (translatedQuestion, translatedOptions);
  }

  /// <summary>
  ///     Falls back to translating each dialog element individually.
  /// </summary>
  /// <param name="originalQuestion">The original dialog question.</param>
  /// <param name="originalOptions">The original dialog options.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <returns>The translated question and options.</returns>
  private async Task<(string TranslatedQuestion, List<string> TranslatedOptions)>
      TranslateDialogIndividuallyAsync(
          string originalQuestion,
          IReadOnlyList<string> originalOptions,
          SourceClientLanguage sourceLanguage,
          TranslationSurfaceGroup surfaceGroup)
  {
    var translatedQuestion = await this.TranslateOrFallbackAsync(
            originalQuestion,
            sourceLanguage,
            surfaceGroup)
        .ConfigureAwait(false);
    var translatedOptions = new List<string>(originalOptions.Count);

    foreach (var option in originalOptions)
    {
      translatedOptions.Add(
          await this.TranslateOrFallbackAsync(
                  option,
                  sourceLanguage,
                  surfaceGroup)
              .ConfigureAwait(false));
    }

    return (translatedQuestion, translatedOptions);
  }

  /// <summary>
  ///     Publishes the currently resolved text to the overlay in the active
  ///     display mode.
  /// </summary>
  private void PublishOverlay()
  {
    string translatedQuestion;
    string translatedOptions;
    string originalQuestion;
    string originalOptions;

    lock (this.stateGate)
    {
      translatedQuestion = this.state.CurrentTranslatedQuestion;
      translatedOptions = string.Join('\n', this.state.CurrentTranslatedOptions);
      originalQuestion = this.state.CurrentOriginalQuestion;
      originalOptions = string.Join('\n', this.state.CurrentOriginalOptions);
    }

    if (!this.ShouldUseOverlay())
    {
      return;
    }

    if (this.ShouldSwapTexts())
    {
      this.updateOverlay(
          originalQuestion,
          originalOptions,
          translatedQuestion);
      return;
    }

    this.updateOverlay(
        translatedQuestion,
        translatedOptions,
        originalQuestion);
  }

  /// <summary>
  ///     Applies the translated question/options back into the visible addon.
  /// </summary>
  private unsafe void ApplyNativeTranslation(
      IReadOnlyList<nint> textNodes,
      string replacementQuestion,
      IReadOnlyList<string> replacementOptions)
  {
    if (textNodes.Count == 0)
    {
      return;
    }

    var questionNode = (AtkTextNode*)textNodes[0];
    var visibleQuestion = CutSceneSelectStringNodeResolvers.ReadTextNode(questionNode);
    var mutated = false;
    if (!this.TextMatches(visibleQuestion, replacementQuestion))
    {
      questionNode->SetText(replacementQuestion);
      mutated = true;
    }

    var optionCount = Math.Min(textNodes.Count - 1, replacementOptions.Count);
    for (var i = 0; i < optionCount; i++)
    {
      var optionNode = (AtkTextNode*)textNodes[i + 1];
      var replacementOption = replacementOptions[i];
      var visibleOption = CutSceneSelectStringNodeResolvers.ReadTextNode(optionNode);
      if (this.TextMatches(visibleOption, replacementOption))
      {
        continue;
      }

      optionNode->SetText(replacementOption);
      mutated = true;
    }

    if (mutated)
    {
      this.Trace(
          $"native apply question='{this.Preview(replacementQuestion)}' options={replacementOptions.Count}");
    }
  }

  /// <summary>
  ///     Tries to get the current resolved translation for the currently visible source.
  /// </summary>
  private bool TryGetCurrentResolvedTranslation(
      string originalQuestion,
      List<string> originalOptions,
      out string translatedQuestion,
      out List<string> translatedOptions,
      out string replacementQuestion,
      out List<string> replacementOptions)
  {
    lock (this.stateGate)
    {
      if (this.state.CurrentOriginalQuestion != originalQuestion ||
          !this.OptionsMatch(this.state.CurrentOriginalOptions, originalOptions) ||
          string.IsNullOrWhiteSpace(this.state.CurrentTranslatedQuestion))
      {
        translatedQuestion = string.Empty;
        translatedOptions = [];
        replacementQuestion = string.Empty;
        replacementOptions = [];
        return false;
      }

      translatedQuestion = this.state.CurrentTranslatedQuestion;
      translatedOptions = [.. this.state.CurrentTranslatedOptions];
      replacementQuestion = this.state.CurrentReplacementQuestion;
      replacementOptions = [.. this.state.CurrentReplacementOptions];
      return true;
    }
  }

  /// <summary>
  ///     Tries to use a cached translation already held in memory.
  /// </summary>
  /// <param name="originalQuestion">The original dialog question.</param>
  /// <param name="originalOptions">The original dialog options.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="translatedQuestion">Receives the translated question.</param>
  /// <param name="translatedOptions">Receives the translated options.</param>
  /// <param name="replacementQuestion">Receives the replacement question.</param>
  /// <param name="replacementOptions">Receives the replacement options.</param>
  /// <returns>Whether a cached translation was found.</returns>
  private bool TryGetCachedTranslation(
      string originalQuestion,
      List<string> originalOptions,
      SourceClientLanguage sourceLanguage,
      out string translatedQuestion,
      out List<string> translatedOptions,
      out string replacementQuestion,
      out List<string> replacementOptions)
  {
    translatedQuestion = string.Empty;
    translatedOptions = [];
    replacementQuestion = string.Empty;
    replacementOptions = [];

    var selectString = this.BuildLookupSelectString(
        originalQuestion,
        originalOptions,
        sourceLanguage);
    var lookup = this.findCutSceneSelectStringMessage(selectString);
    if (lookup == null ||
        string.IsNullOrWhiteSpace(lookup.TranslatedSelectString))
    {
      return false;
    }

    translatedQuestion = lookup.TranslatedSelectString!;
    translatedOptions = this.DeserializeOptions(lookup.TranslatedOptionsAsText);
    replacementQuestion = this.NormalizeForReplacement(translatedQuestion);
    replacementOptions = translatedOptions
        .Select(this.NormalizeForReplacement)
        .ToList();

    this.Trace(
        $"cache-hit question='{this.Preview(originalQuestion)}' options={originalOptions.Count} " +
        $"translatedOptions={translatedOptions.Count}");

    this.SetResolvedState(
        originalQuestion,
        originalOptions,
        translatedQuestion,
        translatedOptions,
        replacementQuestion,
        replacementOptions);
    this.RecordDiagnosticsSnapshot(
        VisibleStorySurfaceProvenanceKind.DbReuse,
        originalQuestion,
        originalOptions,
        translatedQuestion,
        translatedOptions,
        lookup.TranslationEngine ?? this.GetDialogueTranslationEngineId());
    return true;
  }

  /// <summary>
  ///     Queues a translation request if the same source is not already in
  ///     flight.
  /// </summary>
  private bool TryQueueTranslation(
      string sourceKey,
      string originalQuestion,
      List<string> originalOptions,
      out int requestId)
  {
    lock (this.stateGate)
    {
      if (this.state.TranslationInFlight ||
          this.state.LastFailedSourceKey == sourceKey)
      {
        this.Trace(
            $"queue skipped source='{this.Preview(originalQuestion)}' inFlight={this.state.TranslationInFlight} " +
            $"lastFailed={this.state.LastFailedSourceKey == sourceKey}");
        requestId = this.state.ActiveRequestId;
        return false;
      }

      this.state.ActiveRequestId++;
      requestId = this.state.ActiveRequestId;
      this.state.CurrentOriginalQuestion = originalQuestion;
      this.state.CurrentOriginalOptions = [.. originalOptions];
      this.state.CurrentTranslatedQuestion = string.Empty;
      this.state.CurrentTranslatedOptions = [];
      this.state.CurrentReplacementQuestion = string.Empty;
      this.state.CurrentReplacementOptions = [];
      this.state.TranslationInFlight = true;
      this.state.LastFailedSourceKey = string.Empty;
      return true;
    }
  }

  /// <summary>
  ///     Builds a stable source key for the current question and option list so
  ///     we can suppress duplicate retries for the same visible dialog.
  /// </summary>
  private string BuildSourceKey(
      string originalQuestion,
      IReadOnlyList<string> originalOptions)
  {
    var keyParts = new List<string>(originalOptions.Count + 1)
    {
      this.NormalizeForComparison(originalQuestion),
    };

    keyParts.AddRange(
        originalOptions.Select(this.NormalizeForComparison));

    return string.Join('\u001F', keyParts);
  }

  /// <summary>
  ///     Updates the in-memory resolved translation state.
  /// </summary>
  private void SetResolvedState(
      string originalQuestion,
      List<string> originalOptions,
      string translatedQuestion,
      List<string> translatedOptions,
      string replacementQuestion,
      List<string> replacementOptions)
  {
    lock (this.stateGate)
    {
      this.state.CurrentOriginalQuestion = originalQuestion;
      this.state.CurrentOriginalOptions = [.. originalOptions];
      this.state.CurrentTranslatedQuestion = translatedQuestion;
      this.state.CurrentTranslatedOptions = [.. translatedOptions];
      this.state.CurrentReplacementQuestion = replacementQuestion;
      this.state.CurrentReplacementOptions = [.. replacementOptions];
      this.state.TranslationInFlight = false;
    }
  }

  /// <summary>
  ///     Builds a database lookup entity for the currently visible question and options.
  /// </summary>
  /// <param name="originalQuestion">The original dialog question.</param>
  /// <param name="originalOptions">The original dialog options.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <returns>The select-string lookup entity.</returns>
  private SelectString BuildLookupSelectString(
      string originalQuestion,
      List<string> originalOptions,
      SourceClientLanguage sourceLanguage)
  {
    return new SelectString(
        originalQuestion,
        sourceLanguage.PersistenceCode,
        JsonConvert.SerializeObject(originalOptions),
        string.Empty,
        string.Empty,
        LangDict[LanguageInt].Code,
        this.config.ChosenTransEngine,
        DateTime.Now,
        DateTime.Now);
  }

  /// <summary>
  ///     Translates a piece of text or falls back to the original text when the
  ///     translation service does not return content.
  /// </summary>
  /// <param name="text">The source text.</param>
  /// <param name="sourceLanguage">The resolved source language.</param>
  /// <param name="surfaceGroup">The translation surface group.</param>
  /// <returns>The translated text or the original fallback.</returns>
  private async Task<string> TranslateOrFallbackAsync(
      string text,
      SourceClientLanguage sourceLanguage,
      TranslationSurfaceGroup surfaceGroup)
  {
    var translatedText = await this.translationService.TranslateAsync(
        text,
        sourceLanguage,
        LangDict[LanguageInt].Code,
        surfaceGroup,
        originContext: "CutSceneSelectString/Text").ConfigureAwait(false);

    return string.IsNullOrWhiteSpace(translatedText) ? text : translatedText;
  }

  /// <summary>
  ///     Determines whether the translated CutSceneSelectString payload
  ///     contains at least one usable translated question or option.
  /// </summary>
  /// <param name="originalQuestion">The original question text.</param>
  /// <param name="originalOptions">The original option payload.</param>
  /// <param name="translatedQuestion">The translated question text.</param>
  /// <param name="translatedOptions">The translated option payload.</param>
  /// <param name="sourceLang">The original language.</param>
  /// <param name="targetLang">The target language.</param>
  /// <returns>
  ///     <see langword="true" /> when at least one translated element is
  ///     usable for persistence; otherwise, <see langword="false" />.
  /// </returns>
  private bool HasUsableTranslatedDialogPayload(
      string originalQuestion,
      IReadOnlyList<string> originalOptions,
      string translatedQuestion,
      IReadOnlyList<string> translatedOptions,
      string sourceLang,
      string targetLang)
  {
    if (TranslationPersistenceGuard.IsUsableDialogueTranslation(
            originalQuestion,
            translatedQuestion,
            sourceLang,
            targetLang))
    {
      return true;
    }

    var optionCount = Math.Min(originalOptions.Count, translatedOptions.Count);
    for (var i = 0; i < optionCount; i++)
    {
      if (TranslationPersistenceGuard.IsUsableDialogueTranslation(
              originalOptions[i],
              translatedOptions[i],
              sourceLang,
              targetLang))
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>
  ///     Records the latest visible CutSceneSelectString provenance snapshot
  ///     for the debugger.
  /// </summary>
  /// <param name="provenance">The provenance label kind to expose.</param>
  /// <param name="originalQuestion">The original question text.</param>
  /// <param name="originalOptions">The original option payload.</param>
  /// <param name="translatedQuestion">The translated question text.</param>
  /// <param name="translatedOptions">The translated option payload.</param>
  /// <param name="effectiveTranslationEngineId">
  /// The effective dialogue translation engine identifier.
  /// </param>
  private void RecordDiagnosticsSnapshot(
      VisibleStorySurfaceProvenanceKind provenance,
      string originalQuestion,
      IReadOnlyList<string> originalOptions,
      string translatedQuestion,
      IReadOnlyList<string> translatedOptions,
      int effectiveTranslationEngineId)
  {
    VisibleStorySurfaceDiagnosticsStore.Record(
        new VisibleStorySurfaceDiagnosticsSnapshot(
            VisibleStorySurfaceKind.CutSceneSelectString,
            provenance,
            VisibleStorySurfaceTableMap.Resolve(
                VisibleStorySurfaceKind.CutSceneSelectString),
            string.Empty,
            originalQuestion,
            string.Join('\n', originalOptions),
            string.Empty,
            translatedQuestion,
            string.Join('\n', translatedOptions),
            false,
            effectiveTranslationEngineId,
            DateTime.UtcNow,
            null,
            null));
  }

  /// <summary>
  ///     Resolves the effective dialogue translation engine identifier.
  /// </summary>
  /// <returns>The effective dialogue translation engine identifier.</returns>
  private int GetDialogueTranslationEngineId()
  {
    return this.translationService.GetEffectiveTranslationEngineId(
        TranslationSurfaceGroup.Dialogue);
  }

  /// <summary>
  ///     Normalizes translated text before native replacement when the active config requests diacritic stripping.
  /// </summary>
  private string NormalizeForReplacement(string text)
  {
    return this.config.RemoveDiacriticsWhenUsingReplacementTalkBTalk
        ? this.normalizeReplacementText(text)
        : text;
  }

  /// <summary>
  ///     Compares two strings after normalizing them for native replacement.
  /// </summary>
  private bool TextMatches(string? left, string? right)
  {
    return string.Equals(
        this.NormalizeForComparison(left),
        this.NormalizeForComparison(right),
        StringComparison.Ordinal);
  }

  /// <summary>
  ///     Normalizes text for comparison against native node values.
  /// </summary>
  private string NormalizeForComparison(string? text)
  {
    if (string.IsNullOrWhiteSpace(text))
    {
      return string.Empty;
    }

    var replacementText = this.NormalizeForReplacement(text);
    return string.Join(
        " ",
        replacementText.Split(
            ['\r', '\n', '\t', ' '],
            StringSplitOptions.RemoveEmptyEntries));
  }

  /// <summary>
  ///     Returns whether the overlay mode is active for CutSceneSelectString.
  /// </summary>
  private bool ShouldUseOverlay()
  {
    return this.config.TranslateCutSceneSelectString &&
           TranslationDisplayModeHelper.UsesOverlayPresentation(
               this.config.CutSceneSelectStringTranslationDisplayMode,
               this.config.OverlayOnlyLanguage);
  }

  /// <summary>
  ///     Returns whether the native addon should be updated with translated text.
  /// </summary>
  private bool ShouldApplyNativeText()
  {
    return TranslationDisplayModeHelper.WritesNativeTranslation(
        this.config.CutSceneSelectStringTranslationDisplayMode,
        this.config.OverlayOnlyLanguage);
  }

  /// <summary>
  ///     Returns whether overlay and native texts are swapped.
  /// </summary>
  private bool ShouldSwapTexts()
  {
    return TranslationDisplayModeHelper.ShowsOriginalOverlayText(
        this.config.CutSceneSelectStringTranslationDisplayMode,
        this.config.OverlayOnlyLanguage);
  }

  /// <summary>
  ///     Determines whether the callback is for the visible CutSceneSelectString addon.
  /// </summary>
  private unsafe bool ShouldHandleCutSceneSelectString(
      AddonArgs args,
      out AtkUnitBase* addon)
  {
    addon = null;
    if (args.AddonName != AddonName || args.Addon.Address == IntPtr.Zero)
    {
      return false;
    }

    addon = (AtkUnitBase*)args.Addon.Address;
    return addon != null && addon->IsVisible;
  }

  /// <summary>
  ///     Compares two ordered option lists.
  /// </summary>
  private bool OptionsMatch(IReadOnlyList<string> left, IReadOnlyList<string> right)
  {
    if (left.Count != right.Count)
    {
      return false;
    }

    for (var i = 0; i < left.Count; i++)
    {
      if (!this.TextMatches(left[i], right[i]))
      {
        return false;
      }
    }

    return true;
  }

  /// <summary>
  ///     Writes a focused debug message for the CutSceneSelectString flow.
  /// </summary>
  /// <param name="message">Message to write.</param>
  private void Trace(string message)
  {
    _ = message;
  }

  /// <summary>
  ///     Produces a compact preview for log messages.
  /// </summary>
  /// <param name="text">Text to preview.</param>
  /// <returns>A compact log-friendly preview string.</returns>
  private string Preview(string? text)
  {
    if (string.IsNullOrWhiteSpace(text))
    {
      return string.Empty;
    }

    var preview = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
    return preview.Length <= 120 ? preview : preview[..120] + "…";
  }

  /// <summary>
  ///     Converts the stored options JSON into a list.
  /// </summary>
  private List<string> DeserializeOptions(string? optionsJson)
  {
    if (string.IsNullOrWhiteSpace(optionsJson))
    {
      return [];
    }

    try
    {
      return JsonConvert.DeserializeObject<List<string>>(optionsJson) ?? [];
    }
    catch
    {
      return [];
    }
  }
}


