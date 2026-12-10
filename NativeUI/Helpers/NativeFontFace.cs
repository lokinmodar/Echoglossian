// <copyright file="NativeFontFace.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;
using Glyph = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Glyph;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Owns one native game font copy and the glyphs supplied by the replacement face.</summary>
internal sealed unsafe class NativeFontFace : IDisposable
{
  private readonly Dictionary<uint, int> glyphIndices;
  private readonly Dictionary<(uint Base, uint First, uint Second), uint> compositions;
  private readonly HashSet<uint> compositionStarters;
  private Glyph* glyphs;
  private int atlasPagesUsed;
#if DEBUG
  private readonly bool hindiTalkProbe;
#endif

  /// <summary>Builds one face at the native variant's pixel size.</summary>
  /// <param name="original">The game-owned font.</param>
  /// <param name="selection">The selected replacement font.</param>
  /// <param name="atlas">The additional pages shared by these variants.</param>
  /// <param name="fallbackPath">The bundled font supplying missing ordinary glyphs.</param>
  /// <param name="characters">The glyph subset for a numeric game face, or null for ordinary text.</param>
  /// <param name="include">Restricts rasterization to missing glyphs in an automatic fallback.</param>
  public NativeFontFace(
      Font* original,
      NativeFontSelection selection,
      NativeFontAtlas atlas,
      string fallbackPath,
      IReadOnlyCollection<Rune>? characters = null,
      Predicate<Rune>? include = null)
      : this(NativeFontMetrics.Capture(original), selection, atlas, fallbackPath, characters, include)
  {
    try
    {
      this.Bind(original);
    }
    catch
    {
      this.Dispose();
      throw;
    }
  }

  /// <summary>Rasterizes and packs a variant with no reference to a live game font.</summary>
  /// <param name="metrics">The captured geometry and texture slot count.</param>
  /// <param name="selection">The selected replacement font.</param>
  /// <param name="atlas">The pages shared by compatible variant sizes.</param>
  /// <param name="fallbackPath">The bundled font supplying missing ordinary glyphs.</param>
  /// <param name="characters">The requested subset, or null for ordinary text.</param>
  /// <param name="include">An optional filter for available glyphs.</param>
  /// <param name="cancellationToken">Cancels work between glyphs.</param>
  public NativeFontFace(
      NativeFontMetrics metrics,
      NativeFontSelection selection,
      NativeFontAtlas atlas,
      string fallbackPath,
      IReadOnlyCollection<Rune>? characters,
      Predicate<Rune>? include = null,
      CancellationToken cancellationToken = default)
  {
    this.Atlas = atlas;
    this.FillMissingGameGlyphs = selection.FillMissingGameGlyphs;
    this.compositions = new();
    this.compositionStarters = new();
    if (characters == null && (selection.GameGlyphFallbackCharacters ?? selection.ReplacementCharacters) is { } repertoire)
    {
      characters = repertoire.EnumerateRunes().Distinct().ToArray();
    }

#if DEBUG
    this.hindiTalkProbe = selection.HindiTalkProbe;
#endif
    var masks = NativeFontRasterizer.Rasterize(
        selection,
        metrics.Size,
        characters,
        this.FillMissingGameGlyphs ? null : fallbackPath,
        include,
        cancellationToken);
    this.glyphIndices = new Dictionary<uint, int>(masks.Count);
    if (masks.Count == 0)
    {
      if (!this.FillMissingGameGlyphs)
      {
        throw new InvalidDataException("The selected font has no glyphs for this game family.");
      }

      return;
    }
    try
    {
      this.glyphs = (Glyph*)NativeMemory.Alloc((nuint)masks.Count, (nuint)sizeof(Glyph));

      foreach (var (character, mask) in masks.OrderByDescending(pair => pair.Value.Height))
      {
        cancellationToken.ThrowIfCancellationRequested();
        var key = ToKey(character);
        var index = this.glyphIndices.Count;
        var glyph = atlas.Add(key, metrics, mask);
        this.glyphs[index] = glyph;
        this.glyphIndices.Add(key, index);
        this.atlasPagesUsed = Math.Max(this.atlasPagesUsed, glyph.TextureIndex - metrics.TextureCount + 1);

        var sequence = character.ToString().Normalize(NormalizationForm.FormD)
            .EnumerateRunes().ToArray();
        var hangulSyllable = selection.LanguageId == Echoglossian.KoreanLanguageId &&
            character.Value is >= 0xAC00 and <= 0xD7A3;
        if (sequence.Length is 2 or 3 && (hangulSyllable || sequence.Skip(1).All(
            rune => Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)))
        {
          var baseKey = ToKey(sequence[0]);
          var first = ToKey(sequence[1]);
          var second = sequence.Length == 3 ? ToKey(sequence[2]) : 0;
          this.compositions.TryAdd((baseKey, first, second), key);
          this.compositionStarters.Add(baseKey);
        }
      }
    }
    catch
    {
      this.Dispose();
      throw;
    }
  }

