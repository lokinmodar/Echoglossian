// <copyright file="NativeFontSelection.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Identifies a system face without relying on its current index in the Windows collection.</summary>
/// <param name="FamilyName">The installed DirectWrite family name.</param>
/// <param name="FaceName">The display name of the installed face.</param>
/// <param name="Weight">The DirectWrite weight.</param>
/// <param name="Stretch">The DirectWrite stretch.</param>
/// <param name="Style">The DirectWrite style.</param>
public sealed record SystemFontSelection(
    string FamilyName,
    string FaceName,
    int Weight,
    int Stretch,
    int Style);

/// <summary>Persists one native font override for one target language.</summary>
/// <param name="LanguageId">The configured target language.</param>
/// <param name="Family">The game's family to replace.</param>
/// <param name="SystemFace">The installed face, when selected from Windows.</param>
/// <param name="FilePath">The absolute path, when selected from a TTF or OTF file.</param>
public sealed record NativeFontSelection(
    int LanguageId,
    FontType Family,
    SystemFontSelection? SystemFace,
    string? FilePath)
{
  /// <summary>Gets the language repertoire for a runtime-only automatic fallback.</summary>
  internal string? GameGlyphFallbackCharacters { get; init; }

  /// <summary>Gets the runtime repertoire for a custom face whose target script needs a bounded atlas.</summary>
  internal string? ReplacementCharacters { get; init; }

#if DEBUG
  /// <summary>Gets whether this request uses the fixed, shaped Hindi Talk sample.</summary>
  internal bool HindiTalkProbe { get; init; }
#endif

  /// <summary>Gets whether the requested repertoire uses the compact atlas packing path.</summary>
  internal bool UsesPackedTextureChannels =>
      IsLargeRepertoire(this.GameGlyphFallbackCharacters ?? this.ReplacementCharacters);

  /// <summary>Gets whether this runtime selection only supplements missing glyphs.</summary>
  internal bool FillMissingGameGlyphs => this.GameGlyphFallbackCharacters != null;

  /// <summary>Distinguishes large syllabary and CJK repertoires from smaller alphabet fallbacks.</summary>
  /// <param name="characters">The selected native text repertoire.</param>
  /// <returns>Whether the repertoire needs the compact atlas packing path.</returns>
  internal static bool IsLargeRepertoire(string? characters) => characters is { Length: > 512 };

  /// <summary>Checks whether a path identifies an accepted local font file.</summary>
  /// <param name="path">The user-selected path.</param>
  /// <returns>Whether the path is fully qualified and has a supported extension.</returns>
  internal static bool IsFontPath(string? path)
  {
    return !string.IsNullOrWhiteSpace(path) &&
           Path.IsPathFullyQualified(path) &&
           (Path.GetExtension(path).Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(path).Equals(".otf", StringComparison.OrdinalIgnoreCase));
  }
}
