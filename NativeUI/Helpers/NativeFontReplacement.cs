// <copyright file="NativeFontReplacement.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Hooking;

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;
using FontSet = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.FontSet;
using Glyph = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Glyph;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Owns a generation of configured native font replacements.</summary>
internal sealed unsafe class NativeFontReplacement : IDisposable
{
  private const string LogScope = "NativeFontReplacement";
  private const ushort FirstComponentNodeType = 1000;

  [ThreadStatic]
  private static Composition currentComposition;

  private readonly AtkFontManager* manager;
  private readonly Dictionary<(nint Set, nint Font), NativeFontFace> originals = new();
  private readonly Dictionary<nint, NativeFontFace> copies = new();
  private readonly List<NativeFontAtlas> atlases = new();
  private readonly HashSet<FontType> replacedFamilies = new();
  private Hook<PickNativeFont>? pickFont;
  private Hook<FontSet.Delegates.GetGlyph>? getGlyph;
  private Hook<AtkFontAnalyzerBase.Delegates.LayOutCharacter>? layOutCharacter;
  private Hook<AtkTextNode.Delegates.BuildFontCache>? buildCache;
  private Hook<AtkFontManager.Delegates.BuildFont>? buildFont;
  private Hook<AtkFontManager.Delegates.UnloadFonts>? unloadFonts;
  private bool active;
  private bool invalidated;
  private bool published;
  private bool disposed;
  private long glyphHits;
  private long composedClusters;

  /// <summary>Prepares configured families and publishes the replacement once their texture pages are ready.</summary>
  /// <param name="selections">The requested native font families and their sources.</param>
  /// <param name="interop">Dalamud's native hook service.</param>
  /// <param name="textures">Dalamud's texture service.</param>
  /// <param name="fallbackPath">The bundled font supplying missing ordinary glyphs.</param>
  /// <param name="onRejected">Reports a configured family that could not be prepared.</param>
  public NativeFontReplacement(
      IReadOnlyList<NativeFontSelection> selections,
      IGameInteropProvider interop,
      ITextureProvider textures,
      string fallbackPath,
      Action<FontType> onRejected)
  {
    var stage = AtkStage.Instance();
    this.manager = stage == null ? null : stage->AtkFontManager;
    if (this.manager == null || this.manager->Fonts == null || this.manager->FontSets == null ||
        stage->RaptureAtkUnitManager == null)
    {
      throw new InvalidOperationException("The game font manager is unavailable.");
    }

    try
    {
      if (AtkTextNode.Addresses.FreeFontCache.Value == 0 ||
          FontSet.Addresses.GetGlyph.Value == 0)
      {
        throw new InvalidOperationException("Native glyph lookup or font cache release is unavailable.");
      }

      var table = AtkFontManager.GameFontTable();
      if (table == null)
      {
        throw new InvalidOperationException("The native game font table is unavailable.");
      }

      foreach (var selection in selections)
      {
        try
        {
          this.PrepareFamily(selection, table, textures, fallbackPath);
        }
        catch (Exception exception)
        {
          PluginRuntimeLog.Warning(LogScope, $"Font selection for {selection.Family} failed: {exception.Message}");
          if (!selection.FillMissingGameGlyphs)
          {
            onRejected(selection.Family);
          }
        }
      }

      if (this.originals.Count == 0)
      {
        return;
      }
      this.getGlyph = interop.HookFromAddress<FontSet.Delegates.GetGlyph>(
          FontSet.Addresses.GetGlyph.Value,
          this.GetGlyph);
      this.pickFont = interop.HookFromAddress<PickNativeFont>(
          FontSet.Addresses.PickFont.Value,
          this.PickFont);
      this.layOutCharacter = interop.HookFromAddress<AtkFontAnalyzerBase.Delegates.LayOutCharacter>(
          AtkFontAnalyzerBase.Addresses.LayOutCharacter.Value,
          this.LayOutCharacter);
      this.buildCache = interop.HookFromAddress<AtkTextNode.Delegates.BuildFontCache>(
          AtkTextNode.Addresses.BuildFontCache.Value,
          this.BuildFontCache);
      this.buildFont = interop.HookFromAddress<AtkFontManager.Delegates.BuildFont>(
          AtkFontManager.Addresses.BuildFont.Value,
          this.BuildFont);
      this.unloadFonts = interop.HookFromAddress<AtkFontManager.Delegates.UnloadFonts>(
          AtkFontManager.Addresses.UnloadFonts.Value,
          this.UnloadFonts);

      this.unloadFonts.Enable();
      this.buildFont.Enable();
      this.buildCache.Enable();
      this.layOutCharacter.Enable();
      this.getGlyph.Enable();
      this.pickFont.Enable();

      // Existing caches may contain layout calculated using the original metrics.
      this.published = true;
      this.RefreshFontCaches(stage->RaptureAtkUnitManager, rebuild: false);
      Volatile.Write(ref this.active, true);
      PluginRuntimeLog.Information(
          LogScope,
          $"Enabled replacements for {this.originals.Count} faces from {this.replacedFamilies.Count} game font families " +
          $"with {this.atlases.Sum(atlas => atlas.PageCount)} texture pages.");
    }
    catch
    {
      this.Dispose();
      throw;
    }
  }

