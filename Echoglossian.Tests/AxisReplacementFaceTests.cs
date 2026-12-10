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
#if DEBUG
  /// <summary>Checks that the sample suspends reflow and releases only the flags it changed.</summary>
  [Fact]
  public void ExplicitHindiProbeLines_RestoreOriginalFlowAndPreserveLiveStyle()
  {
    const TextFlags original = TextFlags.WordWrap | TextFlags.AutoAdjustNodeSize | TextFlags.Ellipsis | TextFlags.Bold;
    var sample = HindiTalkProbeSample.GetExplicitLineFlags(original);

    Assert.Equal(TextFlags.MultiLine | TextFlags.Bold, sample);
    Assert.Equal(
        TextFlags.WordWrap | TextFlags.AutoAdjustNodeSize | TextFlags.Ellipsis | TextFlags.Italic,
        HindiTalkProbeSample.RestoreTextFlags(original, (sample & ~TextFlags.Bold) | TextFlags.Italic));
    Assert.Equal(
        TextFlags.MultiLine | TextFlags.FontCache,
        HindiTalkProbeSample.RestoreTextFlags(TextFlags.MultiLine, TextFlags.MultiLine | TextFlags.FontCache));
  }

  /// <summary>Checks that DirectWrite applies conjunct shaping to a Devanagari word.</summary>
  [Fact]
  public void RasterizeHindiProbe_ConjunctUsesPositionedGlyphRun()
  {
    const int pixelSize = 24;
    var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansDevanagari-Medium.ttf");
    var word = Assert.Single(HindiTalkProbeSample.Words, entry => entry.Text == "प्रश्न");
    var masks = NativeFontRasterizer.RasterizeHindiProbe(path, pixelSize, CancellationToken.None);
    var scalars = word.Text.EnumerateRunes().ToArray();
    var independent = NativeFontRasterizer.Rasterize(path, pixelSize, scalars.Distinct().ToArray());

    Assert.Equal(HindiTalkProbeSample.Words.Count, masks.Count);
    Assert.All(masks.Values, mask =>
    {
      Assert.True(mask.Advance > 0);
      Assert.Contains(mask.Alpha, coverage => coverage != 0);
    });
    Assert.True(masks[word.Glyph].Advance < scalars.Sum(scalar => independent[scalar].Advance));
  }

  /// <summary>Checks that the Hindi probe consumes only complete sample words.</summary>
  [Fact]
  public void Compose_HindiProbe_MatchesOnlyACompleteSampleWord()
  {
    var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansDevanagari-Medium.ttf");
    var word = Assert.Single(HindiTalkProbeSample.Words, entry => entry.Text == "किताब");
    var selection = new NativeFontSelection(HindiTalkProbeSample.LanguageId, FontType.Axis, null, path)
    {
      HindiTalkProbe = true,
      GameGlyphFallbackCharacters = "\uFDD0",
    };
    var original = CreateNativeFace(36);
    using var atlas = new NativeFontAtlas(1024, 1024);
    using var face = new NativeFontFace(&original, selection, atlas, path);
    var line = Encoding.UTF8.GetBytes("किताब.\0");
    var truncated = Encoding.UTF8.GetBytes("कि\0");
    var longer = Encoding.UTF8.GetBytes("किताबें\0");

    fixed (byte* text = line)
    fixed (byte* shortText = truncated)
    fixed (byte* longerText = longer)
    {
      Assert.Equal(word.Utf8.Length - 3, face.Compose(text, out var start, out var length, out var key));
      Assert.Equal(word.InitialKey, start);
      Assert.Equal(3, length);
      Assert.Equal(NativeFontFace.ToKey(word.Glyph), key);
      Assert.True(face.FindGlyph(key) != null);
      Assert.Equal(0, face.Compose(shortText, out _, out _, out _));
      Assert.Equal(0, face.Compose(longerText, out _, out _, out _));
    }
  }
