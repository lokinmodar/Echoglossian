// <copyright file="MapSurfaceStringArrayHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.NativeUI.AddonHandlers.Common;

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

using System.Globalization;

using ValueType = FFXIVClientStructs.FFXIV.Component.GUI.AtkValueType;

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Applies committed sheet-first map translations to AreaMap, MiniMap,
///     Teleport, and TeleportTown without calling persistence or a translation
///     provider from addon lifecycle callbacks.
/// </summary>
internal sealed class MapSurfaceStringArrayHandler : QuestAddonHandlerBase
{
  /// <summary>The full map addon runtime name.</summary>
  internal const string AreaMapAddonName = "AreaMap";

  /// <summary>The MiniMap addon runtime name.</summary>
  internal const string MiniMapAddonName = "_NaviMap";

  /// <summary>The game's historically misspelled TeleportTown addon name.</summary>
  internal const string TeleportTownAddonName = "TelepotTown";

  /// <summary>The world teleport destination-list addon runtime name.</summary>
  internal const string TeleportAddonName = "Teleport";

  private static readonly TimeSpan StablePreDrawRescanInterval =
      TimeSpan.FromSeconds(2);

  private static readonly TimeSpan PreDrawRefreshWindow =
      TimeSpan.FromMilliseconds(100);

  private readonly string addonName;

  private readonly string hoverPrefix;

  private readonly Dictionary<MapSurfaceArraySlotKey, MapSurfaceArrayMutation>
      arrayMutations = [];

  private readonly Dictionary<nint, MapSurfaceTextNodeMutation>
      textNodeMutations = [];

  private readonly Dictionary<int, MapSurfaceAtkValueMutation>
      teleportAtkValueMutations = [];

  private readonly Dictionary<string, HashSet<string>>
      teleportOriginalsByAppliedText = new(StringComparer.Ordinal);

  private MapTextPresentationLookup? presentationLookup;

  private string? presentationLookupSignature;

  private string? lastProcessedSignature;

  private DateTime lastStablePreDrawProcessUtc = DateTime.MinValue;

  private DateTime preDrawRefreshUntilUtc = DateTime.MinValue;

  private long observedTeleportMapCacheRevision = -1;

  private bool teleportPreDrawScanPending;

  private string? lastTeleportAtkValuePayloadSignature;

  private MapSurfaceIdentityScope? cachedTeleportIdentityScope;

  private MapSheetCatalog? cachedTeleportIdentityCatalog;

  private nint cachedTeleportAetheryteListAddress;

  private int cachedTeleportAetheryteCount = -1;

  private MapSurfaceContext cachedTeleportMapContext;

  /// <summary>
  ///     Initializes a new instance of the
  ///     <see cref="MapSurfaceStringArrayHandler" /> class.
  /// </summary>
  /// <param name="addonName">The map-family addon name.</param>
  /// <param name="dependencies">The shared quest-handler dependencies.</param>
  public MapSurfaceStringArrayHandler(
      string addonName,
      QuestAddonHandlerDependencies dependencies)
      : base(dependencies)
  {
    ArgumentException.ThrowIfNullOrWhiteSpace(addonName);

    this.addonName = addonName;
    this.hoverPrefix = $"MapSurface-{addonName}-";
    if (this.IsTeleportWindow)
    {
      this.RegisterHandler(AddonEvent.PreSetup, this.OnMapSurfaceEvent);
    }

    this.RegisterHandler(AddonEvent.PreRefresh, this.OnMapSurfaceEvent);
    this.RegisterHandler(
        AddonEvent.PreRequestedUpdate,
        this.OnMapSurfaceEvent);
    this.RegisterHandler(AddonEvent.PreDraw, this.OnMapSurfacePreDrawEvent);
    this.RegisterHandler(AddonEvent.PreHide, this.OnMapSurfaceCleanupEvent);
    this.RegisterHandler(
        AddonEvent.PreFinalize,
        this.OnMapSurfaceCleanupEvent);
  }

  /// <inheritdoc />
  public override void OnPluginUnload()
  {
    this.ClearMapSurfaceState();
  }

  private bool UsesHoverTooltips =>
      QuestAddonModeHelpers.UsesHoverTooltips(
          this.DisplayMode,
          this.Config.OverlayOnlyLanguage);

  private bool WritesNativeTranslation =>
      QuestAddonModeHelpers.WritesNativeTranslation(
          this.DisplayMode,
          this.Config.OverlayOnlyLanguage);

  private bool HoverShowsOriginal =>
      QuestAddonModeHelpers.ShowsOriginalTooltips(
          this.DisplayMode,
          this.Config.OverlayOnlyLanguage);

  private JournalTranslationDisplayMode DisplayMode =>
      ResolveDisplayMode(this.addonName, this.Config);

  private bool TranslationEnabled =>
      IsTranslationEnabled(this.addonName, this.Config);

  private bool ShouldAllowAggregateHoverTooltip =>
      !string.Equals(
          this.addonName,
          AreaMapAddonName,
          StringComparison.Ordinal);

  private bool ShouldRemoveDiacritics =>
      QuestAddonModeHelpers.ShouldRemoveDiacritics(
          this.DisplayMode,
          this.Config.RemoveDiacriticsWhenUsingReplacementQuest,
          this.Config.OverlayOnlyLanguage);

  private bool IsTeleportWindow =>
      string.Equals(
          this.addonName,
          TeleportAddonName,
          StringComparison.Ordinal);

  private int EffectiveTranslationEngineId =>
      this.TranslationService.GetEffectiveTranslationEngineId(
          TranslationSurfaceGroup.Default);

  /// <summary>Handles map setup and refresh events.</summary>
  /// <param name="type">The addon lifecycle event.</param>
  /// <param name="args">The addon lifecycle arguments.</param>
  private unsafe void OnMapSurfaceEvent(AddonEvent type, AddonArgs args)
  {
    if (!this.IsOwnAddonEvent(args))
    {
      return;
    }

    if (this.IsTeleportWindow)
    {
      if (type is AddonEvent.PreSetup or AddonEvent.PreRefresh)
      {
        this.ProcessTeleportAtkValueEvent(args);
      }

      return;
    }

    this.ProcessMapSurface();
    this.ArmPreDrawRefreshWindow();
  }

