// <copyright file="TranslationOverlayDrawer.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.UIOverlays.TextPresentation;
using Echoglossian.UIOverlays.TranslationOverlay;

namespace Echoglossian
{
  public partial class Echoglossian
  {
    private readonly Dictionary<nint, TranslationOverlay> miniTalkBubbleOverlays = new();
    private readonly Dictionary<TranslationOverlay, int> overlayRenderTraceVersions = new();
    private readonly object miniTalkBubbleOverlaysGate = new();
    private readonly object overlayRenderTraceGate = new();

    /// <summary>
    /// Updates an overlay with translated content.
    /// </summary>
    /// <param name="overlay">Overlay to update.</param>
    /// <param name="translatedName">Translated speaker or title.</param>
    /// <param name="translatedText">Translated content.</param>
    /// <param name="originalName">Original speaker or title.</param>
    /// <param name="displaysOriginalSwapText">
    /// Whether the current text is original content displayed in swap mode.
    /// </param>
    /// <param name="richOriginalTextPresentation">
    /// The optional copied original SeString payload for swap presentation.
    /// </param>
    private void UpdateOverlayContent(
        TranslationOverlay overlay,
        string translatedName,
        string translatedText,
        string originalName = "",
        bool displaysOriginalSwapText = false,
        RichOriginalTextPresentation? richOriginalTextPresentation = null)
    {
      if (overlay == null || overlay.IsDisposed)
      {
        return;
      }

      bool hasValidText = !string.IsNullOrWhiteSpace(translatedText);
      var normalizedText = hasValidText
          ? TranslationOverlayTextNormalizationHelper.NormalizeForDisplay(
              translatedText)
          : Resources.WaitingForTranslation;

      if (!this.TryEnterOverlaySemaphore(overlay.NameSemaphore))
      {
        return;
      }

      try
      {
        if (overlay.IsDisposed)
        {
          return;
        }

        var nextOriginalName = originalName ?? string.Empty;
        var nextCurrentName = translatedName ?? string.Empty;
        if (!string.Equals(
                overlay.OriginalName,
                nextOriginalName,
                StringComparison.Ordinal) ||
            !string.Equals(
                overlay.CurrentName,
                nextCurrentName,
                StringComparison.Ordinal))
        {
          overlay.OriginalName = nextOriginalName;
          overlay.CurrentName = nextCurrentName;
          overlay.CurrentNameId++;
        }
      }
      finally
      {
        this.TryReleaseOverlaySemaphore(overlay.NameSemaphore);
      }

      if (!this.TryEnterOverlaySemaphore(overlay.Semaphore))
      {
        return;
      }

      try
      {
        if (overlay.IsDisposed)
        {
          return;
        }

        var textChanged = overlay.TryUpdateCurrentText(normalizedText);
        var presentationChanged =
            overlay.DisplaysOriginalSwapText != displaysOriginalSwapText ||
            !ReferenceEquals(
                overlay.RichOriginalTextPresentation,
                displaysOriginalSwapText
                    ? richOriginalTextPresentation
                    : null);
        var displayChanged = overlay.Display != hasValidText;
        if (presentationChanged)
        {
          overlay.UpdateContentPresentation(
              displaysOriginalSwapText,
              richOriginalTextPresentation);
        }

        overlay.Display = hasValidText;
        if (textChanged || presentationChanged || displayChanged)
        {
          overlay.CurrentTextId++;
        }
      }
      finally
      {
        this.TryReleaseOverlaySemaphore(overlay.Semaphore);
      }
    }

    /// <summary>
    /// Gets or creates the overlay object associated with a MiniTalk bubble.
    /// </summary>
    /// <param name="bubbleKey">Stable key for the visible bubble instance.</param>
    /// <returns>The tracked overlay state for the bubble.</returns>
    private TranslationOverlay GetOrCreateMiniTalkBubbleOverlay(nint bubbleKey)
    {
      lock (this.miniTalkBubbleOverlaysGate)
      {
        if (this.miniTalkBubbleOverlays.TryGetValue(bubbleKey, out var overlay))
        {
          return overlay;
        }

        overlay = new TranslationOverlay();
        this.miniTalkBubbleOverlays[bubbleKey] = overlay;
        return overlay;
      }
    }

