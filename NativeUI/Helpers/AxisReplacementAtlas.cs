// <copyright file="AxisReplacementAtlas.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
using Dalamud.Interface.Textures;

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;
using Glyph = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Glyph;
using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Owns one additional atlas page shared by Axis variants with the same texture dimensions.</summary>
internal sealed unsafe class AxisReplacementAtlas : IDisposable
{
  private readonly int width;
  private readonly int height;
  private uint[]? pixels;
  private IDalamudTextureWrap? wrap;
  private int x = 1;
  private int y = 1;
  private int rowHeight;

  /// <summary>Allocates an empty page matching the native fonts' UV coordinate scale.</summary>
  /// <param name="width">Native page width.</param>
  /// <param name="height">Native page height.</param>
  public AxisReplacementAtlas(int width, int height)
  {
    if (width is < 1 or > 4096 || height is < 1 or > 4096)
    {
      throw new InvalidDataException("The Axis texture dimensions exceed the glyph coordinate range.");
    }

    this.width = width;
    this.height = height;
    this.pixels = new uint[width * height];
  }

  /// <summary>Gets the owned native reference after upload.</summary>
  public KernelTexture* Texture { get; private set; }

  /// <summary>Packs a grayscale mask using the game's baseline and advance conventions.</summary>
  /// <param name="key">The game's packed UTF-8 key.</param>
  /// <param name="font">The original font and its line metrics.</param>
  /// <param name="mask">The DirectWrite glyph mask.</param>
  /// <returns>The native glyph pointing to this page.</returns>
  public Glyph Add(uint key, Font* font, AxisFontProbeRasterizer.Glyph mask)
  {
    var empty = mask.Alpha.Length == 0;
    var left = Math.Min(mask.Left, 0);
    var width = empty ? 0 : mask.Left + mask.Width - left;
    var inkTop = font->Ascent + mask.Top;
    var top = empty ? 0 : Math.Min(inkTop, 0);
    var height = empty ? 0 : Math.Max(font->LineHeight, inkTop + mask.Height) - top;
    var trailing = (int)MathF.Round(mask.Advance) - width;
    var glyph = new Glyph
    {
      Utf8Value = key,
      Width = checked((byte)width),
      Height = checked((byte)height),
      OffsetX = checked((sbyte)trailing),
      OffsetY = checked((sbyte)top),
      Packed = (0, 0, 0, font->TextureCount),
    };

    if (empty)
    {
      return glyph;
    }

    if (this.x + width >= this.width)
    {
      this.x = 1;
      this.y += this.rowHeight + 1;
      this.rowHeight = 0;
    }

    if (this.x + width >= this.width || this.y + height >= this.height)
    {
      throw new InvalidDataException("The Axis replacement glyphs exceed one atlas page.");
    }

    var pixels = this.pixels!;
    var inkX = this.x + mask.Left - left;
    var inkY = this.y + inkTop - top;
    for (var row = 0; row < mask.Height; row++)
    {
      var source = row * mask.Width;
      var destination = ((inkY + row) * this.width) + inkX;
      for (var column = 0; column < mask.Width; column++)
      {
        pixels[destination + column] = mask.Alpha[source + column] * 0x01010101u;
      }
    }

    glyph.Packed = (this.x, this.y, 0, font->TextureCount);
    this.x += width + 1;
    this.rowHeight = Math.Max(this.rowHeight, height);
    return glyph;
  }

  /// <summary>Uploads the populated page and acquires the native texture reference.</summary>
  /// <param name="textureProvider">Dalamud's GPU texture service.</param>
  public void Upload(ITextureProvider textureProvider)
  {
    this.wrap = textureProvider.CreateFromRaw(
        RawImageSpecification.Bgra32(this.width, this.height),
        MemoryMarshal.AsBytes(this.pixels.AsSpan()),
        "Echoglossian Axis replacement");
    this.Texture = (KernelTexture*)textureProvider.ConvertToKernelTexture(
        this.wrap,
        leaveWrapOpen: true);
    if (this.Texture == null)
    {
      throw new InvalidOperationException("Dalamud failed to create the Axis kernel texture.");
    }

    this.pixels = null;
  }

  /// <inheritdoc />
  public void Dispose()
  {
    if (this.Texture != null)
    {
      this.Texture->DecRef();
      this.Texture = null;
    }

    this.wrap?.Dispose();
    this.wrap = null;
    this.pixels = null;
  }
}
#endif
