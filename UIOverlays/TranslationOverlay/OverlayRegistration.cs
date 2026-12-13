// <copyright file="OverlayRegistration.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.UIOverlays.TranslationOverlay;

internal class OverlayRegistration
{
  private readonly TranslationWindowConfig config;

  private readonly Func<TranslationWindowConfig>? configFactory;

  public TranslationOverlay Overlay { get; }

  public TranslationWindowConfig Config =>
      this.configFactory?.Invoke() ?? this.config;

  public Func<string?>? CustomTitleGetter { get; }

  public Func<bool>? IsEnabled { get; }

  public Func<bool>? SyncBeforeDraw { get; }

  /// <summary>
  /// Gets whether synchronization may create displayable content while the
  /// overlay is currently hidden.
  /// </summary>
  public bool SyncWhenHidden { get; }

  public OverlayRegistration(
      TranslationOverlay overlay,
      TranslationWindowConfig config,
      Func<string?>? customTitleGetter = null,
      Func<bool>? isEnabled = null,
      Func<bool>? syncBeforeDraw = null,
      bool syncWhenHidden = false)
  {
    this.Overlay = overlay;
    this.config = config;
    this.CustomTitleGetter = customTitleGetter;
    this.IsEnabled = isEnabled;
    this.SyncBeforeDraw = syncBeforeDraw;
    this.SyncWhenHidden = syncWhenHidden;
  }

  public OverlayRegistration(
      TranslationOverlay overlay,
      Func<TranslationWindowConfig> configFactory,
      Func<string?>? customTitleGetter = null,
      Func<bool>? isEnabled = null,
      Func<bool>? syncBeforeDraw = null,
      bool syncWhenHidden = false)
  {
    this.Overlay = overlay;
    this.config = configFactory();
    this.configFactory = configFactory;
    this.CustomTitleGetter = customTitleGetter;
    this.IsEnabled = isEnabled;
    this.SyncBeforeDraw = syncBeforeDraw;
    this.SyncWhenHidden = syncWhenHidden;
  }

  /// <summary>
  /// Gets whether the current frame needs the registration-specific sync.
  /// </summary>
  /// <param name="isDisplayed">Whether content is already published.</param>
  /// <returns><see langword="true" /> when synchronization is required.</returns>
  internal bool ShouldSynchronizeBeforeDraw(bool isDisplayed)
  {
    return this.SyncBeforeDraw is not null &&
           (isDisplayed || this.SyncWhenHidden);
  }
}