    /// <summary>
    /// Clears the overlay visibility and optionally its text.
    /// </summary>
    /// <param name="overlay">Overlay to clear.</param>
    /// <param name="clearText">Whether to clear the translated text.</param>
    private void ClearOverlay(
        TranslationOverlay overlay,
        bool clearText = false)
    {
      if (overlay == null ||
          overlay.IsDisposed ||
          !this.TryEnterOverlaySemaphore(overlay.Semaphore))
      {
        return;
      }

      try
      {
        if (overlay.IsDisposed)
        {
          return;
        }

        overlay.Display = false;
        overlay.ClearRuntimePresentation();

        if (clearText)
        {
          overlay.CurrentText = string.Empty;
          overlay.ClearContentPresentation();
        }
      }
      finally
      {
        this.TryReleaseOverlaySemaphore(overlay.Semaphore);
      }
    }

    /// <summary>
    /// Attempts to enter an overlay semaphore without throwing when the overlay
    /// has already been disposed during plugin unload.
    /// </summary>
    /// <param name="semaphore">The overlay semaphore.</param>
    /// <returns>
    /// <see langword="true" /> when the semaphore was entered successfully;
    /// otherwise, <see langword="false" />.
    /// </returns>
    private bool TryEnterOverlaySemaphore(SemaphoreSlim semaphore)
    {
      try
      {
        semaphore.Wait();
        return true;
      }
      catch (ObjectDisposedException)
      {
        return false;
      }
    }

    /// <summary>
    /// Releases an overlay semaphore without throwing when it has already been
    /// disposed during plugin unload.
    /// </summary>
    /// <param name="semaphore">The overlay semaphore.</param>
    private void TryReleaseOverlaySemaphore(SemaphoreSlim semaphore)
    {
      try
      {
        semaphore.Release();
      }
      catch (ObjectDisposedException)
      {
      }
      catch (SemaphoreFullException)
      {
      }
    }

    /// <summary>
    /// Updates or creates the overlay content for a single MiniTalk bubble.
    /// </summary>
    /// <param name="bubbleKey">Stable key for the visible bubble instance.</param>
    /// <param name="translatedName">Translated speaker or title.</param>
    /// <param name="translatedText">Translated content.</param>
    /// <param name="originalName">Original speaker or title.</param>
    private void UpdateMiniTalkBubbleOverlayContent(
        nint bubbleKey,
        string translatedName,
        string translatedText,
        string originalName = "")
    {
      var overlay = this.GetOrCreateMiniTalkBubbleOverlay(bubbleKey);
      this.UpdateOverlayContent(overlay, translatedName, translatedText, originalName);
    }

    /// <summary>
    /// Clears the overlay state for a single MiniTalk bubble.
    /// </summary>
    /// <param name="bubbleKey">Stable key for the visible bubble instance.</param>
    /// <param name="clearText">Whether to clear the translated text.</param>
    private void ClearMiniTalkBubbleOverlay(
        nint bubbleKey,
        bool clearText = false)
    {
      lock (this.miniTalkBubbleOverlaysGate)
      {
        if (!this.miniTalkBubbleOverlays.TryGetValue(bubbleKey, out var overlay))
        {
          return;
        }

        this.ClearOverlay(overlay, clearText);

        if (clearText)
        {
          this.miniTalkBubbleOverlays.Remove(bubbleKey);
        }
      }
    }

    /// <summary>
    /// Clears and disposes every MiniTalk bubble overlay currently tracked.
    /// </summary>
    private void DisposeMiniTalkBubbleOverlays()
    {
      lock (this.miniTalkBubbleOverlaysGate)
      {
        foreach (var overlay in this.miniTalkBubbleOverlays.Values)
        {
          overlay.Dispose();
        }

        this.miniTalkBubbleOverlays.Clear();
      }
    }

    /// <summary>
    /// Updates the overlay bounds using a live addon instance already available in
    /// the current lifecycle callback.
    /// </summary>
    /// <param name="overlay">Overlay whose bounds should be updated.</param>
    /// <param name="addon">Visible addon providing the current bounds.</param>
    private unsafe void UpdateOverlayBounds(
        TranslationOverlay overlay,
        AtkUnitBase* addon)
    {
      if (addon == null || addon->RootNode == null)
      {
        return;
      }

      overlay.Position = new Vector2(addon->RootNode->X, addon->RootNode->Y);
      overlay.Dimensions = new Vector2(
          addon->RootNode->Width * addon->Scale,
          addon->RootNode->Height * addon->Scale);
    }