  /// <summary>Gets whether the client can still select the replacement.</summary>
  public bool IsActive => Volatile.Read(ref this.active);

  /// <summary>Gets whether the owning game font generation was unloaded or rebuilt.</summary>
  public bool IsInvalidated => Volatile.Read(ref this.invalidated);

  /// <summary>Restores selection and caches before releasing the detached resources.</summary>
  public void Dispose()
  {
    if (this.disposed)
    {
      return;
    }

    this.disposed = true;
    Volatile.Write(ref this.active, false);

    try
    {
      if (this.published && FrameworkAccessGuard.IsClientReadyForFrameworkAccess() &&
          !FrameworkInterface.IsFrameworkUnloading)
      {
        var stage = AtkStage.Instance();
        if (stage != null && stage->AtkFontManager == this.manager)
        {
          this.ForgetCachedCopies(this.manager);
          if (stage->RaptureAtkUnitManager != null)
          {
            this.RefreshFontCaches(stage->RaptureAtkUnitManager, rebuild: true);
          }
        }
      }
    }
    finally
    {
      this.pickFont?.Dispose();
      this.getGlyph?.Dispose();
      this.layOutCharacter?.Dispose();
      this.buildCache?.Dispose();
      this.buildFont?.Dispose();
      this.unloadFonts?.Dispose();

      foreach (var face in this.originals.Values)
      {
        face.Dispose();
      }

      foreach (var atlas in this.atlases)
      {
        atlas.Dispose();
      }
    }

    if (this.published)
    {
      PluginRuntimeLog.Information(
          LogScope,
          $"Disabled custom fonts after {this.glyphHits} replacement glyph lookups and " +
          $"{this.composedClusters} canonical compositions.");
    }
  }