  /// <summary>Copies immutable layout data so another native face can use the same atlas locations.</summary>
  /// <param name="prepared">An unbound face with matching metrics and character coverage.</param>
  private NativeFontFace(NativeFontFace prepared)
  {
    this.Atlas = prepared.Atlas;
    this.FillMissingGameGlyphs = prepared.FillMissingGameGlyphs;
    this.glyphIndices = prepared.glyphIndices;
    this.compositions = prepared.compositions;
    this.compositionStarters = prepared.compositionStarters;
    this.atlasPagesUsed = prepared.atlasPagesUsed;
#if DEBUG
    this.hindiTalkProbe = prepared.hindiTalkProbe;
#endif
    var bytes = checked((nuint)this.GlyphCount * (nuint)sizeof(Glyph));
    this.glyphs = (Glyph*)NativeMemory.Alloc(bytes);
    NativeMemory.Copy(prepared.glyphs, this.glyphs, bytes);
  }

  /// <summary>Creates an independently owned native glyph array for a matching variant.</summary>
  /// <returns>An unbound face with the same immutable layout and atlas positions.</returns>
  internal NativeFontFace CopyPreparedGlyphs() => new(this);

  /// <summary>Gets the game-owned font that supplies native glyphs and textures.</summary>
  public Font* Original { get; private set; }

  /// <summary>Gets the copy consumed by the renderer while the replacement is active.</summary>
  public Font* Copy { get; private set; }

  /// <summary>Gets the atlas shared by this group of fonts.</summary>
  public NativeFontAtlas Atlas { get; }

  /// <summary>Gets whether the font only provides glyphs missing from the game.</summary>
  public bool FillMissingGameGlyphs { get; }

  /// <summary>Gets the number of ordinary glyphs rasterized for this face.</summary>
  public int GlyphCount => this.glyphIndices.Count;

  /// <summary>Copies the live game font on the framework thread after verifying its metrics.</summary>
  /// <param name="original">The original loaded variant.</param>
  public void Bind(Font* original)
  {
    this.Original = original;
    if (this.GlyphCount == 0)
    {
      return;
    }

    this.Copy = (Font*)NativeMemory.Alloc((nuint)sizeof(Font));
    *this.Copy = *original;

    // Native layout indexes Secondary by the primary glyph's position in Font.Glyphs.
    // Glyphs returned from the plugin atlas live in a separate allocation.
    this.Copy->Secondary = null;
    this.Copy->SecondaryRatio = 0;
    if (!this.FillMissingGameGlyphs)
    {
      this.Copy->Kerning = null;
      this.Copy->KerningCount = 0;
    }
  }

