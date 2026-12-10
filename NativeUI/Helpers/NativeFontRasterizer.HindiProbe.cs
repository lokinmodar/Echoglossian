// <copyright file="NativeFontRasterizer.HindiProbe.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
using System.Runtime.InteropServices.Marshalling;

using TerraFX.Interop.DirectX;

namespace Echoglossian.NativeUI.Helpers;

internal static unsafe partial class NativeFontRasterizer
{
  /// <summary>Shapes and rasterizes the words in the fixed Hindi dialogue sample.</summary>
  /// <param name="path">The bundled Devanagari face.</param>
  /// <param name="pixelSize">The renderer's native font size.</param>
  /// <param name="cancellationToken">Cancels preparation between runs.</param>
  /// <returns>The positioned word masks by their internal lookup keys.</returns>
  internal static Dictionary<Rune, Glyph> RasterizeHindiProbe(
      string? path, float pixelSize, CancellationToken cancellationToken)
  {
    var factory = SystemFontCatalog.CreateFactory();
    IDWriteTextAnalyzer* analyzer = null;
    IDWriteFontFace* face = null;
    try
    {
      Marshal.ThrowExceptionForHR(factory->CreateTextAnalyzer(&analyzer));
      face = OpenFileFace(factory, path);
      var masks = new Dictionary<Rune, Glyph>(HindiTalkProbeSample.Words.Count);
      foreach (var word in HindiTalkProbeSample.Words)
      {
        cancellationToken.ThrowIfCancellationRequested();
        masks.Add(word.Glyph, RasterizeHindiWord(factory, analyzer, face, word.Text, pixelSize));
      }

      return masks;
    }
    finally
    {
      if (face != null)
      {
        face->Release();
      }

      if (analyzer != null)
      {
        analyzer->Release();
      }

      factory->Release();
    }
  }

  /// <summary>Shapes one text run and rasterizes the resulting glyph placements.</summary>
  /// <param name="factory">The DirectWrite factory.</param>
  /// <param name="analyzer">The DirectWrite script analyzer.</param>
  /// <param name="face">The selected Noto font face.</param>
  /// <param name="word">One Devanagari word from the sample.</param>
  /// <param name="pixelSize">The desired font size.</param>
  /// <returns>The positioned mask and its total advance.</returns>
  private static Glyph RasterizeHindiWord(
      IDWriteFactory2* factory, IDWriteTextAnalyzer* analyzer, IDWriteFontFace* face, string word, float pixelSize)
  {
    const string HindiLocale = "hi-IN";
    var length = (uint)word.Length;
    var capacity = (uint)((word.Length * 3 / 2) + 16);
    var clusters = stackalloc ushort[word.Length];
    var textProperties = stackalloc DWRITE_SHAPING_TEXT_PROPERTIES[word.Length];
    var indices = stackalloc ushort[(int)capacity];
    var glyphProperties = stackalloc DWRITE_SHAPING_GLYPH_PROPERTIES[(int)capacity];
    var advances = stackalloc float[(int)capacity];
    var offsets = stackalloc DWRITE_GLYPH_OFFSET[(int)capacity];
    uint count = 0;
    fixed (char* text = word)
    {
      fixed (char* locale = HindiLocale)
      {
        var script = HindiProbeScriptAnalysis.Analyze(analyzer, text, length, locale);
        Marshal.ThrowExceptionForHR(analyzer->GetGlyphs(
            text, length, face, default, default, &script, locale, null, null, null, 0,
            capacity, clusters, textProperties, indices, glyphProperties, &count));
        if (count == 0 || count > capacity || new ReadOnlySpan<ushort>(indices, (int)count).Contains((ushort)0))
        {
          throw new InvalidDataException($"The Hindi test font could not shape '{word}'.");
        }

        Marshal.ThrowExceptionForHR(analyzer->GetGlyphPlacements(
            text, clusters, textProperties, length, indices, glyphProperties, count, face,
            pixelSize, default, default, &script, locale, null, null, 0, advances, offsets));
      }
    }

    var advance = 0f;
    for (var index = 0; index < count; index++)
    {
      advance += advances[index];
    }

    var run = new DWRITE_GLYPH_RUN
    {
      fontFace = face,
      fontEmSize = pixelSize,
      glyphCount = count,
      glyphIndices = indices,
      glyphAdvances = advances,
      glyphOffsets = offsets,
    };

    return RasterizeGlyphRun(factory, &run, advance);
  }
}

/// <summary>Provides the IDWriteTextAnalysisSource ABI for the pinned sample word.</summary>
[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("688e1a58-5094-47c8-adc8-fbcea60ae92b")]
internal unsafe partial interface IHindiProbeAnalysisSource
{
  /// <summary>Returns text starting at the requested position.</summary>
  [PreserveSig]
  int GetTextAtPosition(uint position, char** text, uint* length);

  /// <summary>Returns text preceding the requested position.</summary>
  [PreserveSig]
  int GetTextBeforePosition(uint position, char** text, uint* length);

  /// <summary>Returns the direction of the sample paragraph.</summary>
  [PreserveSig]
  DWRITE_READING_DIRECTION GetParagraphReadingDirection();

  /// <summary>Returns the locale of the sample word.</summary>
  [PreserveSig]
  int GetLocaleName(uint position, uint* length, char** locale);

