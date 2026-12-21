// <copyright file="JournalDetailNativeBodyFlowHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Provides JournalDetail-local snapshot, reflow, and restore helpers for
///     the native quest-detail body flow when translated text grows beyond the
///     original English layout budget.
/// </summary>
internal sealed unsafe class JournalDetailNativeBodyFlowHelper
{
  private readonly Dictionary<nint, LayoutChange> changes = [];

  /// <summary>
  /// Reflows measured rows inside their own sections, then moves the sections
  /// inside the canvas. The ULD root is the footer, not the scroll container.
  /// </summary>
  internal void Apply(
      AtkResNode* canvas,
      AtkTextNode* description,
      IReadOnlyList<nint> objectives,
      IReadOnlyList<nint> summaries,
      AtkResNode* footer,
      AtkComponentScrollBar* scrollBar)
  {
    List<JournalDetailNativeBodyFlowBlockSnapshot> sections = [];
    Dictionary<nint, ushort> heights = [];

    void AddSection(AtkResNode* section, AtkTextNode* text, int height)
    {
      if (section == null || section->ParentNode != canvas)
      {
        return;
      }

      var key = text == null ? (nint)section : (nint)text;
      sections.Add(new JournalDetailNativeBodyFlowBlockSnapshot(
          (nint)section,
          ClampToShort(section->X),
          ClampToShort(section->Y),
          section->Width,
          section->Height,
          key,
          text == null ? (short)0 : ClampToShort(text->X),
          text == null ? (short)0 : ClampToShort(text->Y),
          text == null ? (ushort)0 : text->Width,
          text == null ? (ushort)0 : text->Height,
          text == null ? default : text->TextFlags,
          text == null ? (byte)0 : text->FontSize,
          0));
      heights[key] = (ushort)Math.Clamp(height, section->Height, ushort.MaxValue);
    }

    void AddRows(IReadOnlyList<nint> rows)
    {
      if (rows.Count == 0)
      {
        return;
      }

      var first = (AtkTextNode*)rows[0];
      var section = first->ParentNode->ParentNode;
      if (section == null || section->ParentNode != canvas)
      {
        return;
      }

      var growth = 0;
      for (var i = 0; i < rows.Count; i++)
      {
        var text = (AtkTextNode*)rows[i];
        var row = text->ParentNode;
        // The allocated line box ends at the next row, not at the template's
        // fixed height. A 110-high summary can already occupy 441 units.
        var nextY = i + 1 < rows.Count
            ? ((AtkTextNode*)rows[i + 1])->ParentNode->Y
            : section->Height;
        var available = Math.Max(0, (int)(nextY - row->Y));
        var required = (int)Math.Ceiling(text->Y + text->Height);
        this.SetLayout(row, row->Y + growth, Math.Max(row->Height, required));
        growth += Math.Max(0, required - available);
      }

      AddSection(section, first, section->Height + growth);
    }

    AddSection(description->ParentNode, description, (int)Math.Ceiling(description->Y + description->Height));
    AddRows(objectives);
    AddRows(summaries);
    if (footer != null)
    {
      AddSection(footer, null, footer->Height);
    }

    if (sections.Count == 0)
    {
      return;
    }

    sections.Sort(static (a, b) => a.WrapperY.CompareTo(b.WrapperY));
    var bottom = sections.Max(static block => block.WrapperY + block.WrapperHeight);
    var container = new JournalDetailNativeBodyFlowContainerSnapshot(
        (nint)canvas, 0, canvas->Height, ClampToShort(Math.Max(0, canvas->Height - bottom)));
    var plan = CalculateVerticalLayoutPlan(sections, heights, [container]);
    foreach (var section in plan.BlockPlans)
    {
      this.SetLayout((AtkResNode*)section.WrapperNodeAddress, section.WrapperY, section.WrapperHeight);
    }

    this.SetLayout(canvas, canvas->Y, plan.ContainerPlans[0].Height);
    this.SynchronizeScrollBar(canvas, scrollBar, restore: false);
  }

  /// <summary>Records only coordinates and extents that the plugin actually changes.</summary>
  private void SetLayout(AtkResNode* node, float y, int height)
  {
    var targetHeight = (ushort)Math.Clamp(height, 0, ushort.MaxValue);
    if (node->Y == y && node->Height == targetHeight)
    {
      return;
    }

    var change = new LayoutChange(node->Y, node->Height, y, targetHeight);
    this.changes[(nint)node] = change;
    change.Apply(node, restore: false);
  }

