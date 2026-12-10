// <copyright file="NativeFontRasterizer.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

using static TerraFX.Interop.DirectX.DWRITE_FONT_SIMULATIONS;
using static TerraFX.Interop.DirectX.DWRITE_GRID_FIT_MODE;
using static TerraFX.Interop.DirectX.DWRITE_MEASURING_MODE;
using static TerraFX.Interop.DirectX.DWRITE_RENDERING_MODE;
using static TerraFX.Interop.DirectX.DWRITE_TEXT_ANTIALIAS_MODE;
using static TerraFX.Interop.DirectX.DWRITE_TEXTURE_TYPE;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
/// Prepares text glyphs from a selected DirectWrite font face.
/// </summary>
internal static unsafe partial class NativeFontRasterizer
{
  /// <summary>
  /// Opens a local font and rasterizes each requested character at one pixel size.
  /// </summary>
  /// <param name="path">Path to the bundled font.</param>
  /// <param name="pixelSize">Size in renderer pixels.</param>
  /// <param name="characters">Distinct characters to rasterize, or null for the ordinary text in the face.</param>
  /// <returns>The measured advance and grayscale coverage of each requested character.</returns>
  internal static Dictionary<Rune, Glyph> Rasterize(
      string path,
      float pixelSize,
      IReadOnlyCollection<Rune>? characters = null)
  {
    return Rasterize(new NativeFontSelection(0, FontType.Axis, null, path), pixelSize, characters);
  }

  /// <summary>Rasterizes the selected face and fills missing text glyphs from an optional fallback.</summary>
  /// <param name="selection">The selected source.</param>
  /// <param name="pixelSize">Size in renderer pixels.</param>
  /// <param name="characters">Specific characters, or null for the ordinary text repertoire of both faces.</param>
  /// <param name="fallbackPath">The bundled fallback file, if fallback is enabled.</param>
  /// <param name="include">An optional filter applied before rasterizing primary glyphs.</param>
  /// <param name="cancellationToken">Cancels rasterization between glyphs.</param>
  /// <returns>The measured advance and grayscale masks.</returns>
  internal static Dictionary<Rune, Glyph> Rasterize(
      NativeFontSelection selection,
      float pixelSize,
      IReadOnlyCollection<Rune>? characters = null,
      string? fallbackPath = null,
      Predicate<Rune>? include = null,
      CancellationToken cancellationToken = default)
  {
#if DEBUG
    if (selection.HindiTalkProbe)
    {
      return RasterizeHindiProbe(selection.FilePath, pixelSize, cancellationToken);
    }
#endif

    cancellationToken.ThrowIfCancellationRequested();
    var factory = SystemFontCatalog.CreateFactory();
    IDWriteFontFace* face = null;
    try
    {
      face = selection.SystemFace is { } installed
          ? SystemFontCatalog.OpenFace(factory, installed)
          : OpenFileFace(factory, selection.FilePath);

      var glyphs = new Dictionary<Rune, Glyph>();
      AddMissingGlyphs(factory, face, pixelSize, characters ?? ReadTextRepertoire(face), glyphs, cancellationToken, include);

      if (fallbackPath != null &&
          (selection.SystemFace != null || !string.Equals(selection.FilePath, fallbackPath, StringComparison.OrdinalIgnoreCase)) &&
          (characters == null || glyphs.Count < characters.Count))
      {
        var fallback = OpenFileFace(factory, fallbackPath);
        try
        {
          AddMissingGlyphs(factory, fallback, pixelSize, characters ?? ReadTextRepertoire(fallback), glyphs, cancellationToken);
        }
        finally
        {
          fallback->Release();
        }
      }

      return glyphs;
    }
    finally
    {
      if (face != null)
      {
        face->Release();
      }

      factory->Release();
    }
  }

