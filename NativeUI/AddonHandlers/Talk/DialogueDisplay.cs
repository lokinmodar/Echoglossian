// <copyright file="DialogueDisplay.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Talk;

/// <summary>
///     Keeps the raw dialogue alongside its overlay and native projections.
///     A glossary revision never becomes input to the next revision.
/// </summary>
internal sealed class DialogueDisplay
{
  private readonly string rawName = string.Empty;
  private readonly string rawText = string.Empty;
  private readonly string source = string.Empty;
  private readonly string target = string.Empty;
  private readonly int? directEngine;
  private readonly long revision;

  /// <summary>
  ///     Initializes a new instance of the <see cref="DialogueDisplay"/> class
  ///     for a fresh or stored translation, using the engine that produced it.
  /// </summary>
  internal DialogueDisplay(
      string name,
      string text,
      int? engine,
      string source,
      string target,
      Config config,
      Func<string, string> normalize)
  {
    this.rawName = name;
    this.rawText = text;
    this.source = source;
    this.target = target;
    this.directEngine = engine is int id && LlmSurfaceGroupRoutingPolicy.IsDirectEngine(id)
        ? id
        : null;
    if (this.directEngine.HasValue && config.EnableLocalGlossaryReplacements)
    {
      var matcher = StructuredDialogueGlossaryStore.GetLocalMatcher(
          source, target, out this.revision);
      if (matcher != null)
      {
        name = matcher.Apply(name);
        text = matcher.Apply(text);
      }
    }

    this.Name = name;
    this.Text = text;
    var strip = config.RemoveDiacriticsWhenUsingReplacementTalkBTalk;
    this.NativeName = strip ? normalize(name) : name;
    this.NativeText = strip ? normalize(text) : text;
  }

  /// <summary>
  ///     Initializes the empty presentation used before a translation arrives.
  /// </summary>
  private DialogueDisplay()
  {
  }

  /// <summary>Gets the empty presentation.</summary>
  internal static DialogueDisplay Empty { get; } = new();

  /// <summary>Gets the translated overlay name.</summary>
  internal string Name { get; } = string.Empty;

  /// <summary>Gets the translated overlay body.</summary>
  internal string Text { get; } = string.Empty;

  /// <summary>Gets the normalized native name.</summary>
  internal string NativeName { get; } = string.Empty;

  /// <summary>Gets the normalized native body.</summary>
  internal string NativeText { get; } = string.Empty;

  /// <summary>
  ///     Reuses the current presentation until local replacements change.
  /// </summary>
  internal DialogueDisplay Refresh(Config config, Func<string, string> normalize)
  {
    if (!this.directEngine.HasValue || this.revision == (config.EnableLocalGlossaryReplacements
            ? StructuredDialogueGlossaryStore.LocalRevision
            : 0))
    {
      return this;
    }

    return new DialogueDisplay(
        this.rawName, this.rawText, this.directEngine, this.source, this.target, config, normalize);
  }
}