  /// <summary>Visits only parents reacquired from the current addon, never a cached pointer.</summary>
  internal void Synchronize(
      AtkResNode* canvas,
      AtkTextNode* description,
      IReadOnlyList<nint> objectives,
      IReadOnlyList<nint> summaries,
      AtkResNode* footer,
      AtkComponentScrollBar* scrollBar,
      bool restore)
  {
    void Update(AtkResNode* node)
    {
      if (node != null && this.changes.TryGetValue((nint)node, out var change))
      {
        change.Apply(node, restore);
      }
    }

    void UpdateRows(IReadOnlyList<nint> rows)
    {
      if (rows.Count != 0)
      {
        Update(((AtkTextNode*)rows[0])->ParentNode->ParentNode);
        foreach (var address in rows)
        {
          Update(((AtkTextNode*)address)->ParentNode);
        }
      }
    }

    if (canvas != null && this.changes.Count != 0)
    {
      Update(canvas);
      if (description != null)
      {
        Update(description->ParentNode);
      }

      UpdateRows(objectives);
      UpdateRows(summaries);
      Update(footer);
      this.SynchronizeScrollBar(canvas, scrollBar, restore);
    }

    if (restore)
    {
      this.Clear();
    }
  }

  /// <summary>
  /// Rebinds the live canvas the same way JournalDetail does on refresh. The
  /// game calculates the thumb, scroll limit and wheel events from node 47.
  /// </summary>
  private void SynchronizeScrollBar(AtkResNode* canvas, AtkComponentScrollBar* scrollBar, bool restore)
  {
    if (scrollBar == null || !scrollBar->IsVertical || scrollBar->ContentNode != canvas ||
        (!restore && scrollBar->IsBeingDragged) ||
        !this.changes.TryGetValue((nint)canvas, out var change) ||
        canvas->Height != (restore ? change.Height : change.NewHeight))
    {
      return;
    }

    var viewport = scrollBar->ContentCollisionNode;
    if (viewport == null || viewport->NodeId != 47 || viewport->ParentNode != canvas->ParentNode ||
        viewport->Height == 0)
    {
      return;
    }

    var previousHeight = restore ? change.NewHeight : change.Height;
    var previousRange = Math.Max(0, previousHeight - viewport->Height);
    if (scrollBar->ContentNodeOffScreenLength != previousRange ||
        previousRange == Math.Max(0, canvas->Height - viewport->Height))
    {
      return;
    }

    // SetContentNode takes the live Y as its origin. Rewind first so that
    // repeated reflows cannot accumulate the reader's current scroll offset.
    var position = scrollBar->IsBeingDragged ? scrollBar->PendingScrollPosition : scrollBar->ScrollPosition;
    if (scrollBar->ScrollPosition != 0 || scrollBar->PendingScrollPosition != 0)
    {
      scrollBar->SetScrollPosition(0);
    }

    scrollBar->SetContentNode(canvas, viewport);
    if (position > 0 && scrollBar->ContentNodeOffScreenLength > 0)
    {
      scrollBar->SetScrollPosition(position);
    }
  }

  /// <summary>Drops retired geometry when the game replaces the addon.</summary>
  internal void Clear() => this.changes.Clear();

  /// <summary>Tracks vertical geometry without owning scroll position or horizontal anchors.</summary>
  private readonly record struct LayoutChange(float Y, ushort Height, float NewY, ushort NewHeight)
  {
    /// <summary>Preserves any new value assigned by the game.</summary>
    internal void Apply(AtkResNode* node, bool restore)
    {
      if (this.Y != this.NewY && node->Y == (restore ? this.NewY : this.Y))
      {
        node->SetYFloat(restore ? this.Y : this.NewY);
      }

      if (this.Height != this.NewHeight && node->Height == (restore ? this.NewHeight : this.Height))
      {
        node->SetHeight(restore ? this.Height : this.NewHeight);
      }
    }
  }

  /// <summary>
  ///     Calculates the wrapper positions and container heights implied by one
  ///     measured vertical text flow.
  /// </summary>
  /// <param name="flowBlocks">The ordered original flow blocks.</param>
  /// <param name="desiredWrapperHeights">
  ///     The desired wrapper heights keyed by text-node address after
  ///     translated measurement.
  /// </param>
  /// <param name="containerSnapshots">The captured container snapshots.</param>
  /// <returns>The calculated layout plan.</returns>
  internal static JournalDetailNativeBodyFlowLayoutPlan CalculateVerticalLayoutPlan(
      IReadOnlyList<JournalDetailNativeBodyFlowBlockSnapshot> flowBlocks,
      IReadOnlyDictionary<nint, ushort> desiredWrapperHeights,
      IReadOnlyList<JournalDetailNativeBodyFlowContainerSnapshot> containerSnapshots)
  {
    List<JournalDetailNativeBodyFlowBlockLayoutPlan> blockPlans = [];
    var cumulativeDelta = 0f;
    var finalBottom = 0f;

    foreach (var block in flowBlocks)
    {
      var wrapperHeight = desiredWrapperHeights.TryGetValue(
          block.TextNodeAddress,
          out var desiredWrapperHeight)
          ? desiredWrapperHeight
          : block.WrapperHeight;
      var wrapperY = block.WrapperY + cumulativeDelta;
      blockPlans.Add(
          new JournalDetailNativeBodyFlowBlockLayoutPlan(
              block.WrapperNodeAddress,
              block.WrapperX,
              ClampToShort(wrapperY),
              wrapperHeight));
      finalBottom = Math.Max(
          finalBottom,
          wrapperY + wrapperHeight);
      cumulativeDelta += wrapperHeight - block.WrapperHeight;
    }

    List<JournalDetailNativeBodyFlowContainerLayoutPlan> containerPlans = [];
    foreach (var containerSnapshot in containerSnapshots)
    {
      var desiredHeight = Math.Max(
          containerSnapshot.Height,
          containerSnapshot.FlowOriginY + finalBottom + containerSnapshot.BottomPadding);
      containerPlans.Add(
          new JournalDetailNativeBodyFlowContainerLayoutPlan(
              containerSnapshot.ContainerNodeAddress,
              (ushort)Math.Clamp(
                  Math.Ceiling(desiredHeight),
                  ushort.MinValue,
                  ushort.MaxValue)));
    }

    return new JournalDetailNativeBodyFlowLayoutPlan(
        blockPlans,
        containerPlans);
  }