  /// <summary>Adds mapped glyphs without replacing any entries already supplied by another face.</summary>
  /// <param name="factory">DirectWrite factory.</param>
  /// <param name="face">The face supplying glyphs.</param>
  /// <param name="pixelSize">Size in renderer pixels.</param>
  /// <param name="characters">The characters to look up.</param>
  /// <param name="glyphs">The collected masks, in source order.</param>
  /// <param name="cancellationToken">Cancels rasterization between glyphs.</param>
  /// <param name="include">An optional filter for requested characters.</param>
  private static void AddMissingGlyphs(
      IDWriteFactory2* factory,
      IDWriteFontFace* face,
      float pixelSize,
      IEnumerable<Rune> characters,
      Dictionary<Rune, Glyph> glyphs,
      CancellationToken cancellationToken,
      Predicate<Rune>? include = null)
  {
    DWRITE_FONT_METRICS metrics;
    face->GetMetrics(&metrics);
    foreach (var character in characters)
    {
      cancellationToken.ThrowIfCancellationRequested();
      if (glyphs.ContainsKey(character) || include?.Invoke(character) == false)
      {
        continue;
      }

      var codePoint = (uint)character.Value;
      ushort glyphIndex;
      Marshal.ThrowExceptionForHR(face->GetGlyphIndices(&codePoint, 1, &glyphIndex));
      if (glyphIndex != 0)
      {
        glyphs.Add(character, RasterizeGlyph(
            factory,
            face,
            glyphIndex,
            pixelSize,
            metrics.designUnitsPerEm));
      }
    }
  }

  /// <summary>Opens a standalone TTF or OTF file.</summary>
  /// <param name="factory">The DirectWrite factory.</param>
  /// <param name="path">The full file path.</param>
  /// <returns>A font face reference owned by the caller.</returns>
  private static IDWriteFontFace* OpenFileFace(IDWriteFactory2* factory, string? path)
  {
    if (!NativeFontSelection.IsFontPath(path) || !File.Exists(path))
    {
      throw new FileNotFoundException("The selected TTF or OTF file is unavailable.");
    }

    IDWriteFontFile* file = null;
    try
    {
      fixed (char* filePath = path)
      {
        Marshal.ThrowExceptionForHR(factory->CreateFontFileReference(filePath, null, &file));
      }

      BOOL supported;
      DWRITE_FONT_FILE_TYPE fileType;
      DWRITE_FONT_FACE_TYPE faceType;
      uint faceCount;
      Marshal.ThrowExceptionForHR(file->Analyze(&supported, &fileType, &faceType, &faceCount));
      if (supported.Value == 0 || faceCount != 1)
      {
        throw new InvalidDataException("The font file must contain one supported DirectWrite face.");
      }

      IDWriteFontFace* face = null;
      Marshal.ThrowExceptionForHR(factory->CreateFontFace(
          faceType,
          1,
          &file,
          0,
          DWRITE_FONT_SIMULATIONS_NONE,
          &face));
      return face;
    }
    finally
    {
      if (file != null)
      {
        file->Release();
      }
    }
  }

  /// <summary>
  /// Reads the face's ordinary text repertoire while leaving symbols and private-use characters to the game.
  /// </summary>
  /// <param name="face">The selected DirectWrite font face.</param>
  /// <returns>The text characters mapped in the font.</returns>
  private static List<Rune> ReadTextRepertoire(IDWriteFontFace* face)
  {
    var id = IID.IID_IDWriteFontFace1;
    IDWriteFontFace1* faceWithRanges = null;
    Marshal.ThrowExceptionForHR(face->QueryInterface(&id, (void**)&faceWithRanges));
    try
    {
      uint count;
      faceWithRanges->GetUnicodeRanges(0, null, &count);
      var ranges = new DWRITE_UNICODE_RANGE[count];
      fixed (DWRITE_UNICODE_RANGE* data = ranges)
      {
        Marshal.ThrowExceptionForHR(faceWithRanges->GetUnicodeRanges(count, data, &count));
      }

      var characters = new List<Rune>();
      foreach (var range in ranges)
      {
        for (var value = range.first; value <= range.last; value++)
        {
          if (Rune.TryCreate((int)value, out var character) &&
              (Rune.IsLetterOrDigit(character) ||
               Rune.IsNumber(character) ||
               Rune.IsPunctuation(character) ||
               Rune.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark
                   or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.SpaceSeparator))
          {
            characters.Add(character);
          }
        }
      }

      return characters;
    }
    finally
    {
      faceWithRanges->Release();
    }
  }

