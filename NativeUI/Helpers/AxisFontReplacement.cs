// <copyright file="AxisFontReplacement.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
using Dalamud.Hooking;

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;
using FontSet = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.FontSet;
using Glyph = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Glyph;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Owns one explicit Debug session of native Axis replacement.</summary>
internal sealed unsafe class AxisFontReplacement : IDisposable
{
  private const string LogScope = "AxisFontReplacement";
  private const ushort FirstComponentNodeType = 1000;

  [ThreadStatic]
  private static Composition currentComposition;

  private readonly AtkFontManager* manager;
  private readonly FontSet* axisSet;
  private readonly Dictionary<nint, AxisReplacementFace> originals = new();
  private readonly Dictionary<nint, AxisReplacementFace> copies = new();
  private readonly Dictionary<(int Width, int Height), AxisReplacementAtlas> atlases = new();
  private Hook<PickNativeFont>? pickFont;
  private Hook<FontSet.Delegates.GetGlyph>? getGlyph;
  private Hook<AtkFontAnalyzerBase.Delegates.LayOutCharacter>? layOutCharacter;
  private Hook<AtkTextNode.Delegates.BuildFontCache>? buildCache;
  private Hook<AtkFontManager.Delegates.BuildFont>? buildFont;
  private Hook<AtkFontManager.Delegates.UnloadFonts>? unloadFonts;
  private bool active;
  private bool published;
  private bool disposed;
  private long glyphHits;
  private long composedClusters;

  /// <summary>Prepares all loaded Axis sizes and publishes the replacement once their texture pages are ready.</summary>
  /// <param name="fontPath">The private replacement font.</param>
  /// <param name="interop">Dalamud's native hook service.</param>
  /// <param name="textures">Dalamud's texture service.</param>
  public AxisFontReplacement(string fontPath, IGameInteropProvider interop, ITextureProvider textures)
  {
    var stage = AtkStage.Instance();
    this.manager = stage == null ? null : stage->AtkFontManager;
    if (this.manager == null || this.manager->Fonts == null || this.manager->FontSets == null ||
        stage->RaptureAtkUnitManager == null)
    {
      throw new InvalidOperationException("The game font manager is unavailable.");
    }

    this.axisSet = &this.manager->FontSets[(int)FontType.Axis];
    try
    {
      if (AtkTextNode.Addresses.FreeFontCache.Value == 0)
      {
        throw new InvalidOperationException("The native Axis cache release routine is unavailable.");
      }

      this.PrepareFaces(fontPath, textures);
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

      // Axis caches may already contain layout calculated using the original metrics.
      this.published = true;
      this.RefreshAxisCaches(stage->RaptureAtkUnitManager, rebuild: false);
      Volatile.Write(ref this.active, true);
      PluginRuntimeLog.Information(
          LogScope,
          $"Enabled Noto Sans for {this.originals.Count} Axis faces " +
          $"with {this.atlases.Count} texture pages.");
    }
    catch
    {
      this.Dispose();
      throw;
    }
  }

  /// <summary>Gets whether the client can still select the replacement.</summary>
  public bool IsActive => Volatile.Read(ref this.active);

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
          this.ForgetCachedCopy(this.manager);
          if (stage->RaptureAtkUnitManager != null)
          {
            this.RefreshAxisCaches(stage->RaptureAtkUnitManager, rebuild: true);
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

      foreach (var atlas in this.atlases.Values)
      {
        atlas.Dispose();
      }
    }