#endif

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

  /// <summary>Checks that automatic fallback only adds approved missing glyphs and keeps native font metrics.</summary>
  [Fact]
  public void Prepare_AutomaticFallback_PreservesGameMetricsAndPacksOnlyMissingGlyph()
  {
    var selected = new NativeFontSelection(80, FontType.Axis, null, GetFontPath()) { GameGlyphFallbackCharacters = "A\u0141" };
    var missing = new Rune('\u0141');
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    var secondary = CreateNativeFace(9.6f);
    original.Secondary = &secondary;
    original.SecondaryRatio = 0.8f;
    original.KerningCount = 3;
    using var face = new NativeFontFace(&original, selected, atlas, GetFontPath(), include: rune => rune.Value != 'A');

    Assert.Equal(1, face.GlyphCount);
    Assert.True(face.FindGlyph(NativeFontFace.ToKey(missing)) != null);
    Assert.True(face.FindGlyph('A') == null);
    Assert.True(face.FindGlyph(NativeFontFace.ToKey(new Rune('\u1EC7'))) == null);
    Assert.True(face.FindGlyph(0xEE8080) == null); // U+E000
    Assert.True(face.Copy->Secondary == null);
    Assert.Equal(0f, face.Copy->SecondaryRatio);
    Assert.True(original.Secondary == &secondary);
    Assert.Equal(0.8f, original.SecondaryRatio);
    Assert.Equal(original.KerningCount, face.Copy->KerningCount);
    Assert.Equal(original.LineHeight, face.Copy->LineHeight);
  }

  /// <summary>Checks that a face backed by plugin glyphs disables native secondary indexing.</summary>
  /// <param name="languageId">The target language.</param>
  /// <param name="character">A glyph served from the plugin atlas.</param>
  /// <param name="automaticFallback">Whether the original primary kerning is retained.</param>
  [Theory]
  [InlineData(37, '\u03AC', true)]
  [InlineData(171, '\u0458', true)]
  [InlineData(80, '\u0141', false)]
  public void Bind_FaceWithAtlasGlyphs_DisablesSecondaryIndexing(
      int languageId, char character, bool automaticFallback)
  {
    var selection = new NativeFontSelection(languageId, FontType.Axis, null, GetFontPath())
    {
      GameGlyphFallbackCharacters = automaticFallback ? character.ToString() : null,
    };
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    var secondary = CreateNativeFace(9.6f);
    original.Secondary = &secondary;
    original.SecondaryRatio = 0.8f;
    original.KerningCount = 3;
    using var face = new NativeFontFace(
        NativeFontMetrics.Capture(&original), selection, atlas, GetFontPath(), [new Rune(character)]);

    face.Bind(&original);

    Assert.True(face.FindGlyph(NativeFontFace.ToKey(new Rune(character))) != null);
    Assert.True(face.Copy->Secondary == null);
    Assert.Equal(0f, face.Copy->SecondaryRatio);
    Assert.Equal(automaticFallback ? 3u : 0u, face.Copy->KerningCount);
    Assert.True(original.Secondary == &secondary);
    Assert.Equal(0.8f, original.SecondaryRatio);
  }

  /// <summary>Checks that a decomposed Korean syllable uses the precomposed mask from bundled Noto.</summary>
  /// <param name="syllable">The precomposed glyph available in the atlas.</param>
  /// <param name="suffixBytes">The number of bytes after the leading jamo.</param>
  [Theory]
  [InlineData('\uAC00', 3)]
  [InlineData('\uAC01', 6)]
  public void Compose_ModernHangulJamo_UsesPrecomposedFallback(char syllable, int suffixBytes)
  {
    var bundled = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansCJKkr-Regular.otf");
    var selected = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansGujarati-Medium.ttf");
    var selection = new NativeFontSelection(Echoglossian.KoreanLanguageId, FontType.Axis, null, selected);
    using var atlas = new NativeFontAtlas(1024, 1024, packedChannels: true);
    var original = CreateNativeFace(12);
    var requested = new Rune(syllable);
    using var face = new NativeFontFace(&original, selection, atlas, bundled, [requested]);
    var decomposed = syllable.ToString().Normalize(NormalizationForm.FormD);
    var bytes = Encoding.UTF8.GetBytes(decomposed + "\0");

    fixed (byte* text = bytes)
    {
      Assert.Equal(suffixBytes, face.Compose(text, out var leading, out var leadingLength, out var composed));
      Assert.Equal(NativeFontFace.ToKey(new Rune('\u1100')), leading);
      Assert.Equal(3, leadingLength);
      Assert.Equal(NativeFontFace.ToKey(requested), composed);
      Assert.True(face.FindGlyph(composed) != null);
    }
  }

  /// <summary>Checks that Japanese kana with decomposed voicing can use a precomposed CJK glyph.</summary>
  [Fact]
  public void Compose_DecomposedKana_UsesTheVoicedFallbackGlyph()
  {
    var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSansCJKkr-Regular.otf");
    const char voicedKana = '\u304C';
    var selection = new NativeFontSelection(50, FontType.Jupiter, null, path)
    {
      GameGlyphFallbackCharacters = voicedKana.ToString(),
    };
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    using var face = new NativeFontFace(&original, selection, atlas, path);
    var bytes = Encoding.UTF8.GetBytes("\u304B\u3099\0");
    fixed (byte* text = bytes)
    {
      Assert.Equal(3, face.Compose(text, out _, out _, out var composed));
      Assert.Equal(NativeFontFace.ToKey(new Rune(voicedKana)), composed);
      Assert.True(face.FindGlyph(composed) != null);
    }
  }

  /// <summary>Checks that fully covered variants need neither a copy nor a texture page.</summary>
  [Fact]
  public void Prepare_AutomaticFallbackWithFullCoverage_LeavesNoCopyOrPage()
  {
    var selected = new NativeFontSelection(80, FontType.Axis, null, GetFontPath()) { GameGlyphFallbackCharacters = "A" };
    using var atlas = new NativeFontAtlas(1024, 1024);
    var original = CreateNativeFace(12);
    using var face = new NativeFontFace(&original, selected, atlas, GetFontPath(), include: _ => false);

    Assert.True(face.Copy == null);
    Assert.Equal(0, face.GlyphCount);
    Assert.Equal(0, atlas.PageCount);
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