    /// <summary>
    /// Updates toast overlay bounds using addon-level coordinates, which are more
    /// stable for transient toast addons than the generic root-node anchoring used
    /// by Talk/BattleTalk overlays.
    /// </summary>
    /// <param name="overlay">Overlay whose bounds should be updated.</param>
    /// <param name="addon">Visible toast addon providing the current bounds.</param>
    private unsafe void UpdateToastOverlayBounds(
        TranslationOverlay overlay,
        AtkUnitBase* addon,
        AtkTextNode* textNode)
    {
      if (addon == null || addon->RootNode == null || textNode == null)
      {
        return;
      }

      var paddingScale = 1.05f;
      var bounds = TranslationOverlayBoundsCalculator.CalculateTextBounds(
          new Vector2(textNode->ScreenX, textNode->ScreenY),
          new Vector2(textNode->GetWidth(), textNode->GetHeight()),
          addon->Scale,
          paddingScale);
      overlay.Position = bounds.Position;
      overlay.Dimensions = bounds.Dimensions;
    }

    /// <summary>
    /// Splits overlay text into individual render lines while preserving empty
    /// lines as spacing markers.
    /// </summary>
    /// <param name="text">The overlay text to split.</param>
    /// <returns>The individual lines to render.</returns>
    private static string[] SplitOverlayTextLines(string text)
    {
      if (string.IsNullOrEmpty(text))
      {
        return [];
      }

      return TranslationOverlayTextNormalizationHelper
          .NormalizeForDisplay(text)
          .Split('\n');
    }

    /// <summary>
    /// Updates the overlay bounds for a single MiniTalk bubble instance.
    /// </summary>
    /// <param name="bubbleKey">Stable key for the visible bubble instance.</param>
    /// <param name="addon">Visible addon providing the current bounds.</param>
    /// <param name="textNode">The visible MiniTalk text node.</param>
    private unsafe void SyncMiniTalkBubbleOverlayBounds(
        nint bubbleKey,
        AtkUnitBase* addon,
        AtkTextNode* textNode)
    {
      if (addon == null || addon->RootNode == null || textNode == null)
      {
        return;
      }

      var overlay = this.GetOrCreateMiniTalkBubbleOverlay(bubbleKey);
      var paddingScale = 1.05f;
      Vector2? visualNodePosition = null;
      Vector2? visualNodeSize = null;

      if (NativeTextNodeLayoutHelper.TryResolveContainerNodes(
              addon,
              textNode,
              out var containerNode,
              out var backgroundNode))
      {
        var visualNode = backgroundNode != null
            ? &backgroundNode->AtkResNode
            : containerNode;
        if (visualNode != null)
        {
          visualNodePosition = new Vector2(visualNode->ScreenX, visualNode->ScreenY);
          visualNodeSize = new Vector2(visualNode->GetWidth(), visualNode->GetHeight());
        }
      }

      var bounds = TranslationOverlayBoundsCalculator.CalculateMiniTalkBounds(
          new Vector2(textNode->ScreenX, textNode->ScreenY),
          new Vector2(textNode->GetWidth(), textNode->GetHeight()),
          addon->Scale,
          paddingScale,
          visualNodePosition,
          visualNodeSize);
      overlay.Position = bounds.Position;
      overlay.Dimensions = bounds.Dimensions;
    }

    /// <summary>
    /// Draws every active MiniTalk bubble overlay instance.
    /// </summary>
    private void DrawMiniTalkBubbleOverlays()
    {
      if (!this.configuration.TranslateMiniTalk ||
          !NativeUI.Helpers.TranslationDisplayModeHelper.UsesOverlayPresentation(
              this.configuration.MiniTalkTranslationDisplayMode,
              this.configuration.OverlayOnlyLanguage))
      {
        return;
      }

      List<TranslationOverlay> snapshot;
      lock (this.miniTalkBubbleOverlaysGate)
      {
        snapshot = this.miniTalkBubbleOverlays.Values.ToList();
      }

      if (snapshot.Count == 0)
      {
        return;
      }

      var config = TranslationWindowConfig.FromConfigForMiniTalk(this.configuration);
      foreach (var overlay in snapshot)
      {
        this.DrawTranslationWindow(overlay, config);
      }
    }

