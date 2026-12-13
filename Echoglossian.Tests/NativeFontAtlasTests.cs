// <copyright file="NativeFontAtlasTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies native atlas page allocation and texture indices before GPU upload.</summary>
public sealed unsafe class NativeFontAtlasTests
{
  /// <summary>Checks that rollover uses the next free slot and stops at the native texture limit.</summary>
  [Fact]
  public void Add_FullPage_AllocatesNextFreeTextureSlot()
  {
    using var atlas = new NativeFontAtlas(8, 8);
    var original = CreateNativeFace(8, 8, 8);
    var address = (nint)(&original);
    var mask = CreateMask(5);

    Assert.Equal(0, atlas.PageCount);
    var first = atlas.Add('A', &original, mask);
    Assert.Equal((1, 1, 0, 8), first.Packed);
    Assert.Equal(1, atlas.PageCount);

    var second = atlas.Add('B', &original, mask);
    Assert.Equal((1, 1, 0, 9), second.Packed);
    Assert.Equal(2, atlas.PageCount);

    var failure = Assert.Throws<InvalidDataException>(
        () => atlas.Add('C', (AtkFontManager.Font*)address, mask));
    Assert.Contains("2 available 8x8 atlas pages", failure.Message);
    Assert.Equal(2, atlas.PageCount);
    Assert.Equal((ushort)8, original.TextureCount);
  }

  /// <summary>Checks that a variant sharing the atlas can use only the pages that fit in its free slots.</summary>
  [Fact]
  public void Add_SharedAtlas_RespectsEachVariantsSlotLimit()
  {
    using var atlas = new NativeFontAtlas(12, 8);
    var flexible = CreateNativeFace(12, 8, 8);
    var limited = CreateNativeFace(12, 8, 9);
    var address = (nint)(&limited);
    Assert.Equal(8, atlas.Add('A', &flexible, CreateMask(6)).TextureIndex);
    Assert.Equal(9, atlas.Add('B', &flexible, CreateMask(4)).TextureIndex);

    // The second glyph could not fit on the first page, which still has space for a thinner glyph.
    Assert.Equal((8, 1, 0, 9), atlas.Add('C', &limited, CreateMask(2)).Packed);

    var failure = Assert.Throws<InvalidDataException>(
        () => atlas.Add('D', (AtkFontManager.Font*)address, CreateMask(2)));
    Assert.Contains("1 available 12x8 atlas pages", failure.Message);
    Assert.Equal(2, atlas.PageCount);
  }

  /// <summary>Creates a face using the supplied native texture geometry and slot count.</summary>
  /// <param name="width">The page width.</param>
  /// <param name="height">The page height.</param>
  /// <param name="textureCount">The number of texture slots owned by the original.</param>
  /// <returns>A native face with five-pixel line metrics.</returns>
  private static AtkFontManager.Font CreateNativeFace(ushort width, ushort height, ushort textureCount)
  {
    return new AtkFontManager.Font
    {
      Size = 5,
      Ascent = 5,
      LineHeight = 5,
      TextureCount = textureCount,
      TextureWidth = width,
      TextureHeight = height,
    };
  }

  /// <summary>Creates a full-coverage mask tall enough for only one row per page.</summary>
  /// <param name="width">The mask width in pixels.</param>
  /// <returns>The mask in baseline-relative coordinates.</returns>
  private static NativeFontRasterizer.Glyph CreateMask(int width)
  {
    const int height = 5;
    var alpha = new byte[width * height];
    Array.Fill(alpha, byte.MaxValue);
    return new NativeFontRasterizer.Glyph(0, -height, width, height, width, alpha);
  }
}
