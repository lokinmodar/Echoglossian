// <copyright file="AxisFontProbeCommandHelpers.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
namespace Echoglossian;

public partial class Echoglossian
{
  private const string AxisFontProbeScope = "AxisFontProbe";
  private const string AxisFontProbeText =
      "Zażółć gęślą jaźń Yapılandırma, ç, ş, ğ, ı, İ, ö, ü " +
      "Tiếng Việt: Tôi muốn thưởng thức cà phê sữa đá ở phố Nguyễn Huệ.";

  private AxisFontReplacement? axisFontReplacement;

  /// <summary>
  /// Enables or stops the explicit Debug replacement on the framework thread.
  /// </summary>
  /// <param name="enabled">Whether to select the Noto replacement.</param>
  /// <returns>A task that completes when the command has been applied.</returns>
  private async Task SetAxisFontReplacementAsync(bool enabled)
  {
    try
    {
      await this.dispatchFramework(
          () =>
          {
            if (Volatile.Read(ref this.brokerShutdownStarted))
            {
              return;
            }

            if (!enabled)
            {
              this.StopAxisFontReplacement();
              return;
            }

            if (this.axisFontReplacement?.IsActive == true)
            {
              return;
            }

            this.StopAxisFontReplacement();
            if (!FrameworkAccessGuard.IsClientReadyForFrameworkAccess() ||
                LanguagePresentationPolicy.RequiresOverlayOnly(this.configuration.Lang))
            {
              PluginRuntimeLog.Information(
                  AxisFontProbeScope,
                  "Axis replacement requires a logged-in session and a native-capable language.");
              return;
            }

            this.axisFontReplacement = new AxisFontReplacement(
                GetAxisFontFilePath(),
                AxisFontInterop,
                TextureProvider);
          },
          CancellationToken.None).ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning(
          AxisFontProbeScope,
          $"Axis replacement command failed: {exception}");
    }
  }

  /// <summary>Restores Axis after logout, an incompatible mode or a native font rebuild.</summary>
  private void TickAxisFontReplacement()
  {
    if (this.axisFontReplacement != null &&
        (!this.axisFontReplacement.IsActive ||
         !FrameworkAccessGuard.IsClientReadyForFrameworkAccess() ||
         LanguagePresentationPolicy.RequiresOverlayOnly(this.configuration.Lang)))
    {
      this.StopAxisFontReplacement();
    }
  }

  /// <summary>Restores the original selection and releases the Debug session.</summary>
  private void StopAxisFontReplacement()
  {
    var replacement = this.axisFontReplacement;
    this.axisFontReplacement = null;
    try
    {
      replacement?.Dispose();
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Error(AxisFontProbeScope, $"Axis restoration failed: {exception}");
    }
  }

  /// <summary>Resolves the bundled Noto Sans file used in the Axis experiment.</summary>
  /// <returns>The full path to the font file.</returns>
  private static string GetAxisFontFilePath()
  {
    return UiFontFileNames.ResolvePath(
        PluginInterface.AssemblyLocation.DirectoryName!,
        UiFontFileNames.BaseFontFileName);
  }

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

    var path = GetAxisFontFilePath();
    var decomposedText = AxisFontProbeText.Normalize(NormalizationForm.FormD);
    var characters = (AxisFontProbeText + decomposedText).EnumerateRunes().Distinct().ToArray();
    var nativeMisses = new List<string>();
    foreach (var character in AxisFontProbeText.EnumerateRunes().Distinct())
    {
      var key = AxisReplacementFace.ToKey(character);
      var glyph = axisSet->GetGlyph(key, font);
      if (glyph == null || glyph->Utf8Value != key)
      {
        nativeMisses.Add($"U+{character.Value:X4}");
      }
    }

    PluginRuntimeLog.Information(
        AxisFontProbeScope,
        $"Native Axis lookups without the exact glyph in the composed samples: {nativeMisses.Count} " +
        $"[{string.Join(", ", nativeMisses)}].");

    var glyphs = AxisFontProbeRasterizer.Rasterize(path, font->Size, characters);
    if (glyphs.Count != characters.Length)
    {
      var missing = characters.Where(character => !glyphs.ContainsKey(character))
          .Select(character => $"U+{character.Value:X4}");
      throw new InvalidDataException($"Bundled face is missing {string.Join(", ", missing)}.");
    }

    ProbeAxisTexture(font, glyphs);
    PluginRuntimeLog.Information(
        AxisFontProbeScope,
        $"DirectWrite supplied {glyphs.Count} glyphs for the three samples in NFC and NFD. " +
        "The scratch kernel texture was created and released.");
  }

  /// <summary>
  /// Uploads the rasterized masks to a disposable texture without handing ownership to the game.
  /// </summary>
  /// <param name="font">The original Axis face and its slot and page geometry.</param>
  /// <param name="glyphs">Grayscale masks produced by DirectWrite.</param>
  private static unsafe void ProbeAxisTexture(
      AtkFontManager.Font* font,
      Dictionary<Rune, AxisFontProbeRasterizer.Glyph> glyphs)
  {
    using var atlas = new AxisReplacementAtlas(font->TextureWidth, font->TextureHeight);
    foreach (var (character, glyph) in glyphs)
    {
      atlas.Add(AxisReplacementFace.ToKey(character), font, glyph);
    }

    atlas.Upload(TextureProvider);
  }
}
#endif
