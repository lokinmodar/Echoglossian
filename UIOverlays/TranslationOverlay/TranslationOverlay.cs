// <copyright file="TranslationOverlay.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.UIOverlays.TextPresentation;

namespace Echoglossian.UIOverlays.TranslationOverlay;
internal class TranslationOverlay : IDisposable
{
  private int display;
  private Action? firstDraw;

  private TranslationOverlayRenderContentState renderContentState =
      TranslationOverlayRenderContentState.Empty;

  public bool IsDisposed { get; private set; }

  /// <summary>Gets the one-shot observation associated with the current content before drawing.</summary>
  internal Action? PendingFirstDraw => Volatile.Read(ref this.firstDraw);

  /// <summary>Replaces or cancels the observation when dialogue content changes.</summary>
  internal void TrackFirstDraw(Action? observation)
  {
    Volatile.Write(ref this.firstDraw, observation);
  }

  /// <summary>Consumes only the observation captured before a successful draw of that same content.</summary>
  internal void CompleteFirstDraw(Action observation, bool wasDrawn)
  {
    if (wasDrawn && ReferenceEquals(Interlocked.CompareExchange(ref this.firstDraw, null, observation), observation))
    {
      observation();
    }
  }

  /// <summary>
  /// Gets or sets whether the overlay currently owns displayable content.
  /// </summary>
  public bool Display
  {
    get => Volatile.Read(ref this.display) != 0;
    set => Volatile.Write(ref this.display, value ? 1 : 0);
  }

  /// <summary>
  /// Gets or sets the current overlay text while retaining a normalized render
  /// snapshot until the logical content changes.
  /// </summary>
  public string CurrentText
  {
    get => Volatile.Read(ref this.renderContentState).SourceText;
    set => _ = this.TryUpdateCurrentText(value);
  }

  /// <summary>
  /// Gets or sets the runtime scale multiplier used when rendering the overlay.
  /// </summary>
  public float RenderScale { get; set; } = 1f;

  /// <summary>
  /// Gets or sets the runtime alpha multiplier used when rendering the overlay.
  /// </summary>
  public float RenderAlpha { get; set; } = 1f;

  /// <summary>
  /// Gets whether the current content is original text shown through swap
  /// presentation.
  /// </summary>
  internal bool DisplaysOriginalSwapText =>
      Volatile.Read(ref this.renderContentState).DisplaysOriginalSwapText;

  /// <summary>
  /// Gets the owned rich original-text payload for the current swap content.
  /// </summary>
  internal RichOriginalTextPresentation? RichOriginalTextPresentation =>
      Volatile.Read(ref this.renderContentState).RichOriginalTextPresentation;

  public volatile int CurrentTextId;
  public Vector2 Dimensions = Vector2.Zero;
  public Vector2 ImGuiSize = Vector2.Zero;
  public Vector2 Position = Vector2.Zero;

  public SemaphoreSlim Semaphore { get; }

  public string CurrentName { get; set; } = string.Empty;

  public volatile int CurrentNameId;

  public SemaphoreSlim NameSemaphore { get; }

  public string OriginalName { get; set; } = string.Empty;

  public TranslationOverlay()
  {
    this.Semaphore = new SemaphoreSlim(1, 1);
    this.NameSemaphore = new SemaphoreSlim(1, 1);
  }

  /// <summary>
  /// Atomically updates the optional rich original-text presentation state.
  /// </summary>
  /// <param name="displaysOriginalSwapText">
  /// Whether the overlay displays original content through swap presentation.
  /// </param>
  /// <param name="presentation">The copied original SeString payload, if available.</param>
  internal void UpdateContentPresentation(
      bool displaysOriginalSwapText,
      RichOriginalTextPresentation? presentation)
  {
    var nextPresentation = displaysOriginalSwapText
        ? presentation
        : null;
    while (true)
    {
      var currentState = Volatile.Read(ref this.renderContentState);
      if (currentState.DisplaysOriginalSwapText == displaysOriginalSwapText &&
          ReferenceEquals(
              currentState.RichOriginalTextPresentation,
              nextPresentation))
      {
        return;
      }

      var nextState = currentState with
      {
        DisplaysOriginalSwapText = displaysOriginalSwapText,
        RichOriginalTextPresentation = nextPresentation,
      };
      if (ReferenceEquals(
              Interlocked.CompareExchange(
                  ref this.renderContentState,
                  nextState,
                  currentState),
              currentState))
      {
        return;
      }
    }
  }