  /// <summary>Indicates whether the sample needs digit substitution.</summary>
  [PreserveSig]
  int GetNumberSubstitution(uint position, uint* length, IDWriteNumberSubstitution** substitution);
}

/// <summary>Provides the IDWriteTextAnalysisSink ABI for the script result.</summary>
[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("5810cd44-0ca0-4701-b3fa-bec5182ae4f6")]
internal unsafe partial interface IHindiProbeAnalysisSink
{
  /// <summary>Receives the script analysis of the sample word.</summary>
  [PreserveSig]
  int SetScriptAnalysis(uint position, uint length, DWRITE_SCRIPT_ANALYSIS* analysis);

  /// <summary>Receives optional line-break results.</summary>
  [PreserveSig]
  int SetLineBreakpoints(uint position, uint length, DWRITE_LINE_BREAKPOINT* breakpoints);

  /// <summary>Receives optional bidirectional results.</summary>
  [PreserveSig]
  int SetBidiLevel(uint position, uint length, byte explicitLevel, byte resolvedLevel);

  /// <summary>Receives optional digit substitution results.</summary>
  [PreserveSig]
  int SetNumberSubstitution(uint position, uint length, IDWriteNumberSubstitution* substitution);
}

/// <summary>Provides a single left-to-right word to DirectWrite's synchronous script analysis.</summary>
[GeneratedComClass]
internal sealed unsafe partial class HindiProbeScriptAnalysis(
    char* word, uint wordLength, char* wordLocale) : IHindiProbeAnalysisSource, IHindiProbeAnalysisSink
{
  private static readonly StrategyBasedComWrappers Wrappers = new();
  private DWRITE_SCRIPT_ANALYSIS script;
  private bool completeWord;

  /// <summary>Obtains the script identifier from DirectWrite for the supplied word.</summary>
  /// <param name="analyzer">The DirectWrite text analyzer.</param>
  /// <param name="text">The pinned text.</param>
  /// <param name="length">The number of UTF-16 code units in the word.</param>
  /// <param name="locale">The pinned, null-terminated locale name.</param>
  /// <returns>The script analysis for the complete word.</returns>
  internal static DWRITE_SCRIPT_ANALYSIS Analyze(IDWriteTextAnalyzer* analyzer, char* text, uint length, char* locale)
  {
    var callbacks = new HindiProbeScriptAnalysis(text, length, locale);
    var unknown = Wrappers.GetOrCreateComInterfaceForObject(callbacks, CreateComInterfaceFlags.None);
    nint source = 0;
    nint sink = 0;
    try
    {
      var sourceId = typeof(IHindiProbeAnalysisSource).GUID;
      var sinkId = typeof(IHindiProbeAnalysisSink).GUID;
      Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in sourceId, out source));
      Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in sinkId, out sink));
      Marshal.ThrowExceptionForHR(analyzer->AnalyzeScript(
          (IDWriteTextAnalysisSource*)source, 0, length, (IDWriteTextAnalysisSink*)sink));
      if (!callbacks.completeWord)
      {
        throw new InvalidDataException("The Hindi test word did not form a single DirectWrite script run.");
      }

      return callbacks.script;
    }
    finally
    {
      if (sink != 0)
      {
        Marshal.Release(sink);
      }

      if (source != 0)
      {
        Marshal.Release(source);
      }

      Marshal.Release(unknown);
    }
  }

  /// <inheritdoc/>
  public int GetTextAtPosition(uint position, char** text, uint* length)
  {
    *length = position < wordLength ? wordLength - position : 0;
    *text = *length != 0 ? word + position : null;
    return 0;
  }

  /// <inheritdoc/>
  public int GetTextBeforePosition(uint position, char** text, uint* length)
  {
    *length = position <= wordLength ? position : 0;
    *text = *length != 0 ? word : null;
    return 0;
  }

  /// <inheritdoc/>
  public DWRITE_READING_DIRECTION GetParagraphReadingDirection() =>
      DWRITE_READING_DIRECTION.DWRITE_READING_DIRECTION_LEFT_TO_RIGHT;

  /// <inheritdoc/>
  public int GetLocaleName(uint position, uint* length, char** locale)
  {
    *length = position < wordLength ? wordLength - position : 0;
    *locale = wordLocale;
    return 0;
  }

  /// <inheritdoc/>
  public int GetNumberSubstitution(uint position, uint* length, IDWriteNumberSubstitution** substitution)
  {
    *length = position < wordLength ? wordLength - position : 0;
    *substitution = null;
    return 0;
  }

  /// <inheritdoc/>
  public int SetScriptAnalysis(uint position, uint length, DWRITE_SCRIPT_ANALYSIS* analysis)
  {
    this.completeWord = position == 0 && length == wordLength;
    this.script = *analysis;
    return 0;
  }

  /// <inheritdoc/>
  public int SetLineBreakpoints(uint position, uint length, DWRITE_LINE_BREAKPOINT* breakpoints) => 0;

  /// <inheritdoc/>
  public int SetBidiLevel(uint position, uint length, byte explicitLevel, byte resolvedLevel) => 0;

  /// <inheritdoc/>
  public int SetNumberSubstitution(uint position, uint length, IDWriteNumberSubstitution* substitution) => 0;
}
#endif
