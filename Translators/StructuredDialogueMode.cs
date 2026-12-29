// <copyright file="StructuredDialogueMode.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators;

/// <summary>Selects the response contract for an LLM dialogue request.</summary>
public enum StructuredDialogueMode
{
  /// <summary>Try structured output and allow the provider's normal compatibility fallback.</summary>
  Auto = 0,

  /// <summary>Require structured output without retrying as free text.</summary>
  Structured = 1,

  /// <summary>Use the text prompt directly.</summary>
  PlainText = 2,
}