  /// <summary>Handles bounded draw-time cache reapplication.</summary>
  /// <param name="type">The addon lifecycle event.</param>
  /// <param name="args">The addon lifecycle arguments.</param>
  private unsafe void OnMapSurfacePreDrawEvent(AddonEvent type, AddonArgs args)
  {
    if (!this.IsOwnAddonEvent(args))
    {
      return;
    }

    if (this.IsTeleportWindow)
    {
      this.ProcessTeleportPreDraw();
      return;
    }

    this.ProcessMapSurface(isPreDraw: true);
  }

  /// <summary>Clears exact plugin-owned state when the addon closes.</summary>
  /// <param name="type">The addon lifecycle event.</param>
  /// <param name="args">The addon lifecycle arguments.</param>
  private void OnMapSurfaceCleanupEvent(AddonEvent type, AddonArgs args)
  {
    if (this.IsOwnAddonEvent(args))
    {
      this.ClearMapSurfaceState();
    }
  }

  /// <summary>
  ///     Applies committed map translations directly to the Teleport lifecycle
  ///     payload instead of traversing the complete addon tree on every native
  ///     refresh.
  /// </summary>
  /// <param name="args">The setup or refresh lifecycle arguments.</param>
  private unsafe void ProcessTeleportAtkValueEvent(AddonArgs args)
  {
    if (!this.TranslationEnabled ||
        this.DisableTranslationAccordingToState() ||
        !TryGetTeleportAtkValuePayload(
            args,
            out var atkValues,
            out var atkValueCount) ||
        !this.TryResolveCurrentPresentationLookup(
            out var lookup,
            out var cacheRevision))
    {
      return;
    }

    this.observedTeleportMapCacheRevision = cacheRevision;
    var payloadHash = default(HashCode);
    payloadHash.Add(atkValueCount);
    var matchedValueCount = 0;
    for (var index = 0U; index < atkValueCount; index++)
    {
      ref var value = ref atkValues[index];
      if (value.Type is not
          (ValueType.String or ValueType.ConstString or ValueType.ManagedString))
      {
        continue;
      }

      var currentText = ReadAtkValueText(in value);
      if (!lookup.TryResolve(currentText, out var pair))
      {
        continue;
      }

      matchedValueCount++;
      payloadHash.Add(index);
      payloadHash.Add(pair.OriginalText, StringComparer.Ordinal);
      if (!this.WritesNativeTranslation)
      {
        continue;
      }

      var translatedText = this.ResolveNativeVisibleMapText(
          pair.TranslatedText);
      var appliedText = FormatStringArrayTranslation(
          currentText,
          translatedText);
      if (!string.Equals(
              MapTextPresentationLookup.NormalizeComparableText(currentText),
              MapTextPresentationLookup.NormalizeComparableText(
                  pair.OriginalText),
              StringComparison.Ordinal) ||
          string.Equals(currentText, appliedText, StringComparison.Ordinal))
      {
        continue;
      }

      value.SetManagedString(appliedText);
      var mutation = new MapSurfaceAtkValueMutation(
          (int)index,
          currentText,
          appliedText,
          pair);
      this.teleportAtkValueMutations[(int)index] = mutation;
      if (!this.teleportOriginalsByAppliedText.TryGetValue(
              appliedText,
              out var originals))
      {
        originals = new HashSet<string>(StringComparer.Ordinal);
        this.teleportOriginalsByAppliedText[appliedText] = originals;
      }

      originals.Add(currentText);
    }

    var payloadSignature = string.Create(
        CultureInfo.InvariantCulture,
        $"{atkValueCount}:{matchedValueCount}:{payloadHash.ToHashCode()}");
    if (this.UsesHoverTooltips &&
        !string.Equals(
            this.lastTeleportAtkValuePayloadSignature,
            payloadSignature,
            StringComparison.Ordinal))
    {
      this.teleportPreDrawScanPending = true;
    }

    this.lastTeleportAtkValuePayloadSignature = payloadSignature;
  }

  /// <summary>
  ///     Performs a Teleport node scan only after a real payload or committed
  ///     map-cache change. Native-only steady-state frames do no tree work.
  /// </summary>
  private unsafe void ProcessTeleportPreDraw()
  {
    if (!this.TranslationEnabled ||
        this.DisableTranslationAccordingToState())
    {
      this.ClearMapSurfaceState();
      return;
    }

    var cacheRevision = ReferenceTextCacheRegistry.MapTexts.Revision;
    if (cacheRevision != this.observedTeleportMapCacheRevision)
    {
      this.observedTeleportMapCacheRevision = cacheRevision;
      this.teleportPreDrawScanPending = true;
    }

    if (!this.teleportPreDrawScanPending)
    {
      return;
    }

    this.teleportPreDrawScanPending = false;
    this.ProcessMapSurface(isPreDraw: true, forcePreDraw: true);
  }

  /// <summary>Resolves one Teleport setup or refresh value buffer.</summary>
  /// <param name="args">The lifecycle arguments.</param>
  /// <param name="atkValues">The native value buffer.</param>
  /// <param name="atkValueCount">The number of values in the buffer.</param>
  /// <returns>True when a non-empty value buffer is available.</returns>
  private static unsafe bool TryGetTeleportAtkValuePayload(
      AddonArgs args,
      out AtkValue* atkValues,
      out uint atkValueCount)
  {
    if (args is AddonSetupArgs setupArgs)
    {
      atkValues = (AtkValue*)setupArgs.AtkValues;
      atkValueCount = setupArgs.AtkValueCount;
    }
    else if (args is AddonRefreshArgs refreshArgs)
    {
      atkValues = (AtkValue*)refreshArgs.AtkValues;
      atkValueCount = refreshArgs.AtkValueCount;
    }
    else
    {
      atkValues = null;
      atkValueCount = 0;
    }

    return atkValues != null && atkValueCount > 0;
  }

  /// <summary>
  ///     Resolves the current immutable Teleport lookup without accessing a
  ///     provider, persistence, or game sheet from the lifecycle callback.
  /// </summary>
  /// <param name="lookup">The committed cache-only presentation lookup.</param>
  /// <param name="cacheRevision">The captured MapText cache revision.</param>
  /// <returns>True when the current map scope is ready for presentation.</returns>
  private bool TryResolveCurrentPresentationLookup(
      out MapTextPresentationLookup lookup,
      out long cacheRevision)
  {
    lookup = null!;
    cacheRevision = ReferenceTextCacheRegistry.MapTexts.Revision;
    if (!FrameworkAccessGuard.IsClientReadyForPlayerScopedFrameworkAccess() ||
        !RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage) ||
        !this.TryResolveMapContext(out var context))
    {
      return false;
    }