  /// <summary>
  ///     Clamps one local coordinate to the short range expected by native
  ///     node positioning helpers.
  /// </summary>
  /// <param name="value">The coordinate to clamp.</param>
  /// <returns>The clamped coordinate.</returns>
  private static short ClampToShort(
      float value)
  {
    return (short)Math.Clamp(
        Math.Round(value),
        short.MinValue,
        short.MaxValue);
  }
}

/// <summary>
///     Captures one reflowable native text block.
/// </summary>
/// <param name="WrapperNodeAddress">The wrapper node address.</param>
/// <param name="WrapperX">The original wrapper X.</param>
/// <param name="WrapperY">The original wrapper Y.</param>
/// <param name="WrapperWidth">The original wrapper width.</param>
/// <param name="WrapperHeight">The original wrapper height.</param>
/// <param name="TextNodeAddress">The inner text-node address.</param>
/// <param name="TextOffsetX">The original text offset X inside the wrapper.</param>
/// <param name="TextOffsetY">The original text offset Y inside the wrapper.</param>
/// <param name="TextWidth">The original text-node width.</param>
/// <param name="TextHeight">The original text-node height.</param>
/// <param name="TextFlags">The original text flags.</param>
/// <param name="FontSize">The original font size.</param>
/// <param name="BottomPadding">
///     The original bottom padding between the text bottom and wrapper bottom.
/// </param>
internal sealed record JournalDetailNativeBodyFlowBlockSnapshot(
    nint WrapperNodeAddress,
    short WrapperX,
    short WrapperY,
    ushort WrapperWidth,
    ushort WrapperHeight,
    nint TextNodeAddress,
    short TextOffsetX,
    short TextOffsetY,
    ushort TextWidth,
    ushort TextHeight,
    TextFlags TextFlags,
    byte FontSize,
    short BottomPadding);

/// <summary>
///     Captures one container that should grow together with a native text
///     flow.
/// </summary>
/// <param name="ContainerNodeAddress">The container node address.</param>
/// <param name="FlowOriginY">The flow origin Y inside the container.</param>
/// <param name="Height">The original container height.</param>
/// <param name="BottomPadding">The original bottom padding below the flow.</param>
internal sealed record JournalDetailNativeBodyFlowContainerSnapshot(
    nint ContainerNodeAddress,
    short FlowOriginY,
    ushort Height,
    short BottomPadding);

/// <summary>
///     Captures the calculated reflow plan for one native vertical text flow.
/// </summary>
/// <param name="BlockPlans">The ordered wrapper position and size plans.</param>
/// <param name="ContainerPlans">The container height plans.</param>
internal sealed record JournalDetailNativeBodyFlowLayoutPlan(
    IReadOnlyList<JournalDetailNativeBodyFlowBlockLayoutPlan> BlockPlans,
    IReadOnlyList<JournalDetailNativeBodyFlowContainerLayoutPlan> ContainerPlans);

/// <summary>
///     Captures the calculated position and height for one wrapper block after
///     translated reflow.
/// </summary>
/// <param name="WrapperNodeAddress">The wrapper node address.</param>
/// <param name="WrapperX">The wrapper X position.</param>
/// <param name="WrapperY">The wrapper Y position.</param>
/// <param name="WrapperHeight">The wrapper height.</param>
internal sealed record JournalDetailNativeBodyFlowBlockLayoutPlan(
    nint WrapperNodeAddress,
    short WrapperX,
    short WrapperY,
    ushort WrapperHeight);

/// <summary>
///     Captures the calculated height for one container after native text
///     reflow.
/// </summary>
/// <param name="ContainerNodeAddress">The container node address.</param>
/// <param name="Height">The calculated container height.</param>
internal sealed record JournalDetailNativeBodyFlowContainerLayoutPlan(
    nint ContainerNodeAddress,
    ushort Height);