  /// <summary>Prepares a family's variants as one unit so that a failed source leaves that family native.</summary>
  /// <param name="selection">The requested family and font source.</param>
  /// <param name="table">The current game font table.</param>
  /// <param name="textures">Dalamud's texture service.</param>
  /// <param name="fallbackPath">The bundled font supplying missing ordinary glyphs.</param>
  private void PrepareFamily(
      NativeFontSelection selection,
      AtkFontManager.FontTableEntry* table,
      ITextureProvider textures,
      string fallbackPath)
  {
    var family = selection.Family;
    var set = this.manager->FontSets + (int)family;
    var atlases = new Dictionary<(int Width, int Height), NativeFontAtlas>();
    var variants = new List<(int Index, string Name, int TextureCount)>();
    var faces = new List<NativeFontFace>();
    try
    {
      var count = Math.Min((int)this.manager->FontCount, AtkFontManager.FontTableEntry.Count);
      for (var index = 0; index < count; index++)
      {
        var original = this.manager->Fonts + index;
        var name = table[index].FdtName.ToString();
        if (!IsFamilyVariant(family, name) ||
            !original->Flags.HasFlag(AtkFontManager.FontFlags.Ready))
        {
          continue;
        }

        if (original->TextureCount >= Font.MaxTextures)
        {
          throw new InvalidOperationException($"{name} has no free texture slots ({original->TextureCount}/{Font.MaxTextures} used).");
        }

        if (!float.IsFinite(original->Size) || original->Size is < 4 or > 128)
        {
          throw new InvalidOperationException($"{name} has an incompatible size.");
        }

        variants.Add((index, name, original->TextureCount));
      }

      if (variants.Count == 0)
      {
        throw new InvalidOperationException("The game has not loaded a compatible variant of this font family.");
      }

      // Pack the variants that can address fewer atlas pages before the variants with more free slots.
      foreach (var (index, name, _) in variants.OrderByDescending(variant => variant.TextureCount))
      {
        var original = this.manager->Fonts + index;
        var numericVariant = family == FontType.Miedinger ||
            name.Equals("Jupiter_45.fdt", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Jupiter_90.fdt", StringComparison.OrdinalIgnoreCase);
        if (numericVariant && selection.FillMissingGameGlyphs)
        {
          continue;
        }

        var size = (Width: (int)original->TextureWidth, Height: (int)original->TextureHeight);
        if (!atlases.TryGetValue(size, out var atlas))
        {
          atlas = new NativeFontAtlas(size.Width, size.Height);
          atlases.Add(size, atlas);
        }

        Rune[]? characters = numericVariant
            ? "0123456789+-.".EnumerateRunes().ToArray()
            : null;
        try
        {
          Predicate<Rune>? include = selection.FillMissingGameGlyphs
              ? rune => !HasExactGlyph(set, original, rune)
              : null;
          var face = new NativeFontFace(original, selection, atlas, fallbackPath, characters, include);
          if (face.GlyphCount == 0)
          {
            face.Dispose();
            continue;
          }

          faces.Add(face);
        }
        catch (InvalidDataException exception)
        {
          throw new InvalidDataException($"{name}: {exception.Message}", exception);
        }
      }

      if (faces.Count == 0)
      {
        return;
      }

      foreach (var atlas in atlases.Values)
      {
        atlas.Upload(textures);
      }

      foreach (var face in faces)
      {
        face.AttachTextures();
        this.originals.Add(((nint)set, (nint)face.Original), face);
        this.copies.Add((nint)face.Copy, face);
      }

      var faceCount = faces.Count;
      var pageCount = atlases.Values.Sum(atlas => atlas.PageCount);
      this.atlases.AddRange(atlases.Values);
      this.replacedFamilies.Add(family);
      faces.Clear();
      atlases.Clear();
      var operation = selection.FillMissingGameGlyphs ? "glyph fallback" : "font replacement";
      PluginRuntimeLog.Information(
          LogScope,
          $"Prepared {family} {operation}: {faceCount} faces using {pageCount} texture pages.");
    }
    finally
    {
      foreach (var face in faces)
      {
        face.Dispose();
      }

      foreach (var atlas in atlases.Values)
      {
        atlas.Dispose();
      }
    }
  }

  /// <summary>Verifies exact coverage because the native lookup may return a substitute glyph.</summary>
  /// <param name="set">The native family for the lookup.</param>
  /// <param name="font">The original loaded variant.</param>
  /// <param name="rune">The character to check.</param>
  /// <returns>Whether the lookup returned the requested code point.</returns>
  private static bool HasExactGlyph(FontSet* set, Font* font, Rune rune)
  {
    var key = NativeFontFace.ToKey(rune);
    var glyph = set->GetGlyph(key, font);
    return glyph != null && glyph->Utf8Value == key;
  }

  /// <summary>Identifies a native variant by the stable FDT prefix in the game font table.</summary>
  /// <param name="family">The configured game font family.</param>
  /// <param name="name">The native FDT filename.</param>
  /// <returns>Whether this family may select the variant.</returns>
  internal static bool IsFamilyVariant(FontType family, string name)
  {
    return family switch
    {
      FontType.Axis => name.StartsWith("Axis_", StringComparison.OrdinalIgnoreCase),
      FontType.Miedinger => name.StartsWith("Meidinger_", StringComparison.OrdinalIgnoreCase) ||
          name.StartsWith("Miedinger_", StringComparison.OrdinalIgnoreCase),
      FontType.MiedingerMed => name.StartsWith("MiedingerMid_", StringComparison.OrdinalIgnoreCase),
      FontType.TrumpGothic => name.StartsWith("TrumpGothic_", StringComparison.OrdinalIgnoreCase),
      FontType.Jupiter or FontType.JupiterLarge =>
          name.StartsWith("Jupiter_", StringComparison.OrdinalIgnoreCase),
      _ => false,
    };
  }

  /// <summary>Selects the copy after the game chooses the original family and size.</summary>
  /// <param name="set">The game's requested font set.</param>
  /// <param name="useCache">Whether the game may reuse the current selection.</param>
  /// <returns>The native font for the renderer to consume.</returns>
  private Font* PickFont(FontSet* set, bool useCache)
  {
    var original = this.pickFont!.Original(set, useCache);
    if (this.copies.TryGetValue((nint)original, out var cached))
    {
      original = cached.Original;
    }

    if (!this.IsActive ||
        !FrameworkInterface.IsInFrameworkUpdateThread ||
        !this.originals.TryGetValue(((nint)set, (nint)original), out var face))
    {
      return original;
    }

    set->CurrentFont = face.Copy;
    return face.Copy;
  }

  /// <summary>Looks up ordinary text in the replacement and other glyphs in the original game face.</summary>
  /// <param name="set">The native font set.</param>
  /// <param name="key">The game's packed UTF-8 key.</param>
  /// <param name="font">The selected font pointer.</param>
  /// <returns>The glyph chosen for this lookup.</returns>
  private Glyph* GetGlyph(FontSet* set, uint key, Font* font)
  {
    if (!this.copies.TryGetValue((nint)font, out var face))
    {
      return this.getGlyph!.Original(set, key, font);
    }

    if (this.IsActive && FrameworkInterface.IsInFrameworkUpdateThread)
    {
      var compose = ReferenceEquals(currentComposition.Face, face) && currentComposition.BaseKey == key;
      var glyphKey = compose ? currentComposition.ComposedKey : key;
      var glyph = face.FindGlyph(glyphKey);
      if (glyph != null)
      {
        if (face.FillMissingGameGlyphs)
        {
          var originalGlyph = this.getGlyph!.Original(set, glyphKey, face.Original);
          if (originalGlyph != null && originalGlyph->Utf8Value == glyphKey)
          {
            if (compose)
            {
              currentComposition.Used = true;
            }

            return originalGlyph;
          }
        }

        if (compose)
        {
          currentComposition.Used = true;
        }

        this.glyphHits++;
        return glyph;
      }
    }

    return this.getGlyph!.Original(set, key, face.Original);
  }

  /// <summary>Uses the composed glyph during native layout and consumes the marks with that character.</summary>
  /// <param name="analyzer">The native layout or measurement analyzer.</param>
  /// <param name="text">The live UTF-8 cursor.</param>
  /// <param name="state">The original analysis state.</param>
  /// <returns>The native layout return pointer.</returns>
  private byte* LayOutCharacter(AtkFontAnalyzerBase* analyzer, byte** text, AtkFontAnalyzerState* state)
  {
    if (!this.IsActive || !FrameworkInterface.IsInFrameworkUpdateThread ||
        !this.copies.TryGetValue((nint)analyzer->Font, out var face) ||
        text == null || *text == null)
    {
      return this.layOutCharacter!.Original(analyzer, text, state);
    }

    var start = *text;
    var suffixLength = face.Compose(start, out var key, out var baseLength, out var composed);
    if (suffixLength == 0)
    {
      return this.layOutCharacter!.Original(analyzer, text, state);
    }

    var outer = currentComposition;
    currentComposition = new Composition { Face = face, BaseKey = key, ComposedKey = composed };
    try
    {
      var result = this.layOutCharacter!.Original(analyzer, text, state);
      var baseEnd = start + baseLength;
      if (currentComposition.Used && *text == baseEnd)
      {
        *text += suffixLength;
        this.composedClusters++;
        return result == baseEnd ? *text : result;
      }

      return result;
    }
    finally
    {
      currentComposition = outer;
    }
  }

  /// <summary>Prevents caches for custom families from storing temporary font or glyph pointers.</summary>
  /// <param name="node">The node whose cache the game is preparing.</param>
  private void BuildFontCache(AtkTextNode* node)
  {
    if (this.IsActive && node != null && this.replacedFamilies.Contains(node->FontType))
    {
      node->FreeFontCache();
      return;
    }

    this.buildCache!.Original(node);
  }

  /// <summary>Stops the replacement before the original manager rebuilds a font.</summary>
  /// <param name="fontManager">The manager that will rebuild a slot.</param>
  /// <param name="index">The native font slot.</param>
  /// <returns>The game's build result.</returns>
  private int BuildFont(AtkFontManager* fontManager, ushort index)
  {
    this.SuspendForFontChange(fontManager);
    return this.buildFont!.Original(fontManager, index);
  }

  /// <summary>Stops the replacement before the original manager unloads its resources.</summary>
  /// <param name="fontManager">The manager releasing its fonts.</param>
  /// <returns>The game's unload result.</returns>
  private int UnloadFonts(AtkFontManager* fontManager)
  {
    this.SuspendForFontChange(fontManager);
    return this.unloadFonts!.Original(fontManager);
  }

  /// <summary>Withholds the replacement as soon as the original font generation changes.</summary>
  /// <param name="fontManager">The manager being changed by the client.</param>
  private void SuspendForFontChange(AtkFontManager* fontManager)
  {
    if (fontManager == this.manager && this.IsActive)
    {
      Volatile.Write(ref this.active, false);
      Volatile.Write(ref this.invalidated, true);
      this.ForgetCachedCopies(fontManager);
    }
  }

  /// <summary>Clears the game's shared cached choice if it references one of our copies.</summary>
  /// <param name="fontManager">The still-live native font manager.</param>
  private void ForgetCachedCopies(AtkFontManager* fontManager)
  {
    if (fontManager->FontSets == null)
    {
      return;
    }

    foreach (var family in this.replacedFamilies)
    {
      var set = &fontManager->FontSets[(int)family];
      if (this.copies.ContainsKey((nint)set->CurrentFont))
      {
        set->CurrentFont = null;
        set->CurrentFontSize = 0;
      }
    }
  }

  /// <summary>Refreshes the caches of the replaced families in currently loaded addons.</summary>
  /// <param name="unitManager">The live addon manager.</param>
  /// <param name="rebuild">Whether to restore original caches.</param>
  private void RefreshFontCaches(RaptureAtkUnitManager* unitManager, bool rebuild)
  {
    ref var loaded = ref unitManager->AtkUnitManager.AllLoadedUnitsList;
    var entries = loaded.Entries;
    for (var i = 0; i < Math.Min(loaded.Count, entries.Length); i++)
    {
      var addon = entries[i].Value;
      if (addon != null)
      {
        this.RefreshFontCaches(&addon->UldManager, rebuild, 0);
      }
    }
  }

  /// <summary>Visits the text nodes of one loaded layout and its components.</summary>
  /// <param name="layout">The native layout.</param>
  /// <param name="rebuild">Whether to restore original caches.</param>
  /// <param name="depth">The current component depth.</param>
  private void RefreshFontCaches(AtkUldManager* layout, bool rebuild, int depth)
  {
    if (layout->NodeList == null || depth > 16)
    {
      return;
    }

    for (var i = 0; i < Math.Min(layout->NodeListCount, layout->NodeListSize); i++)
    {
      var node = layout->NodeList[i];
      if (node == null)
      {
        continue;
      }

      if ((ushort)node->Type >= FirstComponentNodeType)
      {
        var component = ((AtkComponentNode*)node)->Component;
        if (component != null)
        {
          this.RefreshFontCaches(&component->UldManager, rebuild, depth + 1);
        }

        continue;
      }

      if (node->Type != NodeType.Text || !this.replacedFamilies.Contains(((AtkTextNode*)node)->FontType))
      {
        continue;
      }

      var text = (AtkTextNode*)node;
      if (text->FontCacheHandle != 0)
      {
        if (!rebuild)
        {
          text->FreeFontCache();
        }
      }
      else if (rebuild && (text->TextFlags & TextFlags.FontCache) != 0)
      {
        this.buildCache!.Original(text);
      }
    }
  }

  /// <summary>Calls the resolved PickFont address with the game's one-byte boolean argument.</summary>
  /// <param name="set">The native font set.</param>
  /// <param name="useCache">Whether to reuse the native cached choice.</param>
  /// <returns>The selected game font.</returns>
  private delegate Font* PickNativeFont(
      FontSet* set,
      [MarshalAs(UnmanagedType.I1)] bool useCache);

  /// <summary>Records a composed glyph request during one native layout call.</summary>
  private struct Composition
  {
    public NativeFontFace? Face;
    public uint BaseKey;
    public uint ComposedKey;
    public bool Used;
  }
}
