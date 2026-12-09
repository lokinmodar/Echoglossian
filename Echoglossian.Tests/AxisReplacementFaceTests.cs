// <copyright file="AxisReplacementFaceTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text;

using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Validates the replacement glyphs and their native geometry before GPU upload.</summary>
public sealed unsafe class AxisReplacementFaceTests
{
  /// <summary>Verifies the replacement renders ordinary text while preserving the original font for private-use characters.</summary>
  [Fact]
  public void Prepare_OrdinaryTextAndPrivateUse_KeepsTheOriginalAndProvidesNewGlyphs()
  {
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    using var axis = new NativeFontFace(&original, new NativeFontSelection(80, FontType.Axis, null, GetFontPath()), atlas, GetFontPath());

    var ordinary = axis.FindGlyph('A');
    Assert.True(ordinary != null);
    Assert.Equal((uint)'A', ordinary->Utf8Value);
    Assert.Equal(7, ordinary->TextureIndex);
    Assert.InRange(ordinary->X, 1, 1023);
    Assert.InRange(ordinary->Y, 1, 1023);
    Assert.True(ordinary->Width > 0);
    Assert.True(axis.FindGlyph(0xEE8080) == null); // U+E000

    Assert.Equal((ushort)7, original.TextureCount);
    Assert.Equal(original.Ascent, axis.Copy->Ascent);
    Assert.Equal(original.LineHeight, axis.Copy->LineHeight);
    Assert.True(axis.Copy != &original);
  }

  /// <summary>Checks that the chosen face wins and Noto fills missing Polish, Turkish and Vietnamese letters.</summary>
  [Fact]
  public void Prepare_MissingTextGlyphs_AddsNotoWithoutOverridingSelection()
  {
    const int pixelSize = 24;
    var selectedPath = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansGujarati-Medium.ttf");
    var notoPath = GetFontPath();
    var selection = new NativeFontSelection(110, FontType.Axis, null, selectedPath);
    Rune[] samples = [new('0'), new('\u0141'), new('\u0130'), new('\u1EC7')];
    var selected = NativeFontRasterizer.Rasterize(selection, pixelSize, samples);
    var noto = NativeFontRasterizer.Rasterize(notoPath, pixelSize, samples);
    Assert.Single(selected);
    var digit = new Rune('0');
    var selectedAdvance = (int)MathF.Round(selected[digit].Advance);
    Assert.NotEqual((int)MathF.Round(noto[digit].Advance), selectedAdvance);

    using var atlas = new NativeFontAtlas(2048, 2048);
    var original = CreateNativeFace(pixelSize);
    original.TextureWidth = 2048;
    original.TextureHeight = 2048;
    using var face = new NativeFontFace(&original, selection, atlas, notoPath);

    var digitGlyph = face.FindGlyph('0');
    Assert.True(digitGlyph != null);
    Assert.Equal(selectedAdvance, digitGlyph->Width + digitGlyph->OffsetX);
    foreach (var missing in samples[1..])
    {
      var fallbackGlyph = face.FindGlyph(NativeFontFace.ToKey(missing));
      Assert.True(fallbackGlyph != null);
      Assert.Equal(original.TextureCount, fallbackGlyph->TextureIndex);
      Assert.Equal((int)MathF.Round(noto[missing].Advance), fallbackGlyph->Width + fallbackGlyph->OffsetX);
    }

    Assert.True(face.FindGlyph(0xEE8080) == null); // U+E000
  }

  /// <summary>Verifies that the Axis size variants can share the observed 4096-pixel atlas page.</summary>
  [Fact]
  public void Prepare_AxisSizeVariants_ShareOnePage()
  {
    using var atlas = new NativeFontAtlas(4096, 4096);
    foreach (var size in new[] { 9.6f, 12f, 14f, 18f, 36f })
    {
      var original = CreateNativeFace(size);
      original.TextureWidth = 4096;
      original.TextureHeight = 4096;
      using var axis = new NativeFontFace(&original, new NativeFontSelection(80, FontType.Axis, null, GetFontPath()), atlas, GetFontPath());

      var ordinary = axis.FindGlyph('A');
      Assert.Equal(size, axis.Copy->Size);
      Assert.True(ordinary != null);
      Assert.Equal(7, ordinary->TextureIndex);
      Assert.InRange(ordinary->X + ordinary->Width, 2, 4095);
      Assert.InRange(ordinary->Y + ordinary->Height, 2, 4095);
    }

    Assert.Equal(1, atlas.PageCount);
  }

  /// <summary>Verifies that a decomposed Vietnamese vowel maps to the same atlas entry as its NFC form.</summary>
  [Theory]
  [InlineData("ệ", 0xE1BB87, 5)]
  [InlineData("ỡ", 0xE1BBA1, 5)]
  public void Compose_NfdVietnameseVowel_UsesThePrecomposedGlyph(
      string vowel,
      uint expectedKey,
      int suffixBytes)
  {
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    using var axis = new NativeFontFace(&original, new NativeFontSelection(80, FontType.Axis, null, GetFontPath()), atlas, GetFontPath());
    var utf8 = Encoding.UTF8.GetBytes(vowel.Normalize(NormalizationForm.FormD) + "\0");

    fixed (byte* cursor = utf8)
    {
      var consumed = axis.Compose(cursor, out var baseKey, out var baseLength, out var composed);
      Assert.InRange(baseKey, (uint)'a', (uint)'z');
      Assert.Equal(1, baseLength);
      Assert.Equal(suffixBytes - baseLength, consumed);
      Assert.Equal(expectedKey, composed);
      Assert.True(axis.FindGlyph(composed) != null);
    }
  }

  /// <summary>Creates the geometry of a representative native Axis face.</summary>
  /// <param name="size">The face's native size.</param>
  /// <returns>The original font structure for the test.</returns>
  private static AtkFontManager.Font CreateNativeFace(float size)
  {
    return new AtkFontManager.Font
    {
      Size = size,
      Ascent = (int)MathF.Round(size),
      LineHeight = (int)MathF.Round(size) + 2,
      TextureCount = 7,
      TextureWidth = 1024,
      TextureHeight = 1024,
    };
  }

  /// <summary>Resolves the bundled test font from the plugin output.</summary>
  /// <returns>The absolute path to the Noto Sans face.</returns>
  private static string GetFontPath()
  {
    return Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");
  }
}
