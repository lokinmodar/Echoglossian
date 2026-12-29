// <copyright file="RichOriginalTextPresentation.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.UIOverlays.TextPresentation;

/// <summary>
/// Holds the plain fallback and an owned copy of a game or checked package
/// <c>SeString</c> for plugin-owned presentation.
/// </summary>
internal sealed class RichOriginalTextPresentation
{
  private readonly byte[] seStringPayloadBytes;

  /// <summary>
  /// Initializes a new instance of the <see cref="RichOriginalTextPresentation" /> class.
  /// </summary>
  /// <param name="plainText">The plain-text fallback displayed when rich rendering is unavailable.</param>
  /// <param name="seStringPayload">The original SeString payload to copy and own.</param>
  public RichOriginalTextPresentation(string plainText, ReadOnlySpan<byte> seStringPayload = default)
  {
    ArgumentNullException.ThrowIfNull(plainText);

    this.PlainText = plainText;
    this.seStringPayloadBytes = seStringPayload.ToArray();
  }

  /// <summary>
  /// Gets the plain-text fallback for this presentation.
  /// </summary>
  public string PlainText { get; }

  /// <summary>Gets whether this is an explicitly supplied package translation instead of a swap original.</summary>
  internal bool IsPackageTranslation { get; private init; }

  /// <summary>Copies a checked display payload, reusing the current presentation on unchanged repaints.</summary>
  internal static RichOriginalTextPresentation ForPackage(
      string text, ReadOnlySpan<byte> payload, RichOriginalTextPresentation? previous = null)
  {
    if (previous is { IsPackageTranslation: true } && previous.PlainText == text &&
        payload.SequenceEqual(previous.seStringPayloadBytes))
    {
      return previous;
    }

    return new RichOriginalTextPresentation(text, payload) { IsPackageTranslation = true };
  }

  /// <summary>Prevents a translation from appearing in swap, or an original from appearing as translated text.</summary>
  internal bool MatchesMode(bool displaysOriginalSwapText) => this.IsPackageTranslation != displaysOriginalSwapText;

  /// <summary>
  /// Gets a value indicating whether an owned SeString payload is available.
  /// </summary>
  public bool HasSeStringPayload => this.seStringPayloadBytes.Length > 0;

  /// <summary>
  /// Gets the owned SeString payload as read-only memory when it is available.
  /// </summary>
  /// <param name="payload">The copied SeString payload.</param>
  /// <returns><see langword="true" /> when a payload is available; otherwise, <see langword="false" />.</returns>
  public bool TryGetSeStringPayload(out ReadOnlyMemory<byte> payload)
  {
    payload = this.seStringPayloadBytes;
    return this.HasSeStringPayload;
  }
}
