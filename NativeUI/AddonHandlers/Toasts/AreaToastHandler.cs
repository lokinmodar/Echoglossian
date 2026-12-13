// <copyright file="AreaToastHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Toasts;

/// <summary>
///     Handles the "_AreaText" toast runtime inside the new addon-handler model.
/// </summary>
internal sealed class AreaToastHandler : AddonTextToastHandler
{
  private const string AreaToastAddonName = "_AreaText";

  /// <summary>
  ///     Initializes a new instance of the <see cref="AreaToastHandler" />
  ///     class.
  /// </summary>
  /// <param name="config">The active plugin configuration.</param>
  /// <param name="translationService">
  ///     The shared translation service used only for effective cache identity.
  /// </param>
  /// <param name="updateOverlay">
  ///     Delegate used to publish translated content to the area toast overlay.
  /// </param>
  /// <param name="clearOverlay">
  ///     Delegate used to clear the area toast overlay state.
  /// </param>
  /// <param name="updateOverlayBounds">
  ///     Delegate used to update the area toast overlay bounds from the current
  ///     live addon instance.
  /// </param>
  /// <param name="normalizeReplacementText">
  ///     Delegate used to normalize translated text before native replacement.
  /// </param>
  public unsafe AreaToastHandler(
      Config config,
      TranslationService translationService,
      Action<string, string, string> updateOverlay,
      Action clearOverlay,
      UpdateToastOverlayBoundsDelegate updateOverlayBounds,
      Func<string, string> normalizeReplacementText)
      : this(
          config,
          new MapTextCurrentContextResolver(config, translationService),
          updateOverlay,
          clearOverlay,
          updateOverlayBounds,
          normalizeReplacementText)
  {
  }

  /// <summary>
  ///     Initializes the handler with its current-context MapText resolver.
  /// </summary>
  /// <param name="config">The active plugin configuration.</param>
  /// <param name="resolver">The shared-map-cache presentation resolver.</param>
  /// <param name="updateOverlay">The area-toast overlay publisher.</param>
  /// <param name="clearOverlay">The area-toast overlay clearer.</param>
  /// <param name="updateOverlayBounds">The native addon bounds synchronizer.</param>
  /// <param name="normalizeReplacementText">The native replacement normalizer.</param>
  private unsafe AreaToastHandler(
      Config config,
      MapTextCurrentContextResolver resolver,
      Action<string, string, string> updateOverlay,
      Action clearOverlay,
      UpdateToastOverlayBoundsDelegate updateOverlayBounds,
      Func<string, string> normalizeReplacementText)
      : base(
          config,
          AreaToastAddonName,
          updateOverlay,
          clearOverlay,
          updateOverlayBounds,
          AddonTextNodeResolvers.ResolveAreaTextNode,
          normalizeReplacementText,
          resolver.TryResolve,
          cfg => cfg.TranslateAreaToast,
          cfg => cfg.AreaToastTranslationDisplayMode)
  {
  }
}
