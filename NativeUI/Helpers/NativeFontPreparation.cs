// <copyright file="NativeFontPreparation.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Font = FFXIVClientStructs.FFXIV.Component.GUI.AtkFontManager.Font;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>A copy of the game font values needed to rasterize and pack a variant.</summary>
/// <param name="Size">The rasterization size.</param>
/// <param name="Width">The native page width.</param>
/// <param name="Height">The native page height.</param>
/// <param name="Ascent">The native baseline.</param>
/// <param name="LineHeight">The native line height.</param>
/// <param name="TextureCount">The slots reserved by the game.</param>
internal readonly record struct NativeFontMetrics(
    float Size, int Width, int Height, int Ascent, int LineHeight, int TextureCount)
{
  /// <summary>Copies geometry from a live game font on the framework thread.</summary>
  /// <param name="font">The loaded game font.</param>
  /// <returns>Values that can be used independently of the live font.</returns>
  public static unsafe NativeFontMetrics Capture(Font* font)
  {
    return new(font->Size, font->TextureWidth, font->TextureHeight, font->Ascent, font->LineHeight, font->TextureCount);
  }
}

/// <summary>Builds and owns one family's new glyphs and texture pages until they are installed or discarded.</summary>
internal sealed class NativeFontPreparation : IDisposable
{
  private readonly Dictionary<(int Width, int Height), NativeFontAtlas> atlases = new();

  /// <summary>Creates an empty preparation for one selection.</summary>
  /// <param name="selection">The requested font.</param>
  private NativeFontPreparation(NativeFontSelection selection)
  {
    this.Selection = selection;
  }

  /// <summary>Gets the selection associated with these resources.</summary>
  public NativeFontSelection Selection { get; }

  /// <summary>Gets the prepared faces and the slots they will replace.</summary>
  public List<(Variant Variant, NativeFontFace Face)> Faces { get; } = new();

  /// <summary>Gets the failure message when this family could not be prepared.</summary>
  public string? Error { get; private set; }

  /// <summary>Gets the number of texture pages used by this family.</summary>
  public int PageCount => this.atlases.Values.Sum(atlas => atlas.PageCount);

  /// <summary>Builds the requested families from captured values and awaits their texture wraps.</summary>
  /// <param name="requests">The selections and variant data captured on the framework thread.</param>
  /// <param name="textures">Dalamud's asynchronous texture service.</param>
  /// <param name="fallbackPath">The bundled fallback used by custom selections.</param>
  /// <param name="cancellationToken">Cancels obsolete work.</param>
  /// <returns>The prepared families, owned by the caller on success.</returns>
  public static async Task<List<NativeFontPreparation>> BuildAsync(
      IReadOnlyList<Request> requests,
      ITextureProvider textures,
      string fallbackPath,
      CancellationToken cancellationToken)
  {
    var results = new List<NativeFontPreparation>(requests.Count);
    try
    {
      foreach (var request in requests)
      {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new NativeFontPreparation(request.Selection);
        results.Add(result);
        try
        {
          if (request.Error != null)
          {
            result.Error = request.Error;
            continue;
          }

          result.BuildFaces(request.Variants, fallbackPath, cancellationToken);
          foreach (var atlas in result.atlases.Values)
          {
            await atlas.UploadAsync(textures, cancellationToken).ConfigureAwait(false);
          }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
          result.Error = exception.Message;
          result.Dispose();
        }
      }

      cancellationToken.ThrowIfCancellationRequested();
      return results;
    }
    catch
    {
      foreach (var result in results)
      {
        result.Dispose();
      }

      throw;
    }
  }

  /// <summary>Converts the completed wraps to game texture references before publication.</summary>
  /// <param name="textures">Dalamud's texture service.</param>
  public void BindTextures(ITextureProvider textures)
  {
    foreach (var atlas in this.atlases.Values)
    {
      atlas.BindTextures(textures);
    }
  }

  /// <inheritdoc />
  public void Dispose()
  {
    foreach (var (_, face) in this.Faces)
    {
      face.Dispose();
    }

    foreach (var atlas in this.atlases.Values)
    {
      atlas.Dispose();
    }

    this.Faces.Clear();
    this.atlases.Clear();
  }

  /// <summary>Packs the variants with the fewest free texture slots first.</summary>
  /// <param name="variants">The captured variants.</param>
  /// <param name="fallbackPath">The bundled fallback file.</param>
  /// <param name="cancellationToken">Cancels rasterization and packing.</param>
  private void BuildFaces(Variant[] variants, string fallbackPath, CancellationToken cancellationToken)
  {
    foreach (var variant in variants.OrderByDescending(variant => variant.Metrics.TextureCount))
    {
      cancellationToken.ThrowIfCancellationRequested();
      if (variant.Characters is { Length: 0 })
      {
        continue;
      }

      var size = (variant.Metrics.Width, variant.Metrics.Height);
      if (!this.atlases.TryGetValue(size, out var atlas))
      {
        atlas = new NativeFontAtlas(
            size.Width, size.Height, packedChannels: this.Selection.UsesPackedTextureChannels);
        this.atlases.Add(size, atlas);
      }

      try
      {
        var matching = this.Faces.FirstOrDefault(built =>
            built.Variant.Metrics == variant.Metrics &&
            (ReferenceEquals(built.Variant.Characters, variant.Characters) ||
             (built.Variant.Characters != null && variant.Characters != null &&
              built.Variant.Characters.AsSpan().SequenceEqual(variant.Characters))));
        var face = matching.Face != null
            ? matching.Face.CopyPreparedGlyphs()
            : new NativeFontFace(
                variant.Metrics, this.Selection, atlas, fallbackPath, variant.Characters, cancellationToken: cancellationToken);
        if (face.GlyphCount != 0)
        {
          this.Faces.Add((variant, face));
        }
        else
        {
          face.Dispose();
        }
      }
      catch (InvalidDataException exception)
      {
        throw new InvalidDataException($"{variant.Name}: {exception.Message}", exception);
      }
    }
  }

  /// <summary>One variant described without any live native pointers.</summary>
  /// <param name="Index">Its slot in the current game font table.</param>
  /// <param name="Name">Its FDT file name.</param>
  /// <param name="Metrics">Its independently copied metrics.</param>
  /// <param name="Characters">The subset to rasterize, or null for the full repertoire.</param>
  public sealed record Variant(int Index, string Name, NativeFontMetrics Metrics, Rune[]? Characters);

  /// <summary>A family's selection and captured native variants.</summary>
  /// <param name="Selection">The configured source.</param>
  /// <param name="Variants">The eligible variants of the family.</param>
  /// <param name="Error">The reason capture failed, if any.</param>
  public sealed record Request(NativeFontSelection Selection, Variant[] Variants, string? Error = null);
}