  /// <summary>
  /// Atomically clears the retained original swap presentation.
  /// </summary>
  internal void ClearContentPresentation()
  {
    this.UpdateContentPresentation(
        displaysOriginalSwapText: false,
        presentation: null);
  }

  /// <summary>
  /// Updates the runtime scale and alpha modifiers for the overlay presentation.
  /// </summary>
  /// <param name="renderScale">The runtime scale multiplier.</param>
  /// <param name="renderAlpha">The runtime alpha multiplier.</param>
  internal void UpdateRuntimePresentation(
      float renderScale,
      float renderAlpha)
  {
    this.RenderScale = Math.Clamp(renderScale, 0.25f, 3f);
    this.RenderAlpha = Math.Clamp(renderAlpha, 0f, 1f);
  }

  /// <summary>
  /// Clears the runtime scale and alpha modifiers for the overlay presentation.
  /// </summary>
  internal void ClearRuntimePresentation()
  {
    this.RenderScale = 1f;
    this.RenderAlpha = 1f;
  }

  /// <summary>
  /// Updates the logical text and its immutable normalized render state only
  /// when the content actually changed.
  /// </summary>
  /// <param name="value">The next logical overlay text.</param>
  /// <returns><see langword="true" /> when a new render state was published.</returns>
  internal bool TryUpdateCurrentText(string? value)
  {
    var nextText = value ?? string.Empty;
    var currentState = Volatile.Read(ref this.renderContentState);
    if (string.Equals(
            currentState.SourceText,
            nextText,
            StringComparison.Ordinal))
    {
      return false;
    }

    var normalizedText =
        TranslationOverlayTextNormalizationHelper.NormalizeForDisplay(nextText);
    var lines = normalizedText.Length == 0
        ? []
        : normalizedText.Contains('\n')
            ? normalizedText.Split('\n')
            : [normalizedText];
    while (true)
    {
      currentState = Volatile.Read(ref this.renderContentState);
      if (string.Equals(
              currentState.SourceText,
              nextText,
              StringComparison.Ordinal))
      {
        return false;
      }

      var nextState = currentState with
      {
        SourceText = nextText,
        NormalizedText = normalizedText,
        Lines = lines,
      };
      if (ReferenceEquals(
              Interlocked.CompareExchange(
                  ref this.renderContentState,
                  nextState,
                  currentState),
              currentState))
      {
        return true;
      }
    }
  }

  /// <summary>
  /// Captures the immutable content required by one render pass without
  /// synchronously waiting on the publisher.
  /// </summary>
  /// <returns>The current normalized render content.</returns>
  internal TranslationOverlayRenderContentState CaptureRenderContentSnapshot()
  {
    return Volatile.Read(ref this.renderContentState);
  }

  /// <summary>
  /// Tries to read whether this overlay currently owns displayable content
  /// without blocking the UI thread behind a concurrent publication.
  /// </summary>
  /// <param name="display">The captured display state.</param>
  /// <returns>
  /// <see langword="true" /> when the state was captured; otherwise,
  /// <see langword="false" />.
  /// </returns>
  internal bool TryReadDisplay(out bool display)
  {
    if (this.IsDisposed)
    {
      display = false;
      return false;
    }

    display = this.Display;
    return true;
  }

  public void Dispose()
  {
    this.IsDisposed = true;
    this.TrackFirstDraw(null);
    this.Semaphore.Dispose();
    this.NameSemaphore.Dispose();
  }
}

/// <summary>
/// Holds the immutable normalized text state reused across overlay frames.
/// </summary>
/// <param name="SourceText">The logical source assigned by the publisher.</param>
/// <param name="NormalizedText">The display-safe text.</param>
/// <param name="Lines">The normalized logical lines.</param>
/// <param name="DisplaysOriginalSwapText">
/// Whether the state represents original swap content.
/// </param>
/// <param name="RichOriginalTextPresentation">
/// The optional owned rich original-text payload.
/// </param>
internal sealed record TranslationOverlayRenderContentState(
    string SourceText,
    string NormalizedText,
    string[] Lines,
    bool DisplaysOriginalSwapText,
    RichOriginalTextPresentation? RichOriginalTextPresentation)
{
  /// <summary>Gets the shared empty render state.</summary>
  internal static TranslationOverlayRenderContentState Empty { get; } =
      new(
          string.Empty,
          string.Empty,
          [],
          DisplaysOriginalSwapText: false,
          RichOriginalTextPresentation: null);
}
