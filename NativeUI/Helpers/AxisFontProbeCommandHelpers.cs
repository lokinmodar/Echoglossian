// <copyright file="AxisFontProbeCommandHelpers.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
namespace Echoglossian;

public partial class Echoglossian
{
  internal const int KoreanAxisProbeLanguageId = 56;

  private const string AxisFontProbeScope = "AxisFontProbe";
  private const string AxisFontProbeText =
      "Zażółć gęślą jaźń Yapılandırma, ç, ş, ğ, ı, İ, ö, ü " +
      "Tiếng Việt: Tôi muốn thưởng thức cà phê sữa đá ở phố Nguyễn Huệ.";

  /// <summary>Starts or stops the manual Axis probe through the shared runtime owner.</summary>
  /// <param name="enabled">Whether to start the diagnostic font replacement.</param>
  /// <returns>A task that completes once the command has run on the framework.</returns>
  private async Task SetAxisFontReplacementAsync(bool enabled)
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
            if (this.debugAxisProfile != null)
            {
              this.debugAxisProfile = null;
              this.StopNativeFontSession();
            }

            return;
          }

          if (this.debugAxisProfile != null || !FrameworkAccessGuard.IsClientReadyForFrameworkAccess() ||
              !this.CanRunAxisProbe(this.configuration.Lang))
          {
            return;
          }

          var languageId = this.configuration.Lang;
          if (languageId == KoreanAxisProbeLanguageId && !IsVisibleTalkBodyUsingAxis())
          {
            PluginRuntimeLog.Information(AxisFontProbeScope, "Open a Talk dialogue using Axis before starting the Korean probe.");
            return;
          }

          var selection = languageId == KoreanAxisProbeLanguageId
              ? this.CreateKoreanAxisProbeSelection()
              : new NativeFontSelection(languageId, FontType.Axis, null, GetBundledNativeFontPath());
          this.CancelNativeFontPreparation();
          this.debugAxisProfile = [selection];
        },
        CancellationToken.None).ConfigureAwait(false);
  }

  /// <summary>Checks the live Talk body before requesting the Korean test profile.</summary>
  /// <returns>Whether the visible body is ready and uses Axis.</returns>
  private static unsafe bool IsVisibleTalkBodyUsingAxis()
  {
    var talk = GameGuiInterface.GetAddonByName<AtkUnitBase>("Talk", 1);
    var body = talk != null && talk->IsVisible && talk->IsFullyLoaded()
        ? talk->GetTextNodeById(3)
        : null;
    return body != null && body->FontType == FontType.Axis;
  }

  /// <summary>Checks whether the diagnostic request still matches the current configuration.</summary>
  /// <param name="languageId">The language for which the probe was requested.</param>
  /// <returns>Whether the probe may run.</returns>
  private bool CanRunAxisProbe(int languageId)
  {
    return languageId == this.configuration.Lang &&
        !this.configuration.UseCustomFonts &&
        (languageId == KoreanAxisProbeLanguageId
            ? this.configuration.Translate && this.configuration.TranslateTalk
            : !LanguagePresentationPolicy.RequiresOverlayOnly(languageId));
  }

  /// <summary>Uses the bundled Korean face for the modern Hangul syllable block.</summary>
  /// <returns>The diagnostic request for the Axis family.</returns>
  private NativeFontSelection CreateKoreanAxisProbeSelection()
  {
    var korean = this.languagesDictionary[KoreanAxisProbeLanguageId];
    var path = UiFontFileNames.ResolvePath(
        PluginInterface.AssemblyLocation.DirectoryName!,
        korean.FontName);
    return new NativeFontSelection(KoreanAxisProbeLanguageId, FontType.Axis, null, path)
    {
      GameGlyphFallbackCharacters = new string(
          korean.ExclusiveCharsToAdd.Where(character => character is >= '\uAC00' and <= '\uD7A3').ToArray()),
    };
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

    var path = GetBundledNativeFontPath();
    var decomposedText = AxisFontProbeText.Normalize(NormalizationForm.FormD);
    var characters = (AxisFontProbeText + decomposedText).EnumerateRunes().Distinct().ToArray();
    var nativeMisses = new List<string>();
    foreach (var character in AxisFontProbeText.EnumerateRunes().Distinct())
    {
      var key = NativeFontFace.ToKey(character);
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

    var glyphs = NativeFontRasterizer.Rasterize(path, font->Size, characters);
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
      Dictionary<Rune, NativeFontRasterizer.Glyph> glyphs)
  {
    using var atlas = new NativeFontAtlas(font->TextureWidth, font->TextureHeight);
    foreach (var (character, glyph) in glyphs)
    {
      atlas.Add(NativeFontFace.ToKey(character), font, glyph);
    }

    atlas.Upload(TextureProvider);
  }
}
#endif
