// <copyright file="UnavailableTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators;

/// <summary>
///     Safe fallback translator used when the configured engine cannot be
///     instantiated during bootstrap.
/// </summary>
internal sealed class UnavailableTranslator : ITranslator
{
  /// <summary>
  ///     Signals that no translation is available so the caller can choose its display fallback.
  /// </summary>
  /// <param name="text">The source text.</param>
  /// <param name="sourceLanguage">The source language code.</param>
  /// <param name="targetLanguage">The target language code.</param>
  /// <returns><see langword="null"/> because no engine handled the request.</returns>
  public string? Translate(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    return null;
  }

  /// <summary>
  ///     Signals that no translation is available so the caller can choose its display fallback.
  /// </summary>
  /// <param name="text">The source text.</param>
  /// <param name="sourceLanguage">The source language code.</param>
  /// <param name="targetLanguage">The target language code.</param>
  /// <returns>A completed task containing <see langword="null"/>.</returns>
  public Task<string?> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    return Task.FromResult<string?>(null);
  }
}
