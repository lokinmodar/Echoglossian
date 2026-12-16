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
    return TryGrow(textNode, measuredWidth, availableWidth, nodes, rightAnchor);
  }

  /// <summary>Fits a previously measured label to the current control without measuring the same text again.</summary>
  /// <param name="textNode">The current label.</param>
  /// <param name="measuredWidth">The game's unwrapped width in local units.</param>
  /// <param name="availableWidth">The space for the label before growth.</param>
  /// <param name="nodes">The live control, background and hit area in parent-first order.</param>
  /// <param name="rightAnchor">The control whose right edge must stay fixed, if any.</param>
  /// <returns>The owned width changes, or null if no growth applies.</returns>
  internal static NativeTextWidthReflow? TryGrow(
      AtkTextNode* textNode,
      ushort measuredWidth,
      int availableWidth,
      ReadOnlySpan<nint> nodes,
      AtkResNode* rightAnchor = null)
  {
    if (textNode == null || measuredWidth > short.MaxValue || availableWidth <= 0 || availableWidth > short.MaxValue)
    {
      return null;
    }

    var growth = ResolveGrowth(measuredWidth, availableWidth);
    // The game can shrink just the label while its containing slot keeps the full capacity.
    if (growth == 0 && measuredWidth <= textNode->Width)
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

  /// <summary>Repairs reset widths or releases the surviving parts of a rebuilt control.</summary>
  /// <param name="textNode">The live label.</param>
  /// <param name="nodes">The control's current nodes in capture order.</param>
  /// <param name="reuse">Whether the current text and font still match the measurement.</param>
  /// <returns>True if the same layout could be reused.</returns>
  internal bool TryReapply(AtkTextNode* textNode, ReadOnlySpan<nint> nodes, bool reuse)
  {
    if (this.widths.Length != nodes.Length + 1 || nodes.IsEmpty || nodes[0] != this.widths[0].Node)
    {
      return false;
    }

    var needsRepair = false;
    for (var i = 0; reuse && i < this.widths.Length; i++)
    {
      var current = (AtkResNode*)(i == nodes.Length ? (nint)textNode : nodes[i]);
      var change = this.widths[i];
      if (current == null)
      {
        reuse = false;
        break;
      }

      var width = current->Width;
      if (width != change.Original && width != change.Applied)
      {
        reuse = false;
        break;
      }

      if ((nint)current != change.Node)
      {
        // The same control can rebuild one child at either its base or inherited width.
        this.widths[i] = change with { Node = (nint)current };
      }

      needsRepair |= width != change.Applied;
    }

    if (reuse)
    {
      if (needsRepair)
      {
        this.Apply();
      }

      return true;
    }

    // A single child can be replaced while its parent still has our extra width.
    // Never visit the old child or use the enlarged parent as a new baseline.
    for (var i = 0; i < this.widths.Length; i++)
    {
      var current = i == nodes.Length ? (nint)textNode : nodes[i];
      if (current == this.widths[i].Node)
      {
        this.widths[i].Restore();
      }
    }

    return false;
  }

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
      change.Restore();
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
  private readonly record struct WidthChange(nint Node, ushort Original, ushort Applied)
  {
    /// <summary>Releases only the replacement width still present on a verified live node.</summary>
    internal void Restore()
    {
      var node = (AtkResNode*)this.Node;
      if (this.Original != this.Applied && node->Width == this.Applied)
      {
        node->SetWidth(this.Original);
      }
    }
  }
}
