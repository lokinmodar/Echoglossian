// <copyright file="NativeFontAtlas.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Interface.Textures;

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;
using Glyph = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Glyph;
using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Owns additional atlas pages shared by native variants with the same texture dimensions.</summary>
internal sealed class NativeFontAtlas : IDisposable
{
  private readonly int width;
  private readonly int height;
  private readonly List<Page> pages = new();

  /// <summary>Creates an atlas matching the native fonts' page dimensions.</summary>
  /// <param name="width">Native page width.</param>
  /// <param name="height">Native page height.</param>
  public NativeFontAtlas(int width, int height)
  {
    if (width is < 1 or > 4096 || height is < 1 or > 4096)
    {
      throw new InvalidDataException("The native texture dimensions exceed the glyph coordinate range.");
    }

    this.width = width;
    this.height = height;
  }

  /// <summary>Gets the number of pages allocated on demand.</summary>
  public int PageCount => this.pages.Count;

  /// <summary>Gets a page's owned native texture after upload.</summary>
  /// <param name="pageIndex">The page index relative to the start of the atlas.</param>
  /// <returns>The uploaded texture.</returns>
  public unsafe KernelTexture* GetTexture(int pageIndex)
  {
    return this.pages[pageIndex].Texture;
  }

  /// <summary>Packs a grayscale mask using the game's baseline and advance conventions.</summary>
  /// <param name="key">The game's packed UTF-8 key.</param>
  /// <param name="font">The original font and its line metrics.</param>
  /// <param name="mask">The DirectWrite glyph mask.</param>
  /// <returns>The native glyph pointing to this page.</returns>
  public unsafe Glyph Add(uint key, Font* font, NativeFontRasterizer.Glyph mask)
  {
    return this.Add(key, NativeFontMetrics.Capture(font), mask);
  }

  /// <summary>Packs a glyph using only metrics copied from the game.</summary>
  /// <param name="key">The game's packed UTF-8 key.</param>
  /// <param name="font">The copied native font metrics.</param>
  /// <param name="mask">The DirectWrite glyph mask.</param>
  /// <returns>The packed native glyph.</returns>
  public Glyph Add(uint key, NativeFontMetrics font, NativeFontRasterizer.Glyph mask)
  {
    var empty = mask.Alpha.Length == 0;
    var left = Math.Min(mask.Left, 0);
    var width = empty ? 0 : mask.Left + mask.Width - left;
    var inkTop = font.Ascent + mask.Top;
    var top = empty ? 0 : Math.Min(inkTop, 0);
    var height = empty ? 0 : Math.Max(font.LineHeight, inkTop + mask.Height) - top;
    var trailing = (int)MathF.Round(mask.Advance) - width;
    var glyph = new Glyph
    {
      Utf8Value = key,
      Width = checked((byte)width),
      Height = checked((byte)height),
      OffsetX = checked((sbyte)trailing),
      OffsetY = checked((sbyte)top),
      Packed = (0, 0, 0, font.TextureCount),
    };

    if (!empty && (width + 1 >= this.width || height + 1 >= this.height))
    {
      throw new InvalidDataException(
          $"A {width}x{height} replacement glyph exceeds the {this.width}x{this.height} atlas dimensions.");
    }

    var availablePages = Math.Max(0, Font.MaxTextures - font.TextureCount);
    for (var pageIndex = 0; pageIndex < availablePages; pageIndex++)
    {
      if (pageIndex == this.pages.Count)
      {
        this.pages.Add(new Page(this.width, this.height));
      }

      if (empty)
      {
        return glyph;
      }

      if (this.pages[pageIndex].TryAdd(glyph, mask, (mask.Left - left, inkTop - top), out var position))
      {
        glyph.Packed = (position.X, position.Y, 0, font.TextureCount + pageIndex);
        return glyph;
      }
    }

    throw new InvalidDataException(
        $"Replacement glyphs exceed the {availablePages} available {this.width}x{this.height} atlas pages " +
        $"({font.TextureCount}/{Font.MaxTextures} original texture slots used).");
  }

  /// <summary>Uploads all populated pages and acquires their native texture references.</summary>
  /// <param name="textureProvider">Dalamud's GPU texture service.</param>
  public void Upload(ITextureProvider textureProvider)
  {
    foreach (var page in this.pages)
    {
      page.Upload(textureProvider);
    }
  }

  /// <summary>Creates the Dalamud texture wraps without publishing them to the game.</summary>
  /// <param name="textureProvider">Dalamud's GPU texture service.</param>
  /// <param name="cancellationToken">Cancels preparation of subsequent pages.</param>
  /// <returns>A task that completes when all wraps are ready.</returns>
  public async Task UploadAsync(ITextureProvider textureProvider, CancellationToken cancellationToken)
  {
    foreach (var page in this.pages)
    {
      await page.UploadAsync(textureProvider, cancellationToken).ConfigureAwait(false);
    }
  }