  /// <summary>Appends the uploaded atlas without changing the original texture slots.</summary>
  public void AttachTextures()
  {
    var firstSlot = this.Original->TextureCount;
    for (var pageIndex = 0; pageIndex < this.atlasPagesUsed; pageIndex++)
    {
      this.Copy->Textures[firstSlot + pageIndex] = this.Atlas.GetTexture(pageIndex);
    }

    this.Copy->TextureCount = (ushort)(firstSlot + this.atlasPagesUsed);
  }

  /// <summary>Finds a replacement using the same packed UTF-8 key as the game.</summary>
  /// <param name="key">The packed key.</param>
  /// <returns>The replacement glyph, or null when the original game lookup applies.</returns>
  public Glyph* FindGlyph(uint key)
  {
    return this.glyphIndices.TryGetValue(key, out var index) ? this.glyphs + index : null;
  }

  /// <summary>Finds a precomposed equivalent for canonical marks or a modern Hangul sequence.</summary>
  /// <param name="text">The current UTF-8 character and its following bytes.</param>
  /// <param name="baseKey">The first character's packed UTF-8 key.</param>
  /// <param name="baseLength">The width of the first character in bytes.</param>
  /// <param name="composedKey">The replacement glyph to select.</param>
  /// <returns>The number of suffix bytes this glyph consumes, or zero.</returns>
  public int Compose(byte* text, out uint baseKey, out int baseLength, out uint composedKey)
  {
    baseKey = ReadKey(text, out baseLength);
    composedKey = 0;
#if DEBUG
    if (this.hindiTalkProbe)
    {
      return HindiTalkProbeSample.MatchWord(text, baseKey, baseLength, out composedKey);
    }
#endif

    if (!this.compositionStarters.Contains(baseKey))
    {
      return 0;
    }

    var first = ReadKey(text + baseLength, out var firstLength);
    // A suffix can start with a combining diacritic, Hangul medial jamo, or kana mark.
    if (first is not (>= 0xCC80 and <= 0xCDAF) and not (>= 0xE185A1 and <= 0xE185B5) and not (0xE38299 or 0xE3829A))
    {
      return 0;
    }

    var second = ReadKey(text + baseLength + firstLength, out var secondLength);
    if (this.compositions.TryGetValue((baseKey, first, second), out composedKey))
    {
      return firstLength + secondLength;
    }

    return this.compositions.TryGetValue((baseKey, first, 0), out composedKey) ? firstLength : 0;
  }

  /// <inheritdoc />
  public void Dispose()
  {
    NativeMemory.Free(this.Copy);
    NativeMemory.Free(this.glyphs);
    this.Copy = null;
    this.glyphs = null;
  }

  /// <summary>Converts a Unicode scalar to the game's big-endian packed UTF-8 key.</summary>
  /// <param name="rune">The scalar to encode.</param>
  /// <returns>The packed key.</returns>
  internal static uint ToKey(Rune rune)
  {
    Span<byte> utf8 = stackalloc byte[4];
    var size = rune.EncodeToUtf8(utf8);
    var result = 0u;
    foreach (var value in utf8[..size])
    {
      result = (result << 8) | value;
    }

    return result;
  }

  /// <summary>Reads one UTF-8 key without crossing a terminator or macro introducer.</summary>
  /// <param name="text">The character position.</param>
  /// <param name="length">The number of valid character bytes.</param>
  /// <returns>The packed key, or zero at a terminator, macro or invalid sequence.</returns>
  private static uint ReadKey(byte* text, out int length)
  {
    length = 0;
    var lead = *text;
    var size = lead switch
    {
      >= 0x20 and < 0x80 => 1,
      >= 0xC2 and < 0xE0 => 2,
      >= 0xE0 and < 0xF0 => 3,
      >= 0xF0 and <= 0xF4 => 4,
      _ => 0,
    };
    if (size == 0)
    {
      return 0;
    }

    uint key = lead;
    for (var i = 1; i < size; i++)
    {
      var next = text[i];
      if ((next & 0xC0) != 0x80)
      {
        return 0;
      }

      key = (key << 8) | next;
    }

    length = size;
    return key;
  }
}