  /// <summary>
  /// Produces one tightly packed alpha mask at the glyph's native baseline.
  /// </summary>
  /// <param name="factory">DirectWrite factory.</param>
  /// <param name="face">Source font face.</param>
  /// <param name="glyphIndex">Source face glyph index.</param>
  /// <param name="pixelSize">Size in renderer pixels.</param>
  /// <param name="designUnitsPerEm">Metrics scale denominator.</param>
  /// <returns>The glyph bounds, advance, and alpha mask.</returns>
  private static Glyph RasterizeGlyph(
      IDWriteFactory2* factory,
      IDWriteFontFace* face,
      ushort glyphIndex,
      float pixelSize,
      ushort designUnitsPerEm)
  {
    DWRITE_GLYPH_METRICS metrics;
    Marshal.ThrowExceptionForHR(face->GetDesignGlyphMetrics(&glyphIndex, 1, &metrics, default));
    var advance = metrics.advanceWidth * pixelSize / designUnitsPerEm;
    var run = new DWRITE_GLYPH_RUN
    {
      fontFace = face,
      fontEmSize = pixelSize,
      glyphCount = 1,
      glyphIndices = &glyphIndex,
      glyphAdvances = &advance,
    };

    return RasterizeGlyphRun(factory, &run, advance);
  }

  /// <summary>Renders the positioned glyphs in a DirectWrite run into a grayscale mask.</summary>
  /// <param name="factory">The DirectWrite factory.</param>
  /// <param name="run">The positioned glyphs and their font face.</param>
  /// <param name="advance">The horizontal advance of the complete run.</param>
  /// <returns>The glyph run bounds, advance, and alpha mask.</returns>
  private static Glyph RasterizeGlyphRun(IDWriteFactory2* factory, DWRITE_GLYPH_RUN* run, float advance)
  {
    IDWriteGlyphRunAnalysis* analysis = null;
    try
    {
      Marshal.ThrowExceptionForHR(factory->CreateGlyphRunAnalysis(
          run,
          null,
          DWRITE_RENDERING_MODE_NATURAL_SYMMETRIC,
          DWRITE_MEASURING_MODE_NATURAL,
          DWRITE_GRID_FIT_MODE_DEFAULT,
          DWRITE_TEXT_ANTIALIAS_MODE_GRAYSCALE,
          0,
          0,
          &analysis));
      RECT bounds;
      Marshal.ThrowExceptionForHR(analysis->GetAlphaTextureBounds(DWRITE_TEXTURE_ALIASED_1x1, &bounds));
      var width = bounds.right - bounds.left;
      var height = bounds.bottom - bounds.top;
      var alpha = new byte[checked(width * height)];
      if (alpha.Length != 0)
      {
        fixed (byte* buffer = alpha)
        {
          Marshal.ThrowExceptionForHR(analysis->CreateAlphaTexture(
              DWRITE_TEXTURE_ALIASED_1x1,
              &bounds,
              buffer,
              (uint)alpha.Length));
        }
      }

      return new Glyph(bounds.left, bounds.top, width, height, advance, alpha);
    }
    finally
    {
      if (analysis != null)
      {
        analysis->Release();
      }
    }
  }

  /// <summary>Stores the mask and its position relative to the baseline.</summary>
  /// <param name="Left">Left edge in pixels.</param>
  /// <param name="Top">Top edge relative to the baseline.</param>
  /// <param name="Width">Mask width in pixels.</param>
  /// <param name="Height">Mask height in pixels.</param>
  /// <param name="Advance">Horizontal advance in pixels.</param>
  /// <param name="Alpha">Tightly packed grayscale coverage.</param>
  internal readonly record struct Glyph(
      int Left,
      int Top,
      int Width,
      int Height,
      float Advance,
      byte[] Alpha);
}
