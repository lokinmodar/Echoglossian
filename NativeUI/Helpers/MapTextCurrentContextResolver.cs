// <copyright file="MapTextCurrentContextResolver.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Resolves committed map translations for the player's current map and
///     territory without querying persistence or invoking a provider.
/// </summary>
internal sealed class MapTextCurrentContextResolver
{
  private readonly Config config;
  private readonly TranslationService translationService;

  private MapTextPresentationLookup? presentationLookup;
  private string? presentationLookupSignature;

  /// <summary>
  ///     Initializes a new instance of the <see cref="MapTextCurrentContextResolver" />
  ///     class.
  /// </summary>
  /// <param name="config">The active plugin configuration.</param>
  /// <param name="translationService">
  ///     The shared translation service used only to resolve the effective engine
  ///     identity for cache lookup.
  /// </param>
  internal MapTextCurrentContextResolver(
      Config config,
      TranslationService translationService)
  {
    this.config = config;
    this.translationService = translationService;
  }

  /// <summary>
  ///     Resolves one visible location name against the committed shared map cache.
  /// </summary>
  /// <param name="visibleText">The text currently visible in the native addon.</param>
  /// <param name="sourceLanguage">The active original client language.</param>
  /// <param name="originalText">The canonical sheet-owned original text.</param>
  /// <param name="translatedText">The committed translated text.</param>
  /// <returns>True when one unambiguous current-context pair was found.</returns>
  internal bool TryResolve(
      string visibleText,
      SourceClientLanguage sourceLanguage,
      out string originalText,
      out string translatedText)
  {
    originalText = string.Empty;
    translatedText = string.Empty;
    if (string.IsNullOrWhiteSpace(visibleText))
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

    var context = ResolveCurrentContext();
    if (context.MapId == 0 && context.TerritoryId == 0)
    {
      return false;
    }

    var scope = new TranslationReuseScope(
        sourceLanguage.PersistenceCode,
        RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(
            this.config.Lang),
        this.translationService.GetEffectiveTranslationEngineId(
            TranslationSurfaceGroup.Default),
        this.config.TranslateAlreadyTranslatedTexts);
    var cacheRevision = ReferenceTextCacheRegistry.MapTexts.Revision;
    var signature = BuildLookupSignature(
        context,
        scope,
        gameVersion,
        cacheRevision);
    if (this.presentationLookup == null ||
        !string.Equals(
            this.presentationLookupSignature,
            signature,
            StringComparison.Ordinal))
    {
      this.presentationLookup = MapTextPresentationLookup.Build(
          catalog,
          catalog.GetContextIdentities(
              context.MapId,
              context.TerritoryId),
          scope,
          gameVersion);
      this.presentationLookupSignature = signature;
    }

    if (!this.presentationLookup.TryResolve(visibleText, out var pair))
    {
      return false;
    }

    originalText = pair.OriginalText;
    translatedText = pair.TranslatedText;
    return true;
  }

  /// <summary>Resolves the current map and territory without reading sheets.</summary>
  /// <returns>The current stable map and territory RowIds.</returns>
  internal static unsafe (uint MapId, uint TerritoryId) ResolveCurrentContext()
  {
    var mapId = (uint)ClientStateInterface.MapId;
    try
    {
      var agentMap = AgentMap.Instance();
      if (agentMap != null && agentMap->CurrentMapId != 0)
      {
        mapId = agentMap->CurrentMapId;
      }
    }
    catch (InvalidOperationException)
    {
      // Native map state can be unavailable during login or transitions.
    }

    return (mapId, ClientStateInterface.TerritoryType);
  }

  /// <summary>Builds the context and revision-specific lookup key.</summary>
  /// <param name="context">The current map and territory RowIds.</param>
  /// <param name="scope">The active translation reuse scope.</param>
  /// <param name="gameVersion">The active game version.</param>
  /// <param name="cacheRevision">The committed MapText cache revision.</param>
  /// <returns>The stable lookup signature.</returns>
  internal static string BuildLookupSignature(
      (uint MapId, uint TerritoryId) context,
      TranslationReuseScope scope,
      string? gameVersion,
      long cacheRevision)
  {
    return string.Join(
        '\u001F',
        context.MapId,
        context.TerritoryId,
        scope.SourceLanguageCode,
        scope.TargetLanguageCode,
        scope.TranslationEngine,
        scope.RequireMatchingEngine,
        gameVersion,
        cacheRevision);
  }
}
