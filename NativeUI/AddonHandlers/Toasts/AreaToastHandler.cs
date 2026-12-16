// <copyright file="AreaToastHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;

namespace Echoglossian.NativeUI.AddonHandlers.Toasts;

/// <summary>
///     Handles the "_AreaText" toast runtime inside the new addon-handler model.
/// </summary>
internal sealed class AreaToastHandler : AddonTextToastHandler, IPluginUnloadAwareAddonHandler
{
  private const string AreaToastAddonName = "_AreaText";
  private const uint AreaTextComponentNodeId = 2;
  private nint nativeAreaComponent;
  private NativeTextMutation nativeAreaText;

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

  /// <inheritdoc />
  public void OnPluginUnload()
  {
    this.RestoreTrackedNativeLayoutIfNeeded();
  }

  /// <inheritdoc />
  protected override unsafe NativeTextNodeLayoutSnapshot? ApplyNativeReplacement(
      AtkUnitBase* addon,
      AtkTextNode* textNode,
      string replacementText)
  {
    var owner = addon->GetNodeById(AreaTextComponentNodeId);
    var component = owner == null ? null : owner->GetAsAtkComponentTextNineGrid();
    if (component == null || component->AtkTextNode != textNode || component->ParentNode == null)
    {
      return base.ApplyNativeReplacement(addon, textNode, replacementText);
    }

    var snapshot = NativeTextNodeLayoutHelper.CaptureLayoutSnapshot(textNode);
    this.nativeAreaText = new NativeTextMutation(textNode->NodeText.ToString(), replacementText);
    SetAreaText(component, replacementText);
    this.nativeAreaComponent = (nint)component;
    return snapshot;
  }

  /// <inheritdoc />
  protected override unsafe void TryRestoreNativeLayout(
      NativeTextNodeLayoutSnapshot? layoutSnapshot, string originalText, bool restoreText = true)
  {
    var component = (AtkComponentTextNineGrid*)this.nativeAreaComponent;
    if (component == null)
    {
      base.TryRestoreNativeLayout(layoutSnapshot, originalText, restoreText);
      return;
    }

    this.nativeAreaComponent = 0;
    if (restoreText && layoutSnapshot != null &&
        (nint)component->AtkTextNode == layoutSnapshot.TextNodeAddress &&
        this.nativeAreaText.Owns(component->AtkTextNode->NodeText.ToString()))
    {
      SetAreaText(component, this.nativeAreaText.OriginalText);
    }

    this.nativeAreaText = default;
  }

  /// <summary>Uses the area toast component's native text, background, and anchor layout.</summary>
  /// <param name="component">The live area text component.</param>
  /// <param name="text">The title to display.</param>
  private static unsafe void SetAreaText(AtkComponentTextNineGrid* component, string text)
  {
    component->SetText(text);
    // The generated component overload supplies a temporary UTF-8 buffer.
    component->AtkTextNode->OriginalTextPointer = component->AtkTextNode->NodeText.StringPtr;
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
