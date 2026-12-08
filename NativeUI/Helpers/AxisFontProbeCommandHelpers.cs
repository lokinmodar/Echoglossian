// <copyright file="AxisFontProbeCommandHelpers.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
using System.Buffers.Binary;

using Dalamud.Interface.Textures;

using KernelTexture = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Texture;

namespace Echoglossian;

public partial class Echoglossian
{
  private const string AxisFontProbeScope = "AxisFontProbe";
  private const string AxisFontProbeText =
      "Zażółć gęślą jaźń Yapılandırma, ç, ş, ğ, ı, İ, ö, ü " +
      "Tiếng Việt: Tôi muốn thưởng thức cà phê sữa đá ở phố Nguyễn Huệ.";

  /// <summary>
  /// Runs the one-shot Axis probe between game updates and reports its outcome.
  /// </summary>
  /// <returns>A task that settles when the probe finishes.</returns>
  private async Task RunAxisFontProbeAsync()
  {
    try
    {
      await this.dispatchFramework(
          () =>
          {
            if (!Volatile.Read(ref this.brokerShutdownStarted))
            {
              ProbeAxisFont();
            }
          },
          CancellationToken.None).ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning(AxisFontProbeScope, $"Axis font probe failed: {exception.Message}");
    }
  }

  /// <summary>
  /// Observes the live Axis face and exercises a scratch texture without publishing it to the renderer.
  /// </summary>
  private static unsafe void ProbeAxisFont()
  {
    if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
      PluginRuntimeLog.Information(AxisFontProbeScope, "Run the probe while logged in with Talk visible.");
      return;
    }

    var stage = AtkStage.Instance();
    var manager = stage == null ? null : stage->AtkFontManager;
    if (manager == null || manager->FontSets == null || manager->Fonts == null)
    {
      PluginRuntimeLog.Information(AxisFontProbeScope, "The native font manager is not ready.");
      return;
    }

    var axisSet = &manager->FontSets[(int)FontType.Axis];
    var font = axisSet->CurrentFont;
    if (font == null || font < manager->Fonts || font >= manager->Fonts + manager->FontCount)
    {
      PluginRuntimeLog.Information(AxisFontProbeScope, "Axis has no current face owned by the game font manager.");
      return;
    }

    var fontTable = AtkFontManager.GameFontTable();
    var fontIndex = font - manager->Fonts;
    if (fontTable == null || fontIndex >= AtkFontManager.FontTableEntry.Count)
    {
      PluginRuntimeLog.Information(AxisFontProbeScope, "The game font table is unavailable.");
      return;
    }

    var talk = GameGuiInterface.GetAddonByName<AtkUnitBase>("Talk", 1);
    var body = talk != null && talk->IsVisible && talk->IsFullyLoaded()
        ? talk->GetTextNodeById(3)
        : null;
    var bodyType = body == null ? "unavailable" : body->FontType.ToString();
    if (!font->Flags.HasFlag(AtkFontManager.FontFlags.Ready) ||
        font->Size is < 4 or > 64 ||
        !float.IsFinite(font->Size))
    {
      PluginRuntimeLog.Information(AxisFontProbeScope, "The current Axis face cannot be used for the probe.");
      return;
    }

    var faceName = fontTable[fontIndex].FdtName.ToString();
    PluginRuntimeLog.Information(
        AxisFontProbeScope,
        $"Talk body={bodyType}; Axis={faceName}; size={font->Size:0.##} px; " +
        $"native page={font->TextureWidth}x{font->TextureHeight}; textures={font->TextureCount}/" +
        $"{AtkFontManager.Font.MaxTextures}.");

    var path = UiFontFileNames.ResolvePath(
        PluginInterface.AssemblyLocation.DirectoryName!,
        UiFontFileNames.BaseFontFileName);
    var decomposedText = AxisFontProbeText.Normalize(NormalizationForm.FormD);
    var characters = (AxisFontProbeText + decomposedText).EnumerateRunes().Distinct().ToArray();
    var nativeMisses = new List<string>();
    Span<byte> packedUtf8 = stackalloc byte[4];
    foreach (var character in AxisFontProbeText.EnumerateRunes().Distinct())
    {
      packedUtf8.Clear();
      character.EncodeToUtf8(packedUtf8[(4 - character.Utf8SequenceLength)..]);
      var key = BinaryPrimitives.ReadUInt32BigEndian(packedUtf8);
      if (axisSet->GetGlyph(key, font) == null)
      {
        nativeMisses.Add($"U+{character.Value:X4}");
      }
    }

    PluginRuntimeLog.Information(
        AxisFontProbeScope,
        $"Native Axis misses for the composed samples: {nativeMisses.Count} " +
        $"[{string.Join(", ", nativeMisses)}].");

    var glyphs = AxisFontProbeRasterizer.Rasterize(path, font->Size, characters);
    if (glyphs.Count != characters.Length)
    {
      var missing = characters.Where(character => !glyphs.ContainsKey(character))
          .Select(character => $"U+{character.Value:X4}");
      throw new InvalidDataException($"Bundled face is missing {string.Join(", ", missing)}.");
    }

    ProbeAxisTexture(font->TextureWidth, font->TextureHeight, glyphs.Values);
    PluginRuntimeLog.Information(
        AxisFontProbeScope,
        $"DirectWrite supplied {glyphs.Count} glyphs for the three samples in NFC and NFD. " +
        "The scratch kernel texture was created and released.");
  }

  /// <summary>
  /// Uploads the rasterized masks to a disposable texture without handing ownership to the game.
  /// </summary>
  /// <param name="pageWidth">Width of the game font texture.</param>
  /// <param name="pageHeight">Height of the game font texture.</param>
  /// <param name="glyphs">Grayscale masks produced by DirectWrite.</param>
  private static unsafe void ProbeAxisTexture(
      int pageWidth,
      int pageHeight,
      IEnumerable<AxisFontProbeRasterizer.Glyph> glyphs)
  {
    if (pageWidth is < 1 or > 4096 || pageHeight is < 1 or > 4096)
    {
      throw new InvalidDataException("The native font texture dimensions are outside the glyph coordinate range.");
    }

    var pixels = new byte[pageWidth * pageHeight * 4];
    var x = 1;
    var y = 1;
    var rowHeight = 0;
    foreach (var glyph in glyphs)
    {
      if (glyph.Alpha.Length == 0)
      {
        continue;
      }

      if (x + glyph.Width >= pageWidth)
      {
        x = 1;
        y += rowHeight + 1;
        rowHeight = 0;
      }

      if (x + glyph.Width >= pageWidth || y + glyph.Height >= pageHeight)
      {
        throw new InvalidDataException("Axis probe glyphs exceed the scratch page.");
      }

      for (var row = 0; row < glyph.Height; row++)
      {
        for (var column = 0; column < glyph.Width; column++)
        {
          var alpha = glyph.Alpha[(row * glyph.Width) + column];
          var pixelOffset = (((y + row) * pageWidth) + x + column) * 4;
          pixels.AsSpan(pixelOffset, 4).Fill(alpha);
        }
      }

      x += glyph.Width + 1;
      rowHeight = Math.Max(rowHeight, glyph.Height);
    }

    using var wrap = TextureProvider.CreateFromRaw(
        RawImageSpecification.Bgra32(pageWidth, pageHeight),
        pixels,
        AxisFontProbeScope);
    var texture = (KernelTexture*)TextureProvider.ConvertToKernelTexture(wrap, leaveWrapOpen: true);
    if (texture == null)
    {
      throw new InvalidOperationException("Dalamud did not return a scratch kernel texture.");
    }

    texture->DecRef();
  }
}
#endif