  /// <summary>Acquires the native texture references on the framework thread.</summary>
  /// <param name="textureProvider">Dalamud's GPU texture service.</param>
  public void BindTextures(ITextureProvider textureProvider)
  {
    foreach (var page in this.pages)
    {
      page.BindTexture(textureProvider);
    }
  }

  /// <inheritdoc />
  public void Dispose()
  {
    foreach (var page in this.pages)
    {
      page.Dispose();
    }

    this.pages.Clear();
  }

  /// <summary>Owns the packing state and texture references for one additional atlas page.</summary>
  private sealed class Page : IDisposable
  {
    private readonly int width;
    private readonly int height;
    private byte[]? pixels;
    private IDalamudTextureWrap? wrap;
    private int x = 1;
    private int y = 1;
    private int rowHeight;

    /// <summary>Allocates storage for one page.</summary>
    /// <param name="width">Native page width.</param>
    /// <param name="height">Native page height.</param>
    public Page(int width, int height)
    {
      this.width = width;
      this.height = height;
      this.pixels = new byte[checked(width * height * sizeof(uint))];
    }

    /// <summary>Gets the owned native reference after upload.</summary>
    public unsafe KernelTexture* Texture { get; private set; }

    /// <summary>Packs a mask if its glyph rectangle fits on this page.</summary>
    /// <param name="glyph">The glyph's padded dimensions.</param>
    /// <param name="mask">The grayscale glyph bitmap.</param>
    /// <param name="ink">The bitmap offset within the glyph rectangle.</param>
    /// <param name="position">The packed glyph origin on success.</param>
    /// <returns>Whether the glyph fit.</returns>
    public bool TryAdd(
        Glyph glyph,
        NativeFontRasterizer.Glyph mask,
        (int X, int Y) ink,
        out (int X, int Y) position)
    {
      var x = this.x;
      var y = this.y;
      var rowHeight = this.rowHeight;
      if (x + glyph.Width >= this.width)
      {
        x = 1;
        y += rowHeight + 1;
        rowHeight = 0;
      }

      position = (x, y);
      if (y + glyph.Height >= this.height)
      {
        return false;
      }

      var pixels = MemoryMarshal.Cast<byte, uint>(this.pixels.AsSpan());
      var inkX = x + ink.X;
      var inkY = y + ink.Y;
      for (var row = 0; row < mask.Height; row++)
      {
        var source = row * mask.Width;
        var destination = ((inkY + row) * this.width) + inkX;
        for (var column = 0; column < mask.Width; column++)
        {
          pixels[destination + column] = mask.Alpha[source + column] * 0x01010101u;
        }
      }

      this.x = x + glyph.Width + 1;
      this.y = y;
      this.rowHeight = Math.Max(rowHeight, glyph.Height);
      return true;
    }

    /// <summary>Uploads this page and acquires the native texture reference.</summary>
    /// <param name="textureProvider">Dalamud's GPU texture service.</param>
    public void Upload(ITextureProvider textureProvider)
    {
      this.wrap = textureProvider.CreateFromRaw(
          RawImageSpecification.Bgra32(this.width, this.height),
          this.pixels,
          "Echoglossian native font replacement");
      this.pixels = null;
      this.BindTexture(textureProvider);
    }

    /// <summary>Uploads the page through Dalamud's asynchronous texture service.</summary>
    /// <param name="textureProvider">Dalamud's GPU texture service.</param>
    /// <param name="cancellationToken">Cancels the underlying texture request.</param>
    /// <returns>The pending texture request.</returns>
    public async Task UploadAsync(ITextureProvider textureProvider, CancellationToken cancellationToken)
    {
      cancellationToken.ThrowIfCancellationRequested();
      this.wrap = await textureProvider.CreateFromRawAsync(
          RawImageSpecification.Bgra32(this.width, this.height),
          this.pixels.AsMemory(),
          "Echoglossian native font replacement",
          cancellationToken).ConfigureAwait(false);
      this.pixels = null;
    }

    /// <summary>Creates the game texture that owns a native reference to the wrap.</summary>
    /// <param name="textureProvider">Dalamud's GPU texture service.</param>
    public unsafe void BindTexture(ITextureProvider textureProvider)
    {
      this.Texture = (KernelTexture*)textureProvider.ConvertToKernelTexture(
          this.wrap ?? throw new InvalidOperationException("The atlas page has not been uploaded."),
          leaveWrapOpen: true);
      if (this.Texture == null)
      {
        throw new InvalidOperationException("Dalamud failed to create the replacement kernel texture.");
      }
    }

    /// <inheritdoc />
    public unsafe void Dispose()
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
}