    var gameVersion = GetGameVersion();
    if (!MapSheetCatalogRegistry.TryGet(
            sourceLanguage.PersistenceCode,
            gameVersion,
            out var catalog))
    {
      return false;
    }

    var scope = this.CreateReuseScope(sourceLanguage);
    var identityScope = this.ResolveIdentityScope(catalog, context);
    lookup = this.GetOrBuildPresentationLookup(
        catalog,
        context,
        identityScope,
        scope,
        gameVersion,
        cacheRevision);
    return true;
  }

  /// <summary>Resolves context and applies only committed cache pairs.</summary>
  /// <param name="isPreDraw">Whether this pass originated from PreDraw.</param>
  /// <param name="forcePreDraw">
  ///     Whether an explicitly scheduled PreDraw pass must bypass the stable
  ///     rescan interval.
  /// </param>
  private unsafe void ProcessMapSurface(
      bool isPreDraw = false,
      bool forcePreDraw = false)
  {
    if (!this.TranslationEnabled ||
        this.DisableTranslationAccordingToState())
    {
      this.ClearMapSurfaceState();
      return;
    }

    if (!FrameworkAccessGuard.IsClientReadyForPlayerScopedFrameworkAccess() ||
        !RuntimeLanguageHelper.TryResolveCurrentSourceLanguage(
            out var sourceLanguage) ||
        !this.TryGetVisibleAddon(out var addon) ||
        !this.TryResolveMapContext(out var context))
    {
      return;
    }

    var gameVersion = GetGameVersion();
    if (!MapSheetCatalogRegistry.TryGet(
            sourceLanguage.PersistenceCode,
            gameVersion,
            out var catalog))
    {
      this.RestoreOwnedMutations();
      this.RemoveHoverTooltipsByPrefix(this.hoverPrefix);
      return;
    }

    var scope = this.CreateReuseScope(sourceLanguage);
    var identityScope = this.ResolveIdentityScope(catalog, context);
    var cacheRevision = ReferenceTextCacheRegistry.MapTexts.Revision;
    var processingSignature = BuildProcessingSignature(
        context,
        identityScope.Signature,
        scope,
        gameVersion,
        cacheRevision);
    if (isPreDraw &&
        !forcePreDraw &&
        this.ShouldSkipStablePreDraw(processingSignature))
    {
      return;
    }

    var lookup = this.GetOrBuildPresentationLookup(
        catalog,
        context,
        identityScope,
        scope,
        gameVersion,
        cacheRevision);
    if (!this.WritesNativeTranslation)
    {
      this.RestoreOwnedMutations();
    }

    this.RemoveHoverTooltipsByPrefix(this.hoverPrefix);
    var retainedArrayMutations = new HashSet<MapSurfaceArraySlotKey>();
    var retainedTextNodeMutations = new HashSet<nint>();
    var aggregatePairs = new HashSet<MapTextPresentationPair>();
    if (!this.IsTeleportWindow)
    {
      this.ProcessSubscribedStringArrays(
          addon,
          lookup,
          retainedArrayMutations,
          aggregatePairs);
    }
    var registeredTextNodeTooltips = this.ProcessReadableTextNodes(
        addon,
        lookup,
        retainedTextNodeMutations,
        aggregatePairs);

    if (this.WritesNativeTranslation)
    {
      this.RestoreStaleArrayMutations(retainedArrayMutations);
      this.RestoreStaleTextNodeMutations(retainedTextNodeMutations);
    }

    if (this.UsesHoverTooltips &&
        registeredTextNodeTooltips == 0 &&
        this.ShouldAllowAggregateHoverTooltip)
    {
      this.RegisterAggregateHoverTooltip(addon, aggregatePairs);
    }

    this.lastProcessedSignature = processingSignature;
    if (isPreDraw)
    {
      this.lastStablePreDrawProcessUtc = DateTime.UtcNow;
    }
  }

  /// <summary>Gets or rebuilds one context-specific cache lookup.</summary>
  private MapTextPresentationLookup GetOrBuildPresentationLookup(
      MapSheetCatalog catalog,
      MapSurfaceContext context,
      MapSurfaceIdentityScope identityScope,
      TranslationReuseScope scope,
      string? gameVersion,
      long cacheRevision)
  {
    var signature = BuildPresentationLookupSignature(
        context,
        identityScope.Signature,
        scope,
        gameVersion,
        cacheRevision);
    if (this.presentationLookup != null &&
        string.Equals(
            this.presentationLookupSignature,
            signature,
            StringComparison.Ordinal))
    {
      return this.presentationLookup;
    }

    this.presentationLookup = MapTextPresentationLookup.Build(
        catalog,
        identityScope.Identities,
        scope,
        gameVersion);
    this.presentationLookupSignature = signature;
    return this.presentationLookup;
  }

  /// <summary>Applies exact pairs to subscribed string-array values.</summary>
  private unsafe void ProcessSubscribedStringArrays(
      AtkUnitBase* addon,
      MapTextPresentationLookup lookup,
      ISet<MapSurfaceArraySlotKey> retainedMutations,
      ISet<MapTextPresentationPair> aggregatePairs)
  {
    if (!TryGetRaptureAtkModule(out var raptureAtkModule))
    {
      return;
    }

    var arrayHolder = raptureAtkModule->AtkArrayDataHolder;
    for (var arrayIndex = 0;
         arrayIndex < arrayHolder.StringArrayCount;
         arrayIndex++)
    {
      var stringArrayData = arrayHolder.StringArrays[arrayIndex];
      if (!IsUsableSubscribedStringArray(addon, stringArrayData))
      {
        continue;
      }

      for (var slotIndex = 0;
           slotIndex < stringArrayData->Size;
           slotIndex++)
      {
        var currentText = ReadStringArrayValue(stringArrayData, slotIndex);
        var key = new MapSurfaceArraySlotKey(arrayIndex, slotIndex);
        if (this.TryRetainExistingArrayMutation(
                key,
                currentText,
                retainedMutations,
                out var pair))
        {
          aggregatePairs.Add(pair);
          continue;
        }

        if (!lookup.TryResolve(currentText, out pair))
        {
          continue;
        }

        aggregatePairs.Add(pair);
        if (!this.WritesNativeTranslation)
        {
          continue;
        }

        var translatedText = this.ResolveNativeVisibleMapText(
            pair.TranslatedText);
        var appliedText = FormatStringArrayTranslation(
            currentText,
            translatedText);
        if (!string.Equals(
                MapTextPresentationLookup.NormalizeComparableText(
                    currentText),
                MapTextPresentationLookup.NormalizeComparableText(
                    pair.OriginalText),
                StringComparison.Ordinal) ||
            string.Equals(currentText, appliedText, StringComparison.Ordinal))
        {
          continue;
        }

        stringArrayData->SetValue(
            slotIndex,
            appliedText,
            suppressUpdates: true);
        this.arrayMutations[key] = new MapSurfaceArrayMutation(
            key,
            currentText,
            appliedText,
            pair);
        retainedMutations.Add(key);
      }
    }
  }

  /// <summary>Applies exact pairs to visible text nodes.</summary>
  /// <returns>The number of node-specific tooltips registered.</returns>
  private unsafe int ProcessReadableTextNodes(
      AtkUnitBase* addon,
      MapTextPresentationLookup lookup,
      ISet<nint> retainedMutations,
      ISet<MapTextPresentationPair> aggregatePairs)
  {
    var registeredTooltips = 0;
    foreach (var textNodeAddress in
             AddonTextNodeResolvers.ResolveReadableTextNodes(addon))
    {
      var textNode = (AtkTextNode*)textNodeAddress;
      if (textNode == null || !textNode->IsVisible())
      {
        continue;
      }

      var currentText = ReadTextNodeText(textNode);
      var ownsCurrentValue = this.TryRetainOrMoveTextNodeMutation(
          textNodeAddress,
          currentText,
          retainedMutations,
          out var pair);
      if (!ownsCurrentValue && !lookup.TryResolve(currentText, out pair))
      {
        continue;
      }

      aggregatePairs.Add(pair);
      if (this.UsesHoverTooltips)
      {
        this.RegisterTranslatedHoverTooltip(
            $"{this.hoverPrefix}TextNode-{textNodeAddress:X}",
            textNode,
            pair.OriginalText,
            pair.TranslatedText,
            translatedPayloadReady: QuestAddonModeHelpers.CanRenderHoverTooltip(
                this.DisplayMode,
                translatedPayloadReady: true,
                this.Config.OverlayOnlyLanguage),
            swapEnabled: this.HoverShowsOriginal,
            forceEnabled: true,
            denseHitbox: true);
        registeredTooltips++;
      }

      if (!this.WritesNativeTranslation)
      {
        continue;
      }

      if (ownsCurrentValue)
      {
        continue;
      }

      var nativeText = this.ResolveNativeVisibleMapText(pair.TranslatedText);
      if (!string.Equals(
              MapTextPresentationLookup.NormalizeComparableText(currentText),
              MapTextPresentationLookup.NormalizeComparableText(
                  pair.OriginalText),
              StringComparison.Ordinal) ||
          string.Equals(currentText, nativeText, StringComparison.Ordinal))
      {
        continue;
      }

      textNode->NodeText.SetString(nativeText);
      this.textNodeMutations[textNodeAddress] =
          new MapSurfaceTextNodeMutation(
              textNodeAddress,
              currentText,
              nativeText,
              pair);
      retainedMutations.Add(textNodeAddress);
    }

    return registeredTooltips;
  }

  /// <summary>Retains an exact array mutation still owning its value.</summary>
  private bool TryRetainExistingArrayMutation(
      MapSurfaceArraySlotKey key,
      string currentText,
      ISet<MapSurfaceArraySlotKey> retainedMutations,
      out MapTextPresentationPair pair)
  {
    if (!this.arrayMutations.TryGetValue(key, out var mutation) ||
        !string.Equals(
            currentText,
            mutation.AppliedText,
            StringComparison.Ordinal))
    {
      pair = null!;
      return false;
    }

    retainedMutations.Add(key);
    pair = mutation.Pair;
    return true;
  }

  /// <summary>Retains or moves exact text-node mutation ownership.</summary>
  private bool TryRetainOrMoveTextNodeMutation(
      nint textNodeAddress,
      string currentText,
      ISet<nint> retainedMutations,
      out MapTextPresentationPair pair)
  {
    if (this.textNodeMutations.TryGetValue(
            textNodeAddress,
            out var existing) &&
        string.Equals(
            currentText,
            existing.AppliedText,
            StringComparison.Ordinal))
    {
      retainedMutations.Add(textNodeAddress);
      pair = existing.Pair;
      return true;
    }

    MapSurfaceTextNodeMutation? moved = null;
    foreach (var mutation in this.textNodeMutations.Values)
    {
      if (!string.Equals(
              currentText,
              mutation.AppliedText,
              StringComparison.Ordinal))
      {
        continue;
      }

      if (moved != null && moved.Pair != mutation.Pair)
      {
        pair = null!;
        return false;
      }

      moved ??= mutation;
    }

    if (moved == null)
    {
      pair = null!;
      return false;
    }

    this.textNodeMutations[textNodeAddress] = moved with
    {
      TextNodeAddress = textNodeAddress,
    };
    retainedMutations.Add(textNodeAddress);
    pair = moved.Pair;
    return true;
  }

  /// <summary>Registers a MiniMap aggregate tooltip when needed.</summary>
  private unsafe void RegisterAggregateHoverTooltip(
      AtkUnitBase* addon,
      IEnumerable<MapTextPresentationPair> pairs)
  {
    var orderedPairs = pairs
        .OrderBy(pair => pair.OriginalText, StringComparer.Ordinal)
        .ToArray();
    if (orderedPairs.Length == 0)
    {
      return;
    }

    this.RegisterTranslatedHoverTooltip(
        $"{this.hoverPrefix}Aggregate",
        addon,
        string.Join(
            Environment.NewLine,
            orderedPairs.Select(pair => pair.OriginalText)),
        string.Join(
            Environment.NewLine,
            orderedPairs.Select(pair => pair.TranslatedText)),
        translatedPayloadReady: QuestAddonModeHelpers.CanRenderHoverTooltip(
            this.DisplayMode,
            translatedPayloadReady: true,
            this.Config.OverlayOnlyLanguage),
        swapEnabled: this.HoverShowsOriginal,
        forceEnabled: true,
        denseHitbox: true);
  }

  /// <summary>Resolves the selected or current map consumer identity.</summary>
  private unsafe bool TryResolveMapContext(out MapSurfaceContext context)
  {
    var currentMapId = (uint)ClientStateInterface.MapId;
    var selectedMapId = 0U;
    try
    {
      var agentMap = AgentMap.Instance();
      if (agentMap != null)
      {
        currentMapId = agentMap->CurrentMapId != 0
            ? agentMap->CurrentMapId
            : currentMapId;
        selectedMapId = agentMap->SelectedMapId;
      }
    }
    catch (InvalidOperationException)
    {
      // Native map state can be unavailable during login or transitions.
    }

    var resolved = ResolveMapContextIds(
        this.addonName,
        selectedMapId,
        currentMapId,
        (uint)ClientStateInterface.MapId,
        ClientStateInterface.TerritoryType);
    context = new MapSurfaceContext(
        resolved.MapId,
        resolved.TerritoryId);
    return context.MapId != 0 || context.TerritoryId != 0;
  }

  /// <summary>
  ///     Resolves pure map-context values for full-map and current-map
  ///     consumers.
  /// </summary>
  /// <param name="addonName">The consuming addon name.</param>
  /// <param name="selectedMapId">The browsed full-map RowId.</param>
  /// <param name="currentMapId">The AgentMap current-map RowId.</param>
  /// <param name="clientMapId">The ClientState fallback map RowId.</param>
  /// <param name="territoryId">The current TerritoryType RowId.</param>
  /// <returns>The consumer-specific map and territory context.</returns>
  internal static (uint MapId, uint TerritoryId) ResolveMapContextIds(
      string addonName,
      uint selectedMapId,
      uint currentMapId,
      uint clientMapId,
      uint territoryId)
  {
    var isAreaMap = string.Equals(
        addonName,
        AreaMapAddonName,
        StringComparison.Ordinal);
    var resolvedCurrentMapId = currentMapId != 0
        ? currentMapId
        : clientMapId;
    return (
        isAreaMap && selectedMapId != 0
            ? selectedMapId
            : resolvedCurrentMapId,
        isAreaMap ? 0U : territoryId);
  }

  /// <summary>Gets whether one map consumer is enabled by configuration.</summary>
  /// <param name="addonName">The consuming addon runtime name.</param>
  /// <param name="config">The active plugin configuration.</param>
  /// <returns>True when the consumer is enabled.</returns>
  internal static bool IsTranslationEnabled(string addonName, Config config)
  {
    ArgumentNullException.ThrowIfNull(config);
    if (string.Equals(
            addonName,
            TeleportTownAddonName,
            StringComparison.Ordinal))
    {
      return config.TranslateAethernetWindow;
    }

    return string.Equals(
        addonName,
        TeleportAddonName,
        StringComparison.Ordinal)
        ? config.TranslateTeleportWindow
        : config.TranslateAreaMap;
  }

  /// <summary>Resolves the configured display mode for one map consumer.</summary>
  /// <param name="addonName">The consuming addon runtime name.</param>
  /// <param name="config">The active plugin configuration.</param>
  /// <returns>The consumer-specific display mode.</returns>
  internal static JournalTranslationDisplayMode ResolveDisplayMode(
      string addonName,
      Config config)
  {
    ArgumentNullException.ThrowIfNull(config);
    if (string.Equals(
            addonName,
            TeleportTownAddonName,
            StringComparison.Ordinal))
    {
      return config.AethernetWindowTranslationDisplayMode;
    }

    return string.Equals(
        addonName,
        TeleportAddonName,
        StringComparison.Ordinal)
        ? config.TeleportWindowTranslationDisplayMode
        : config.AreaMapTranslationDisplayMode;
  }

  /// <summary>
  ///     Resolves the canonical identities visible to the current consumer.
  /// </summary>
  /// <param name="catalog">The active immutable sheet catalog.</param>
  /// <param name="context">The base map and territory context.</param>
  /// <returns>The identities and their native-context signature.</returns>
  private unsafe MapSurfaceIdentityScope ResolveIdentityScope(
      MapSheetCatalog catalog,
      MapSurfaceContext context)
  {
    if (this.IsTeleportWindow &&
        this.TryGetTeleportIdentityScopeKey(
            out var aetheryteListAddress,
            out var aetheryteCount) &&
        ReferenceEquals(this.cachedTeleportIdentityCatalog, catalog) &&
        this.cachedTeleportIdentityScope != null &&
        this.cachedTeleportAetheryteListAddress == aetheryteListAddress &&
        this.cachedTeleportAetheryteCount == aetheryteCount &&
        this.cachedTeleportMapContext == context)
    {
      return this.cachedTeleportIdentityScope;
    }

    var identities = new HashSet<MapTextIdentity>(
        catalog.GetContextIdentities(context.MapId, context.TerritoryId));
    var signatureParts = new List<string>
    {
      $"{context.MapId}:{context.TerritoryId}",
    };
    if (string.Equals(
            this.addonName,
            TeleportTownAddonName,
            StringComparison.Ordinal))
    {
      this.AddTeleportTownIdentityScope(
          catalog,
          identities,
          signatureParts);
    }
    else if (string.Equals(
                 this.addonName,
                 TeleportAddonName,
                 StringComparison.Ordinal))
    {
      this.AddTeleportIdentityScope(catalog, identities, signatureParts);
    }

    var identityScope = CreateIdentityScope(identities, signatureParts);
    if (this.IsTeleportWindow &&
        this.TryGetTeleportIdentityScopeKey(
            out aetheryteListAddress,
            out aetheryteCount))
    {
      this.cachedTeleportIdentityCatalog = catalog;
      this.cachedTeleportIdentityScope = identityScope;
      this.cachedTeleportAetheryteListAddress = aetheryteListAddress;
      this.cachedTeleportAetheryteCount = aetheryteCount;
      this.cachedTeleportMapContext = context;
    }

    return identityScope;
  }

  /// <summary>
  ///     Captures the stable Teleport list address and count used to invalidate
  ///     the cached canonical identity scope without walking every entry.
  /// </summary>
  /// <param name="aetheryteListAddress">The native list address.</param>
  /// <param name="aetheryteCount">The bounded destination count.</param>
  /// <returns>True when the current list is available.</returns>
  private unsafe bool TryGetTeleportIdentityScopeKey(
      out nint aetheryteListAddress,
      out int aetheryteCount)
  {
    aetheryteListAddress = 0;
    aetheryteCount = 0;
    try
    {
      var agent = AgentTeleport.Instance();
      var aetheryteList = agent == null ? null : agent->AetheryteList;
      if (agent == null || aetheryteList == null)
      {
        return false;
      }

      aetheryteListAddress = (nint)aetheryteList;
      aetheryteCount = Math.Min(
          Math.Max(agent->AetheryteCount, 0),
          aetheryteList->Count);
      return true;
    }
    catch (InvalidOperationException)
    {
      return false;
    }
  }

  /// <summary>Adds stable Aethernet entry identities to one scope.</summary>
  /// <param name="catalog">The immutable sheet relation catalog.</param>
  /// <param name="identities">The destination identity set.</param>
  /// <param name="signatureParts">The native context signature parts.</param>
  private unsafe void AddTeleportTownIdentityScope(
      MapSheetCatalog catalog,
      ISet<MapTextIdentity> identities,
      ICollection<string> signatureParts)
  {
    try
    {
      var agent = AgentTelepotTown.Instance();
      var data = agent == null ? null : agent->Data;
      if (data == null)
      {
        return;
      }

      var entries = data->Entries;
      var entryCount = Math.Min((int)data->AetheryteCount, entries.Length);
      signatureParts.Add($"entries:{entryCount}");
      for (var index = 0; index < entryCount; index++)
      {
        var entry = entries[index];
        identities.UnionWith(catalog.GetContextIdentities(
            entry.MapId,
            entry.TerritoryTypeId));
        AddPlaceNameIdentity(identities, entry.PlaceNameId);
        AddPlaceNameIdentity(identities, entry.PlaceNameId2);
        signatureParts.Add(
            $"{entry.AetheryteId}:{entry.MapId}:" +
            $"{entry.TerritoryTypeId}:{entry.PlaceNameId}:" +
            $"{entry.PlaceNameId2}");
      }
    }
    catch (InvalidOperationException)
    {
      // Native teleport data can be unavailable during login or transitions.
    }
  }

  /// <summary>Adds stable world-teleport destination identities to one scope.</summary>
  /// <param name="catalog">The immutable sheet relation catalog.</param>
  /// <param name="identities">The destination identity set.</param>
  /// <param name="signatureParts">The native context signature parts.</param>
  private unsafe void AddTeleportIdentityScope(
      MapSheetCatalog catalog,
      ISet<MapTextIdentity> identities,
      ICollection<string> signatureParts)
  {
    try
    {
      var agent = AgentTeleport.Instance();
      var aetheryteList = agent == null ? null : agent->AetheryteList;
      if (agent == null || aetheryteList == null)
      {
        return;
      }

      var entryCount = Math.Min(
          Math.Max(agent->AetheryteCount, 0),
          aetheryteList->Count);
      var aetheryteIds = new HashSet<uint>();
      foreach (var entry in aetheryteList->AsSpan()[..entryCount])
      {
        if (entry.AetheryteId != 0)
        {
          aetheryteIds.Add(entry.AetheryteId);
        }
      }

      signatureParts.Add($"aetherytes:{aetheryteIds.Count}");
      foreach (var aetheryteId in aetheryteIds.Order())
      {
        identities.UnionWith(catalog.GetAetheryteIdentities(aetheryteId));
        signatureParts.Add(aetheryteId.ToString(CultureInfo.InvariantCulture));
      }
    }
    catch (InvalidOperationException)
    {
      // Native teleport data can be unavailable during login or transitions.
    }
  }

  /// <summary>Adds one direct PlaceName sheet identity when present.</summary>
  /// <param name="identities">The destination identity set.</param>
  /// <param name="placeNameId">The PlaceName RowId.</param>
  private static void AddPlaceNameIdentity(
      ISet<MapTextIdentity> identities,
      uint placeNameId)
  {
    if (placeNameId != 0)
    {
      identities.Add(new MapTextIdentity(
          MapTextSourceKind.PlaceName,
          placeNameId));
    }
  }

  /// <summary>Creates a deterministic identity scope snapshot.</summary>
  /// <param name="identities">The resolved canonical identities.</param>
  /// <param name="signatureParts">The native context signature parts.</param>
  /// <returns>The sorted immutable identity scope.</returns>
  private static MapSurfaceIdentityScope CreateIdentityScope(
      IEnumerable<MapTextIdentity> identities,
      IEnumerable<string> signatureParts)
  {
    return new MapSurfaceIdentityScope(
        identities
            .Distinct()
            .OrderBy(identity => identity.SourceKind)
            .ThenBy(identity => identity.ReferenceId)
            .ToArray(),
        string.Join(';', signatureParts));
  }

  /// <summary>Restores and drops all exact plugin-owned mutations.</summary>
  private void RestoreOwnedMutations()
  {
    this.RestoreTeleportAtkValueMutations();
    this.RestoreStaleArrayMutations(
        new HashSet<MapSurfaceArraySlotKey>());
    this.RestoreStaleTextNodeMutations(new HashSet<nint>());
  }

  /// <summary>
  ///     Restores only Teleport AtkValues and visible node text still equal to
  ///     the exact plugin-applied value.
  /// </summary>
  private unsafe void RestoreTeleportAtkValueMutations()
  {
    if (this.teleportAtkValueMutations.Count == 0 &&
        this.teleportOriginalsByAppliedText.Count == 0)
    {
      return;
    }

    if (this.TryGetVisibleAddon(out var addon))
    {
      if (addon->AtkValues != null)
      {
        foreach (var mutation in this.teleportAtkValueMutations.Values)
        {
          if ((uint)mutation.Index >= addon->AtkValuesCount)
          {
            continue;
          }

          ref var value = ref addon->AtkValues[mutation.Index];
          if (value.Type is not
              (ValueType.String or
               ValueType.ConstString or
               ValueType.ManagedString))
          {
            continue;
          }

          var currentText = ReadAtkValueText(in value);
          var addonAddress = (nint)addon;
          var valueIndex = mutation.Index;
          NativeMutationOwnership.TryRestore(
              currentText,
              mutation.AppliedText,
              mutation.OriginalText,
              restoredText =>
                  ((AtkUnitBase*)addonAddress)->AtkValues[valueIndex]
                  .SetManagedString(restoredText));
        }
      }

      foreach (var textNodeAddress in
               AddonTextNodeResolvers.ResolveReadableTextNodes(addon))
      {
        var textNode = (AtkTextNode*)textNodeAddress;
        if (textNode == null || !textNode->IsVisible())
        {
          continue;
        }

        var currentText = ReadTextNodeText(textNode);
        if (!this.teleportOriginalsByAppliedText.TryGetValue(
                currentText,
                out var originals) ||
            originals.Count != 1)
        {
          continue;
        }

        var originalText = originals.Single();
        NativeMutationOwnership.TryRestore(
            currentText,
            currentText,
            originalText,
            restoredText =>
                ((AtkTextNode*)textNodeAddress)->NodeText.SetString(
                    restoredText));
      }
    }

    this.teleportAtkValueMutations.Clear();
    this.teleportOriginalsByAppliedText.Clear();
  }

  /// <summary>Restores array slots not retained by the current pass.</summary>
  private unsafe void RestoreStaleArrayMutations(
      IReadOnlySet<MapSurfaceArraySlotKey> retainedMutations)
  {
    foreach (var mutation in this.arrayMutations.Values.ToArray())
    {
      if (retainedMutations.Contains(mutation.Key))
      {
        continue;
      }

      if (TryResolveLiveStringArrayByIndex(
              mutation.Key.ArrayIndex,
              out var stringArrayData) &&
          (uint)mutation.Key.SlotIndex < stringArrayData->Size)
      {
        var currentText = ReadStringArrayValue(
            stringArrayData,
            mutation.Key.SlotIndex);
        var arrayAddress = (nint)stringArrayData;
        NativeMutationOwnership.TryRestore(
            currentText,
            mutation.AppliedText,
            mutation.OriginalText,
            restoredText =>
                ((StringArrayData*)arrayAddress)->SetValue(
                    mutation.Key.SlotIndex,
                    restoredText,
                    suppressUpdates: true));
      }

      this.arrayMutations.Remove(mutation.Key);
    }
  }

  /// <summary>Restores text nodes not retained by the current pass.</summary>
  private unsafe void RestoreStaleTextNodeMutations(
      IReadOnlySet<nint> retainedMutations)
  {
    if (this.textNodeMutations.Count == 0)
    {
      return;
    }

    if (!this.TryGetVisibleAddon(out var addon))
    {
      this.textNodeMutations.Clear();
      return;
    }

    foreach (var mutation in this.textNodeMutations.Values.ToArray())
    {
      if (retainedMutations.Contains(mutation.TextNodeAddress))
      {
        continue;
      }

      if (this.TryFindReadableTextNodeByText(
              addon,
              mutation.OriginalText,
              mutation.AppliedText,
              out var textNode))
      {
        var resolvedAddress = (nint)textNode;
        if (!retainedMutations.Contains(resolvedAddress))
        {
          var currentText = ReadTextNodeText(textNode);
          NativeMutationOwnership.TryRestore(
              currentText,
              mutation.AppliedText,
              mutation.OriginalText,
              restoredText =>
                  ((AtkTextNode*)resolvedAddress)->NodeText.SetString(
                      restoredText));
        }
      }

      this.textNodeMutations.Remove(mutation.TextNodeAddress);
    }
  }

  /// <summary>Clears tooltips, lookup state, and mutation ownership.</summary>
  private void ClearMapSurfaceState()
  {
    this.RestoreOwnedMutations();
    this.arrayMutations.Clear();
    this.textNodeMutations.Clear();
    this.teleportAtkValueMutations.Clear();
    this.teleportOriginalsByAppliedText.Clear();
    this.presentationLookup = null;
    this.presentationLookupSignature = null;
    this.lastProcessedSignature = null;
    this.lastStablePreDrawProcessUtc = DateTime.MinValue;
    this.preDrawRefreshUntilUtc = DateTime.MinValue;
    this.observedTeleportMapCacheRevision = -1;
    this.teleportPreDrawScanPending = false;
    this.lastTeleportAtkValuePayloadSignature = null;
    this.cachedTeleportIdentityScope = null;
    this.cachedTeleportIdentityCatalog = null;
    this.cachedTeleportAetheryteListAddress = 0;
    this.cachedTeleportAetheryteCount = -1;
    this.cachedTeleportMapContext = default;
    this.RemoveHoverTooltipsByPrefix(this.hoverPrefix);
  }

  /// <summary>Creates the current in-memory reuse scope.</summary>
  private TranslationReuseScope CreateReuseScope(
      SourceClientLanguage sourceLanguage)
  {
    return new TranslationReuseScope(
        sourceLanguage.PersistenceCode,
        RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
            this.Config.Lang),
        this.EffectiveTranslationEngineId,
        this.Config.TranslateAlreadyTranslatedTexts);
  }

  /// <summary>Builds the context and revision-specific lookup key.</summary>
  private static string BuildPresentationLookupSignature(
      MapSurfaceContext context,
      string identityScopeSignature,
      TranslationReuseScope scope,
      string? gameVersion,
      long cacheRevision)
  {
    return string.Join(
        '\u001F',
        context.MapId,
        context.TerritoryId,
        identityScopeSignature,
        scope.SourceLanguageCode,
        scope.TargetLanguageCode,
        scope.TranslationEngine,
        scope.RequireMatchingEngine,
        gameVersion,
        cacheRevision);
  }

  /// <summary>Builds the lightweight bounded-rescan signature.</summary>
  private static string BuildProcessingSignature(
      MapSurfaceContext context,
      string identityScopeSignature,
      TranslationReuseScope scope,
      string? gameVersion,
      long cacheRevision)
  {
    return BuildPresentationLookupSignature(
        context,
        identityScopeSignature,
        scope,
        gameVersion,
        cacheRevision);
  }

  /// <summary>Gets whether a stable PreDraw pass can skip native scans.</summary>
  private bool ShouldSkipStablePreDraw(string processingSignature)
  {
    var nowUtc = DateTime.UtcNow;
    if (!string.Equals(
            this.lastProcessedSignature,
            processingSignature,
            StringComparison.Ordinal) ||
        nowUtc < this.preDrawRefreshUntilUtc)
    {
      return false;
    }

    return nowUtc - this.lastStablePreDrawProcessUtc <
           StablePreDrawRescanInterval;
  }

  /// <summary>Arms a short native-node refresh window.</summary>
  private void ArmPreDrawRefreshWindow()
  {
    this.preDrawRefreshUntilUtc = DateTime.UtcNow + PreDrawRefreshWindow;
  }

  /// <summary>Resolves the configured native translated value.</summary>
  private string ResolveNativeVisibleMapText(string translatedText)
  {
    return this.ShouldRemoveDiacritics
        ? this.NormalizeQuestText(translatedText)
        : translatedText;
  }

  /// <summary>Preserves the map breadcrumb marker during replacement.</summary>
  private static string FormatStringArrayTranslation(
      string currentText,
      string translatedText)
  {
    var leadingWhitespaceLength = currentText.Length -
                                  currentText.TrimStart().Length;
    var leadingWhitespace = currentText[..leadingWhitespaceLength];
    var trimmed = currentText.TrimStart();
    return trimmed.StartsWith('>')
        ? $"{leadingWhitespace}> {translatedText}"
        : translatedText;
  }

  /// <summary>Resolves the visible addon by name.</summary>
  private unsafe bool TryGetVisibleAddon(out AtkUnitBase* addon)
  {
    addon = null;
    if (!FrameworkAccessGuard.TryGetRaptureAtkUnitManager(out var manager))
    {
      return false;
    }

    addon = manager->GetAddonByName(this.addonName);
    return addon != null && addon->IsVisible;
  }

  /// <summary>Gets whether an event belongs to this handler.</summary>
  private bool IsOwnAddonEvent(AddonArgs args)
  {
    return string.Equals(
        args.AddonName,
        this.addonName,
        StringComparison.Ordinal);
  }

  /// <summary>Resolves the global native string-array holder.</summary>
  private static unsafe bool TryGetRaptureAtkModule(
      out RaptureAtkModule* raptureAtkModule)
  {
    raptureAtkModule = null;
    if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
      return false;
    }

    try
    {
      raptureAtkModule = RaptureAtkModule.Instance();
      return raptureAtkModule != null;
    }
    catch (InvalidOperationException)
    {
      return false;
    }
  }

  /// <summary>Gets whether a string array is subscribed by this addon.</summary>
  private static unsafe bool IsUsableSubscribedStringArray(
      AtkUnitBase* addon,
      StringArrayData* stringArrayData)
  {
    return addon != null &&
           stringArrayData != null &&
           stringArrayData->StringArray != null &&
           stringArrayData->Size > 0 &&
           stringArrayData->SubscribedAddonsCount > 0 &&
           stringArrayData->SubscribedAddons.Contains((byte)addon->Id);
  }

  /// <summary>Resolves a live string array by holder index.</summary>
  private static unsafe bool TryResolveLiveStringArrayByIndex(
      int arrayIndex,
      out StringArrayData* stringArrayData)
  {
    stringArrayData = null;
    if (!TryGetRaptureAtkModule(out var raptureAtkModule))
    {
      return false;
    }

    var arrayHolder = raptureAtkModule->AtkArrayDataHolder;
    if (arrayIndex < 0 || arrayIndex >= arrayHolder.StringArrayCount)
    {
      return false;
    }

    stringArrayData = arrayHolder.StringArrays[arrayIndex];
    return stringArrayData != null &&
           stringArrayData->StringArray != null &&
           stringArrayData->Size > 0;
  }

  /// <summary>Reads one string-array value as plain text.</summary>
  private static unsafe string ReadStringArrayValue(
      StringArrayData* stringArrayData,
      int index)
  {
    try
    {
      return stringArrayData->StringArray[index]
          .AsReadOnlySeStringSpan()
          .ExtractText();
    }
    catch
    {
      return string.Empty;
    }
  }

  /// <summary>Reads one string-compatible AtkValue as plain text.</summary>
  /// <param name="value">The native value to read.</param>
  /// <returns>The extracted visible text, or an empty string.</returns>
  private static unsafe string ReadAtkValueText(in AtkValue value)
  {
    if (value.Type is not
        (ValueType.String or ValueType.ConstString or ValueType.ManagedString) ||
        !value.String.HasValue)
    {
      return string.Empty;
    }

    try
    {
      return MemoryHelper.ReadSeStringAsString(
          out _,
          (nint)value.String.Value);
    }
    catch
    {
      return string.Empty;
    }
  }

  /// <summary>Reads visible plain text from one native text node.</summary>
  private static unsafe string ReadTextNodeText(AtkTextNode* textNode)
  {
    if (textNode == null)
    {
      return string.Empty;
    }

    var currentText = textNode->NodeText.ToString();
    if (!string.IsNullOrWhiteSpace(currentText))
    {
      return currentText;
    }

    try
    {
      return textNode->OriginalTextPointer
          .AsReadOnlySeStringSpan()
          .ExtractText();
    }
    catch
    {
      return string.Empty;
    }
  }

  /// <summary>Identifies one mutated native string-array slot.</summary>
  private readonly record struct MapSurfaceArraySlotKey(
      int ArrayIndex,
      int SlotIndex);

  /// <summary>Tracks one exact string-array mutation.</summary>
  private sealed record MapSurfaceArrayMutation(
      MapSurfaceArraySlotKey Key,
      string OriginalText,
      string AppliedText,
      MapTextPresentationPair Pair);

  /// <summary>Tracks one exact native text-node mutation.</summary>
  private sealed record MapSurfaceTextNodeMutation(
      nint TextNodeAddress,
      string OriginalText,
      string AppliedText,
      MapTextPresentationPair Pair);

  /// <summary>Tracks one exact Teleport lifecycle AtkValue mutation.</summary>
  private sealed record MapSurfaceAtkValueMutation(
      int Index,
      string OriginalText,
      string AppliedText,
      MapTextPresentationPair Pair);

  /// <summary>Holds stable map and territory context identities.</summary>
  private readonly record struct MapSurfaceContext(
      uint MapId,
      uint TerritoryId);

  /// <summary>Holds the canonical identities for one native consumer pass.</summary>
  private sealed record MapSurfaceIdentityScope(
      IReadOnlyList<MapTextIdentity> Identities,
      string Signature);
}
