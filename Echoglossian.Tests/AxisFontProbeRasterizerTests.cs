// <copyright file="AxisFontProbeRasterizerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
using System.Text;
using Echoglossian.NativeUI.Helpers;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
/// Verifies DirectWrite grayscale rasterization using the packaged font.
/// </summary>
public sealed class AxisFontProbeRasterizerTests
{
  private const string Samples =
      "Zażółć gęślą jaźń Yapılandırma, ç, ş, ğ, ı, İ, ö, ü " +
      "Tiếng Việt: Tôi muốn thưởng thức cà phê sữa đá ở phố Nguyễn Huệ.";

  /// <summary>
  /// Confirms that the three samples and their combining marks rasterize at both proof scales.
  /// </summary>
  /// <param name="pixelSize">Renderer size in pixels.</param>
  [Theory]
  [InlineData(14)]
  [InlineData(24)]
  public void Rasterize_BundledFace_CoversSamplesAtTheRequestedSize(int pixelSize)
  {
    var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");
    var sampleText = Samples + Samples.Normalize(NormalizationForm.FormD);
    var characters = sampleText.EnumerateRunes().Distinct().ToArray();

    var glyphs = AxisFontProbeRasterizer.Rasterize(path, pixelSize, characters);

    Assert.Equal(characters.Length, glyphs.Count);
    foreach (var character in characters)
    {
      var glyph = glyphs[character];
      if (character.Value == ' ')
      {
        Assert.Empty(glyph.Alpha);
        Assert.InRange(glyph.Advance, pixelSize * 0.2f, pixelSize * 0.4f);
        continue;
      }

      Assert.Equal(glyph.Width * glyph.Height, glyph.Alpha.Length);
      Assert.Contains(glyph.Alpha, opacity => opacity > 0);
    }

    Assert.Equal(0f, glyphs[new Rune(0x0301)].Advance);
  }

  /// <summary>
  /// Confirms missing characters are represented by the absence of a mask.
  /// </summary>
  [Fact]
  public void Rasterize_UnsupportedCodePoint_OmitsNotdefGlyph()
  {
    var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");
    var unsupported = new Rune(0x10FFFF);

    var glyphs = AxisFontProbeRasterizer.Rasterize(path, 14, [new Rune('A'), unsupported]);

    Assert.Single(glyphs);
    Assert.Contains(new Rune('A'), glyphs.Keys);
    Assert.DoesNotContain(unsupported, glyphs.Keys);
  }
}
#endif
