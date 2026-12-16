// <copyright file="NativeTextWidthReflow.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Tracks the width changes owned by one native single-line label.</summary>
internal sealed unsafe class NativeTextWidthReflow
{
  private readonly WidthChange[] widths;
  private readonly nint rightAnchoredNode;
  private readonly float originalX;
  private readonly float appliedX;

  /// <summary>Captures and applies the live geometry for a measured width change.</summary>
  /// <param name="textNode">The label.</param>
  /// <param name="measuredWidth">The unwrapped draw width.</param>
  /// <param name="growth">The extra width required by the label.</param>
  /// <param name="nodes">The control, backgrounds, and hit area that share this width change.</param>
  /// <param name="rightAnchor">The control whose right edge must stay fixed, if any.</param>
  private NativeTextWidthReflow(
      AtkTextNode* textNode,
      ushort measuredWidth,
      int growth,
      ReadOnlySpan<nint> nodes,
      AtkResNode* rightAnchor)
  {
    this.widths = new WidthChange[nodes.Length + 1];
    // Capture before mutating. Native parent resizing can also resize anchored children.
    for (var i = 0; i < nodes.Length; i++)
    {
      var node = (AtkResNode*)nodes[i];
      this.widths[i] = new WidthChange(nodes[i], node->Width, (ushort)(node->Width + growth));
    }

    this.widths[^1] = new WidthChange(
        (nint)textNode, textNode->Width, Math.Max(textNode->Width, measuredWidth));
    this.rightAnchoredNode = (nint)rightAnchor;
    if (rightAnchor != null)
    {
      this.originalX = rightAnchor->X;
      this.appliedX = this.originalX - growth;
    }

    this.Apply();
  }

  /// <summary>Applies the recorded sizes from parent to child and then anchors the resized control.</summary>
  private void Apply()
  {
    foreach (var change in this.widths)
    {
      var node = (AtkResNode*)change.Node;
      if (node->Width != change.Applied)
      {
        node->SetWidth(change.Applied);
      }
    }

    var anchor = (AtkResNode*)this.rightAnchoredNode;
    if (anchor != null && anchor->X != this.appliedX)
    {
      anchor->SetXFloat(this.appliedX);
    }
  }

  /// <summary>Grows a known control from its live text capacity and the game's text measurement.</summary>
  /// <param name="textNode">The label.</param>
  /// <param name="text">The translated label.</param>
  /// <param name="availableWidth">The label capacity inside the current background.</param>
  /// <param name="nodes">The control, backgrounds, and hit area to grow together.</param>
  /// <param name="rightAnchor">The control to expand to the left, if any.</param>
  /// <returns>The mutation to restore, or null when the label fits or the layout is unavailable.</returns>
  public static NativeTextWidthReflow? TryGrow(
      AtkTextNode* textNode,
      string text,
      int availableWidth,
      ReadOnlySpan<nint> nodes,
      AtkResNode* rightAnchor = null)
  {
    if (availableWidth <= 0 || availableWidth > short.MaxValue)
    {
      return null;
    }

    var measuredWidth = NativeTextNodeLayoutHelper.MeasureReplacementCandidateWidth(textNode, text);
    var growth = ResolveGrowth(measuredWidth, availableWidth);
    if (growth == 0)
    {
      return null;
    }

    foreach (var address in nodes)
    {
      var node = (AtkResNode*)address;
      if (node == null || node->Width == 0 || node->Width + growth > short.MaxValue)
      {
        return null;
      }
    }

    return new NativeTextWidthReflow(textNode, measuredWidth, growth, nodes, rightAnchor);
  }

  /// <summary>Computes the extra width required for the translated text.</summary>
  /// <param name="measuredWidth">The result of the native text measurement.</param>
  /// <param name="availableWidth">The text capacity in the original control.</param>
  /// <returns>The positive difference, or zero if no usable growth is needed.</returns>
  internal static int ResolveGrowth(ushort measuredWidth, int availableWidth) =>
      measuredWidth <= short.MaxValue ? Math.Max(0, measuredWidth - availableWidth) : 0;

  /// <summary>Checks whether the game retained the applied geometry across a repaint.</summary>
  /// <returns>True if the recorded widths and anchored position are still in place.</returns>
  public bool IsApplied()
  {
    foreach (var change in this.widths)
    {
      if (((AtkResNode*)change.Node)->Width != change.Applied)
      {
        return false;
      }
    }

    return this.rightAnchoredNode == 0 || ((AtkResNode*)this.rightAnchoredNode)->X == this.appliedX;
  }

  /// <summary>Restores each value that still belongs to the plugin.</summary>
  public void Restore()
  {
    foreach (var change in this.widths)
    {
      var node = (AtkResNode*)change.Node;
      if (change.Original != change.Applied && node->Width == change.Applied)
      {
        node->SetWidth(change.Original);
      }
    }

    var anchor = (AtkResNode*)this.rightAnchoredNode;
    if (anchor != null && anchor->X == this.appliedX)
    {
      anchor->SetXFloat(this.originalX);
    }
  }

  /// <summary>Stores the original and applied widths of one native node.</summary>
  /// <param name="Node">The live node address.</param>
  /// <param name="Original">The width before growth.</param>
  /// <param name="Applied">The width written by the plugin.</param>
  private readonly record struct WidthChange(nint Node, ushort Original, ushort Applied);
}
