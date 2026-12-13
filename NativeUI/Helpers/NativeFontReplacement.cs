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
  private readonly Font* gameFonts;
  private readonly FontSet* gameFontSets;
  private readonly ITextureProvider textures;
  private readonly Action<FontType> onRejected;
  private Dictionary<FontType, NativeFontPreparation> families = new();

  // Published lookups are immutable so detours can resolve copies while a profile is being changed.
  private FontLookups lookups = new();
  private Hook<PickNativeFont>? pickFont;
  private Hook<FontSet.Delegates.GetGlyph>? getGlyph;
  private Hook<AtkFontAnalyzerBase.Delegates.LayOutCharacter>? layOutCharacter;
  private Hook<AtkTextNode.Delegates.BuildFontCache>? buildCache;
  private Hook<AtkFontManager.Delegates.BuildFont>? buildFont;
  private Hook<AtkFontManager.Delegates.UnloadFonts>? unloadFonts;
  private bool invalidated;
  private bool disposed;
  private long glyphHits;
  private long composedClusters;

  /// <summary>Installs detours for one generation of the game's font manager.</summary>
  /// <param name="interop">Dalamud's native hook service.</param>
  /// <param name="textures">Dalamud's texture service.</param>
  /// <param name="onRejected">Reports a custom family that could not be prepared.</param>
  public NativeFontReplacement(IGameInteropProvider interop, ITextureProvider textures, Action<FontType> onRejected)
  {
    this.textures = textures;
    this.onRejected = onRejected;
    var stage = AtkStage.Instance();
    this.manager = stage == null ? null : stage->AtkFontManager;
    if (this.manager == null || this.manager->Fonts == null || this.manager->FontSets == null ||
        stage->RaptureAtkUnitManager == null)
    {
      throw new InvalidOperationException("The game font manager is unavailable.");
    }

    this.gameFonts = this.manager->Fonts;
    this.gameFontSets = this.manager->FontSets;
    try
    {
      if (AtkTextNode.Addresses.FreeFontCache.Value == 0 ||
          FontSet.Addresses.GetGlyph.Value == 0)
      {
        throw new InvalidOperationException("Native glyph lookup or font cache release is unavailable.");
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
    }
    catch
    {
      this.Dispose();
      throw;
    }
  }

  /// <summary>Gets whether the captured manager and its fonts can still be used.</summary>
  public bool IsCurrent
  {
    get
    {
      if (Volatile.Read(ref this.invalidated) || Volatile.Read(ref this.disposed))
      {
        return false;
      }

      var stage = AtkStage.Instance();
      return stage != null && stage->AtkFontManager == this.manager &&
          this.manager->Fonts == this.gameFonts && this.manager->FontSets == this.gameFontSets;
    }
  }

#if DEBUG
  /// <summary>Checks that the diagnostic selection published at least one native face.</summary>
  /// <param name="selection">The exact diagnostic selection that was applied.</param>
  /// <returns>Whether that family is installed for this live manager.</returns>
  internal bool IsInstalled(NativeFontSelection selection)
  {
    return this.IsCurrent && this.families.TryGetValue(selection.Family, out var family) &&
        family.Selection == selection && family.Faces.Count != 0;
  }
#endif

  /// <summary>Captures native geometry and coverage only for families that need preparation.</summary>
  /// <param name="profile">The latest requested selections.</param>
  /// <returns>Requests suitable for background processing.</returns>
  public List<NativeFontPreparation.Request> CaptureChanges(IReadOnlyList<NativeFontSelection> profile)
  {
    var table = AtkFontManager.GameFontTable();
    if (table == null)
    {
      throw new InvalidOperationException("The native game font table is unavailable.");
    }

    var requests = new List<NativeFontPreparation.Request>();
    foreach (var selection in profile)
    {
      if (this.families.TryGetValue(selection.Family, out var current) && current.Selection == selection)
      {
        continue;
      }

      try
      {
        requests.Add(new(selection, this.CaptureVariants(selection, table)));
      }
      catch (InvalidDataException exception)
      {
        requests.Add(new(selection, [], exception.Message));
      }
    }

    return requests;
  }

  /// <summary>Installs prepared families and releases removed and replaced resources.</summary>
  /// <param name="profile">The profile that requested this work.</param>
  /// <param name="prepared">Results owned by this method, including failed families.</param>
  public void ApplyProfile(IReadOnlyList<NativeFontSelection> profile, List<NativeFontPreparation> prepared)
  {
    var previousFamilies = this.families;
    try
    {
      if (!this.IsCurrent)
      {
        return;
      }

      var desired = profile.Select(selection => selection.Family).ToHashSet();
      var nextFamilies = previousFamilies
          .Where(entry => desired.Contains(entry.Key))
          .ToDictionary(entry => entry.Key, entry => entry.Value);

      foreach (var result in prepared)
      {
        var family = result.Selection.Family;
        try
        {
          if (result.Error is { } error)
          {
            throw new InvalidDataException(error);
          }

          this.BindFamily(result);
          nextFamilies[family] = result;
          var operation = result.Selection.FillMissingGameGlyphs ? "glyph fallback" : "font replacement";
          PluginRuntimeLog.Information(
              LogScope,
              $"Prepared {family} {operation}: {result.Faces.Count} faces using {result.PageCount} texture pages.");
        }
        catch (Exception exception)
        {
          nextFamilies.Remove(family);
          PluginRuntimeLog.Warning(LogScope, $"Font selection for {family} failed: {exception.Message}");
          if (!result.Selection.FillMissingGameGlyphs)
          {
            this.onRejected(family);
          }
        }
      }

      if (!this.IsCurrent)
      {
        return;
      }

      var previousLookups = Volatile.Read(ref this.lookups);
      var next = new FontLookups();
      foreach (var (family, result) in nextFamilies)
      {
        foreach (var (_, face) in result.Faces)
        {
          next.Originals.Add(((nint)(this.gameFontSets + (int)family), (nint)face.Original), face);
          next.Copies.Add((nint)face.Copy, face);
          next.Families.Add(family);
        }
      }

      var changed = previousLookups.Families.Union(next.Families)
          .Where(family => previousFamilies.GetValueOrDefault(family) != nextFamilies.GetValueOrDefault(family))
          .ToHashSet();
      ForgetCachedCopies(this.manager, this.gameFontSets, changed, previousLookups.Copies.Keys);
      this.families = nextFamilies;
      Volatile.Write(ref this.lookups, next);

      var stage = AtkStage.Instance();
      if (changed.Count != 0 && stage != null && stage->RaptureAtkUnitManager != null)
      {
        this.RefreshFontCaches(stage->RaptureAtkUnitManager, changed, next.Families);
      }
    }
    finally
    {
      foreach (var result in prepared)
      {
        if (!this.families.TryGetValue(result.Selection.Family, out var installed) || !ReferenceEquals(result, installed))
        {
          result.Dispose();
        }
      }

      foreach (var (family, result) in previousFamilies)
      {
        if (!this.families.TryGetValue(family, out var installed) || !ReferenceEquals(result, installed))
        {
          result.Dispose();
        }
      }
    }
  }

  /// <summary>Restores selection and caches before releasing the detached resources.</summary>
  public void Dispose()
  {
    if (this.disposed)
    {
      return;
    }

    Volatile.Write(ref this.disposed, true);
    var previous = this.lookups;
    try
    {
      if (previous.Families.Count != 0 && !FrameworkInterface.IsFrameworkUnloading)
      {
        var stage = AtkStage.Instance();
        if (stage != null && stage->AtkFontManager == this.manager)
        {
          // The font manager can outlive the character. Retire our pointers even after logout.
          var sameFontSets = ForgetCachedCopies(
              this.manager, this.gameFontSets, previous.Families, previous.Copies.Keys);
          if (sameFontSets && FrameworkAccessGuard.IsClientReadyForFrameworkAccess() &&
              this.manager->Fonts == this.gameFonts && stage->RaptureAtkUnitManager != null)
          {
            this.RefreshFontCaches(stage->RaptureAtkUnitManager, previous.Families, null);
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

      foreach (var family in this.families.Values)
      {
        family.Dispose();
      }

      this.families.Clear();
    }

    if (previous.Families.Count != 0)
    {
      PluginRuntimeLog.Information(
          LogScope,
          $"Disabled custom fonts after {this.glyphHits} replacement glyph lookups and " +
          $"{this.composedClusters} canonical compositions.");
    }
  }

  /// <summary>Reads only the native values needed for background preparation.</summary>
  /// <param name="selection">The family and source requested by the user or language.</param>
  /// <param name="table">The loaded game font table.</param>
  /// <returns>Captured variant data that does not hold any game pointers.</returns>
  private NativeFontPreparation.Variant[] CaptureVariants(
      NativeFontSelection selection, AtkFontManager.FontTableEntry* table)
  {
    var variants = new List<NativeFontPreparation.Variant>();
    var count = Math.Min((int)this.manager->FontCount, AtkFontManager.FontTableEntry.Count);
    var set = this.gameFontSets + (int)selection.Family;
    var repertoire = (selection.GameGlyphFallbackCharacters ?? selection.ReplacementCharacters)?
        .EnumerateRunes().Distinct().ToArray();
    for (var index = 0; index < count; index++)
    {
      var original = this.gameFonts + index;
      var name = table[index].FdtName.ToString();
      if (!IsFamilyVariant(selection.Family, name) || !original->Flags.HasFlag(AtkFontManager.FontFlags.Ready))
      {
        continue;
      }

      var numeric = selection.Family == FontType.Miedinger ||
          name.Equals("Jupiter_45.fdt", StringComparison.OrdinalIgnoreCase) ||
          name.Equals("Jupiter_90.fdt", StringComparison.OrdinalIgnoreCase);
      if (numeric && selection.FillMissingGameGlyphs)
      {
        continue;
      }

      var metrics = NativeFontMetrics.Capture(original);
      if (metrics.TextureCount >= Font.MaxTextures)
      {
        throw new InvalidDataException($"{name} has no free texture slots ({metrics.TextureCount}/{Font.MaxTextures} used).");
      }

      if (!float.IsFinite(metrics.Size) || metrics.Size is < 4 or > 128)
      {
        throw new InvalidDataException($"{name} has an incompatible size.");
      }

      var characters = repertoire;
      if (characters != null && selection.FillMissingGameGlyphs)
      {
        if (selection.UsesPackedTextureChannels)
        {
          var stock = ReadGlyphKeys(original);
          characters = characters.Where(rune => !stock.Contains(NativeFontFace.ToKey(rune))).ToArray();
        }
        else
        {
          characters = characters.Where(rune => !HasExactGlyph(set, original, rune)).ToArray();
        }
      }

      if (numeric)
      {
        characters = "0123456789+-.".EnumerateRunes().ToArray();
      }
      variants.Add(new(index, name, metrics, characters));
    }

    if (variants.Count == 0)
    {
      throw new InvalidDataException("The game has not loaded a compatible variant of this font family.");
    }

    return variants.ToArray();
  }

  /// <summary>Reads the stock glyph keys once for a large automatic fallback repertoire.</summary>
  /// <param name="font">The currently loaded native face.</param>
  /// <returns>The glyphs stored in that face.</returns>
  private static HashSet<uint> ReadGlyphKeys(Font* font)
  {
    if (font->Glyphs == null)
    {
      throw new InvalidDataException("The font has no native glyph table.");
    }

    var keys = new HashSet<uint>();
    for (var index = 0u; index < font->GlyphCount; index++)
    {
      keys.Add(font->Glyphs[index].Utf8Value);
    }

    return keys;
  }

  /// <summary>Validates the live variants and attaches their prepared textures.</summary>
  /// <param name="result">The prepared family.</param>
  private void BindFamily(NativeFontPreparation result)
  {
    foreach (var (variant, _) in result.Faces)
    {
      if (variant.Index >= this.manager->FontCount ||
          !(this.gameFonts + variant.Index)->Flags.HasFlag(AtkFontManager.FontFlags.Ready) ||
          NativeFontMetrics.Capture(this.gameFonts + variant.Index) != variant.Metrics)
      {
        throw new InvalidDataException($"{variant.Name} changed during font preparation.");
      }
    }

    result.BindTextures(this.textures);
    foreach (var (variant, face) in result.Faces)
    {
      face.Bind(this.gameFonts + variant.Index);
      face.AttachTextures();
    }
  }

  /// <summary>Gets whether detours can select a published replacement.</summary>
  private bool CanSelect => !Volatile.Read(ref this.invalidated) && !Volatile.Read(ref this.disposed);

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
    var current = Volatile.Read(ref this.lookups);
    if (current.Copies.TryGetValue((nint)original, out var cached))
    {
      original = cached.Original;
    }

    if (!this.CanSelect ||
        !FrameworkInterface.IsInFrameworkUpdateThread ||
        !current.Originals.TryGetValue(((nint)set, (nint)original), out var face))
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
    if (!Volatile.Read(ref this.lookups).Copies.TryGetValue((nint)font, out var face))
    {
      return this.getGlyph!.Original(set, key, font);
    }

    if (this.CanSelect && FrameworkInterface.IsInFrameworkUpdateThread)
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
    if (!this.CanSelect || !FrameworkInterface.IsInFrameworkUpdateThread ||
        !Volatile.Read(ref this.lookups).Copies.TryGetValue((nint)analyzer->Font, out var face) ||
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
    if (this.CanSelect && node != null && Volatile.Read(ref this.lookups).Families.Contains(node->FontType))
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
    if (fontManager == this.manager && this.CanSelect)
    {
      Volatile.Write(ref this.invalidated, true);
      var current = Volatile.Read(ref this.lookups);
      ForgetCachedCopies(fontManager, this.gameFontSets, current.Families, current.Copies.Keys);
    }
  }

  /// <summary>Clears the game's shared cached choice if it references one of our copies.</summary>
  /// <param name="fontManager">The still-live native font manager.</param>
  /// <param name="capturedSets">The font sets in which this session published copies.</param>
  /// <param name="changed">The families affected by the change.</param>
  /// <param name="copies">The addresses owned by the retiring lookup table.</param>
  /// <returns>Whether the captured font sets are still current.</returns>
  internal static bool ForgetCachedCopies(
      AtkFontManager* fontManager, FontSet* capturedSets, HashSet<FontType> changed, ICollection<nint> copies)
  {
    if (capturedSets == null || fontManager->FontSets != capturedSets)
    {
      return false;
    }

    foreach (var family in changed)
    {
      var set = &capturedSets[(int)family];
      if (copies.Contains((nint)set->CurrentFont))
      {
        set->CurrentFont = null;
        set->CurrentFontSize = 0;
      }
    }

    return true;
  }

  /// <summary>Refreshes the caches of the replaced families in currently loaded addons.</summary>
  /// <param name="unitManager">The live addon manager.</param>
  /// <param name="changed">The families affected by the change.</param>
  /// <param name="replaced">The families with replacements after the change.</param>
  private void RefreshFontCaches(
      RaptureAtkUnitManager* unitManager, HashSet<FontType> changed, HashSet<FontType>? replaced)
  {
    ref var loaded = ref unitManager->AtkUnitManager.AllLoadedUnitsList;
    var entries = loaded.Entries;
    for (var i = 0; i < Math.Min(loaded.Count, entries.Length); i++)
    {
      var addon = entries[i].Value;
      if (addon != null)
      {
        this.RefreshFontCaches(&addon->UldManager, changed, replaced, 0);
      }
    }
  }

  /// <summary>Visits the text nodes of one loaded layout and its components.</summary>
  /// <param name="layout">The native layout.</param>
  /// <param name="changed">The families affected by the change.</param>
  /// <param name="replaced">The families with replacements after the change.</param>
  /// <param name="depth">The current component depth.</param>
  private void RefreshFontCaches(
      AtkUldManager* layout, HashSet<FontType> changed, HashSet<FontType>? replaced, int depth)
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
          this.RefreshFontCaches(&component->UldManager, changed, replaced, depth + 1);
        }

        continue;
      }

      if (node->Type != NodeType.Text || !changed.Contains(((AtkTextNode*)node)->FontType))
      {
        continue;
      }

      var text = (AtkTextNode*)node;
      var rebuild = replaced?.Contains(text->FontType) != true;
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

  /// <summary>Index of the published faces, populated only before publication.</summary>
  private sealed class FontLookups
  {
    public readonly Dictionary<(nint Set, nint Font), NativeFontFace> Originals = new();
    public readonly Dictionary<nint, NativeFontFace> Copies = new();
    public readonly HashSet<FontType> Families = new();
  }

  /// <summary>Records a composed glyph request during one native layout call.</summary>
  private struct Composition
  {
    public NativeFontFace? Face;
    public uint BaseKey;
    public uint ComposedKey;
    public bool Used;
  }
}