    if (this.published)
    {
      PluginRuntimeLog.Information(
          LogScope,
          $"Disabled Noto Sans after {this.glyphHits} replacement glyph lookups and " +
          $"{this.composedClusters} canonical compositions.");
    }
  }

  /// <summary>Builds owned copies using the loaded Axis variants and their native atlas dimensions.</summary>
  /// <param name="fontPath">The source font.</param>
  /// <param name="textures">Dalamud's texture service.</param>
  private void PrepareFaces(string fontPath, ITextureProvider textures)
  {
    var table = AtkFontManager.GameFontTable();
    if (table == null)
    {
      throw new InvalidOperationException("The native game font table is unavailable.");
    }

    var count = Math.Min((int)this.manager->FontCount, AtkFontManager.FontTableEntry.Count);
    for (var index = 0; index < count; index++)
    {
      var original = this.manager->Fonts + index;
      if (!table[index].FdtName.ToString().StartsWith("AXIS_", StringComparison.OrdinalIgnoreCase) ||
          !original->Flags.HasFlag(AtkFontManager.FontFlags.Ready))
      {
        continue;
      }

      if (original->TextureCount >= AtkFontManager.Font.MaxTextures ||
          !float.IsFinite(original->Size) || original->Size is < 4 or > 64)
      {
        throw new InvalidOperationException("An active Axis face has incompatible texture slots or size.");
      }

      var size = ((int)original->TextureWidth, (int)original->TextureHeight);
      if (!this.atlases.TryGetValue(size, out var atlas))
      {
        atlas = new AxisReplacementAtlas(size.Item1, size.Item2);
        this.atlases.Add(size, atlas);
      }

      var face = new AxisReplacementFace(original, fontPath, atlas);
      this.originals.Add((nint)original, face);
      this.copies.Add((nint)face.Copy, face);
      PluginRuntimeLog.Information(
          LogScope,
          $"Prepared {table[index].FdtName} at {original->Size:0.##} px " +
          $"with {face.GlyphCount} ordinary glyphs.");
    }

    if (this.originals.Count == 0)
    {
      throw new InvalidOperationException("No loaded Axis faces were found in the game font table.");
    }

    foreach (var atlas in this.atlases.Values)
    {
      atlas.Upload(textures);
    }

    foreach (var face in this.originals.Values)
    {
      face.AttachTexture();
    }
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

    if (set != this.axisSet || !this.IsActive ||
        !FrameworkInterface.IsInFrameworkUpdateThread ||
        !this.originals.TryGetValue((nint)original, out var face))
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
      var glyph = face.FindGlyph(compose ? currentComposition.ComposedKey : key);
      if (glyph != null)
      {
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

  /// <summary>Prevents Axis caches from storing replacement font or glyph pointers.</summary>
  /// <param name="node">The node whose cache the game is preparing.</param>
  private void BuildFontCache(AtkTextNode* node)
  {
    if (this.IsActive && node != null && node->FontType == FontType.Axis)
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
      this.ForgetCachedCopy(fontManager);
    }
  }

  /// <summary>Clears the game's shared cached choice if it references one of our copies.</summary>
  /// <param name="fontManager">The still-live native font manager.</param>
  private void ForgetCachedCopy(AtkFontManager* fontManager)
  {
    if (fontManager->FontSets == null)
    {
      return;
    }

    var set = &fontManager->FontSets[(int)FontType.Axis];
    if (this.copies.ContainsKey((nint)set->CurrentFont))
    {
      set->CurrentFont = null;
      set->CurrentFontSize = 0;
    }
  }

  /// <summary>Refreshes only the Axis caches of currently loaded addons.</summary>
  /// <param name="unitManager">The live addon manager.</param>
  /// <param name="rebuild">Whether to restore original caches.</param>
  private void RefreshAxisCaches(RaptureAtkUnitManager* unitManager, bool rebuild)
  {
    ref var loaded = ref unitManager->AtkUnitManager.AllLoadedUnitsList;
    var entries = loaded.Entries;
    for (var i = 0; i < Math.Min(loaded.Count, entries.Length); i++)
    {
      var addon = entries[i].Value;
      if (addon != null)
      {
        this.RefreshAxisCaches(&addon->UldManager, rebuild, 0);
      }
    }
  }

  /// <summary>Visits the text nodes of one loaded layout and its components.</summary>
  /// <param name="layout">The native layout.</param>
  /// <param name="rebuild">Whether to restore original caches.</param>
  /// <param name="depth">The current component depth.</param>
  private void RefreshAxisCaches(AtkUldManager* layout, bool rebuild, int depth)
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
          this.RefreshAxisCaches(&component->UldManager, rebuild, depth + 1);
        }

        continue;
      }

      if (node->Type != NodeType.Text || ((AtkTextNode*)node)->FontType != FontType.Axis)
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
    public AxisReplacementFace? Face;
    public uint BaseKey;
    public uint ComposedKey;
    public bool Used;
  }
}
#endif