    /// <summary>
    /// Synchronizes overlay bounds to the current addon position on the UI thread.
    /// </summary>
    /// <param name="addonName">Addon name to query.</param>
    /// <param name="overlay">Overlay to update.</param>
    /// <param name="index">Addon index.</param>
    /// <returns>True when the addon exists and is visible.</returns>
    private unsafe bool TrySyncOverlayToAddon(
        string addonName,
        TranslationOverlay overlay,
        int index = 1)
    {
      if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
      {
        this.ClearOverlay(overlay);
        return false;
      }

      var addonPtr = GameGuiInterface.GetAddonByName(addonName, index);
      if (addonPtr.Address == IntPtr.Zero)
      {
        if (FrameworkAccessGuard.TryGetRaptureAtkUnitManager(out var manager))
        {
          foreach (var unit in manager->AllLoadedUnitsList.Entries)
          {
            var unitPtr = unit.Value;
            if (unitPtr == null ||
                !unitPtr->IsReady ||
                !string.Equals(
                    unitPtr->NameString,
                    addonName,
                    StringComparison.Ordinal))
            {
              continue;
            }

            addonPtr = (nint)unitPtr;
            break;
          }
        }
      }

      if (addonPtr.Address == IntPtr.Zero)
      {
        this.ClearOverlay(overlay);
        return false;
      }

      var addon = (AtkUnitBase*)addonPtr.Address;
      if (addon == null || !addon->IsVisible || addon->RootNode == null)
      {
        this.ClearOverlay(overlay);
        return false;
      }

      overlay.Position = new Vector2(addon->RootNode->X, addon->RootNode->Y);
      overlay.Dimensions = new Vector2(
          addon->RootNode->Width * addon->Scale,
          addon->RootNode->Height * addon->Scale);
      return true;
    }

    /// <summary>
    /// Synchronizes toast overlay bounds to the current addon position on the UI
    /// thread using addon-level coordinates instead of root-node local offsets.
    /// </summary>
    /// <param name="addonName">Toast addon name to query.</param>
    /// <param name="overlay">Overlay to update.</param>
    /// <param name="index">Addon index.</param>
    /// <returns>True when the addon exists and is visible.</returns>
    private unsafe bool TrySyncToastOverlayToAddon(
        string addonName,
        TranslationOverlay overlay,
        ResolveToastTextNodeDelegate resolveToastTextNode,
        int index = 1)
    {
      var hasPublishedContent = overlay.Display;

      if (!this.TryResolveToastAddon(addonName, index, out var addon, out var resolvedIndex))
      {
        return hasPublishedContent;
      }

      if (addon == null || !addon->IsVisible || addon->RootNode == null)
      {
        return hasPublishedContent;
      }

      var textNode = resolveToastTextNode(addon);
      if (textNode == null || textNode->NodeText.IsEmpty)
      {
        return hasPublishedContent;
      }

      this.UpdateToastOverlayBounds(overlay, addon, textNode);
      // PluginRuntimeLog.Debug(
      //     $"Synced toast overlay '{addonName}' index={resolvedIndex} at ({overlay.Position.X:0.##}, {overlay.Position.Y:0.##}) " +
      //     $"size ({overlay.Dimensions.X:0.##} x {overlay.Dimensions.Y:0.##})");
      return true;
    }

    /// <summary>
    /// Resolves a toast addon by name, preferring the requested index and falling
    /// back to the first loaded matching instance when the requested index is not
    /// present.
    /// </summary>
    /// <param name="addonName">Toast addon name to query.</param>
    /// <param name="index">Preferred addon index.</param>
    /// <param name="addon">Receives the resolved addon pointer.</param>
    /// <param name="resolvedIndex">Receives the resolved addon index.</param>
    /// <returns>True when a live addon instance was found.</returns>
    private unsafe bool TryResolveToastAddon(
        string addonName,
        int index,
        out AtkUnitBase* addon,
        out int resolvedIndex)
    {
      addon = null;
      resolvedIndex = index;

      if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
      {
        return false;
      }

      var addonPtr = GameGuiInterface.GetAddonByName(addonName, index);
      if (addonPtr.Address != IntPtr.Zero)
      {
        addon = (AtkUnitBase*)addonPtr.Address;
        resolvedIndex = index;
        return true;
      }

      if (!FrameworkAccessGuard.TryGetRaptureAtkUnitManager(out var manager))
      {
        return false;
      }

      var matchIndex = 0;
      foreach (var unit in manager->AllLoadedUnitsList.Entries)
      {
        var unitPtr = unit.Value;
        if (unitPtr == null || !unitPtr->IsReady)
        {
          continue;
        }

        if (!string.Equals(unitPtr->NameString, addonName, StringComparison.Ordinal))
        {
          continue;
        }

        if (matchIndex++ != index)
        {
          continue;
        }

        addon = unitPtr;
        resolvedIndex = index;
        // PluginRuntimeLog.Debug(
        //     $"Toast overlay resolved '{addonName}' requestedIndex={index} using fallback loaded unit");
        return true;
      }

      matchIndex = 0;
      foreach (var unit in manager->AllLoadedUnitsList.Entries)
      {
        var unitPtr = unit.Value;
        if (unitPtr == null || !unitPtr->IsReady)
        {
          continue;
        }

        if (!string.Equals(unitPtr->NameString, addonName, StringComparison.Ordinal))
        {
          continue;
        }

        addon = unitPtr;
        resolvedIndex = matchIndex;
        // PluginRuntimeLog.Debug(
        //     $"Toast overlay resolved '{addonName}' requestedIndex={index} using first available matching unit");
        return true;
      }

      return false;
    }

    /// <summary>
    /// Synchronizes the quest toast overlay to a stable top-center viewport anchor.
    /// Quest toasts do not currently expose a dedicated addon path in the new
    /// runtime, so the overlay uses a predictable screen anchor plus per-type
    /// position correction.
    /// </summary>
    /// <returns>
    /// <see langword="true" /> when the quest toast overlay currently has visible
    /// content; otherwise, <see langword="false" />.
    /// </returns>
    private bool TrySyncQuestToastOverlayToViewport()
    {
      this.questToastOverlay.Semaphore.Wait();
      var shouldDisplay = this.questToastOverlay.Display;
      this.questToastOverlay.Semaphore.Release();

      if (!shouldDisplay)
      {
        return false;
      }

      var viewport = ImGui.GetMainViewport();
      var questToastPosition = this.questToastRuntime.GetCurrentQuestToastPosition();
      var positionX = questToastPosition switch
      {
        QuestToastPosition.Left => viewport.Pos.X + (viewport.Size.X * 0.28f),
        QuestToastPosition.Right => viewport.Pos.X + (viewport.Size.X * 0.72f),
        _ => viewport.Pos.X + (viewport.Size.X * 0.5f),
      };

      this.questToastOverlay.Position = new Vector2(
          positionX,
          viewport.Pos.Y + (viewport.Size.Y * 0.14f));
      this.questToastOverlay.Dimensions = new Vector2(
          viewport.Size.X * 0.35f,
          56f);
      // PluginRuntimeLog.Debug(
      //     $"Synced quest toast overlay at ({this.questToastOverlay.Position.X:0.##}, {this.questToastOverlay.Position.Y:0.##}) " +
      //     $"size ({this.questToastOverlay.Dimensions.X:0.##} x {this.questToastOverlay.Dimensions.Y:0.##})");
      return true;
    }

    /// <summary>
    /// Draws the translation window through the shared renderer.
    /// </summary>
    /// <param name="overlay">Overlay to be drawn.</param>
    /// <param name="config">Overlay configurations.</param>
    /// <param name="customTitle">Custom overlay title.</param>
    private void DrawTranslationWindow(
        TranslationOverlay overlay,
        TranslationWindowConfig config,
        string? customTitle = null)
    {
      var viewport = ImGui.GetMainViewport();
      this.translationOverlayRenderer.Draw(
          new TranslationOverlayRenderRequest(
              overlay,
              config,
              Vector2.Zero,
              viewport.Size,
              overlay.Position,
              overlay.Dimensions,
              IsPreview: false,
              ScaleMultiplier: overlay.RenderScale,
              AlphaMultiplier: overlay.RenderAlpha),
          customTitle);
    }
  }
}
