// <copyright file="HoverTooltipEntry.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.UIOverlays.TextPresentation;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
/// Stores one immutable hover-tooltip registration plus its atomic freshness
/// timestamp and reusable text presentation.
/// </summary>
internal sealed class HoverTooltipEntry
{
    private long lastUpdatedUtcTicks;

    private HoverTooltipEntry(
        Vector2 topLeft,
        Vector2 bottomRight,
        string title,
        string body,
        bool enabled,
        bool useGeneralFont,
        bool displaysOriginalSwapText,
        bool richOriginalBodyCaptureResolved,
        RichOriginalTextPresentation? richOriginalBodyPresentation,
        string surface,
        HoverTooltipAnchorKind anchorKind,
        HoverTooltipPreparedText preparedTitle,
        HoverTooltipPreparedText preparedBody,
        DateTime lastUpdatedUtc)
    {
        this.TopLeft = topLeft;
        this.BottomRight = bottomRight;
        this.Title = title;
        this.Body = body;
        this.Enabled = enabled;
        this.UseGeneralFont = useGeneralFont;
        this.DisplaysOriginalSwapText = displaysOriginalSwapText;
        this.RichOriginalBodyCaptureResolved = richOriginalBodyCaptureResolved;
        this.RichOriginalBodyPresentation = richOriginalBodyPresentation;
        this.Surface = surface;
        this.AnchorKind = anchorKind;
        this.PreparedTitle = preparedTitle;
        this.PreparedBody = preparedBody;
        this.lastUpdatedUtcTicks = lastUpdatedUtc.Ticks;
    }

    internal Vector2 TopLeft { get; }

    internal Vector2 BottomRight { get; }

    internal string Title { get; }

    internal string Body { get; }

    internal bool Enabled { get; }

    internal bool UseGeneralFont { get; }

    internal bool DisplaysOriginalSwapText { get; }

    internal bool RichOriginalBodyCaptureResolved { get; }

    internal RichOriginalTextPresentation? RichOriginalBodyPresentation { get; }

    internal string Surface { get; }

    internal HoverTooltipAnchorKind AnchorKind { get; }

    internal HoverTooltipPreparedText PreparedTitle { get; }

    internal HoverTooltipPreparedText PreparedBody { get; }

    /// <summary>
    /// Gets the latest registration or hover time for stale-entry cleanup.
    /// </summary>
    internal DateTime LastUpdatedUtc => new(
        Volatile.Read(ref this.lastUpdatedUtcTicks),
        DateTimeKind.Utc);

    /// <summary>
    /// Reuses an identical registration or creates a replacement while
    /// retaining prepared text whose source did not change.
    /// </summary>
    /// <param name="previousEntry">The previously registered entry, if any.</param>
    /// <param name="topLeft">The hover rectangle top-left corner.</param>
    /// <param name="bottomRight">The hover rectangle bottom-right corner.</param>
    /// <param name="title">The tooltip title.</param>
    /// <param name="body">The tooltip body.</param>
    /// <param name="enabled">Whether the tooltip is enabled.</param>
    /// <param name="useGeneralFont">Whether the general font is required.</param>
    /// <param name="displaysOriginalSwapText">Whether the body displays original swap text.</param>
    /// <param name="richOriginalBodyCaptureResolved">Whether rich capture has already been attempted.</param>
    /// <param name="richOriginalBodyPresentation">The owned rich body presentation, if any.</param>
    /// <param name="surface">The owning surface name.</param>
    /// <param name="anchorKind">The native anchor kind.</param>
    /// <param name="updatedUtc">The current registration time.</param>
    /// <returns>The prior entry when unchanged; otherwise a replacement.</returns>
    internal static HoverTooltipEntry RefreshOrCreate(
        HoverTooltipEntry? previousEntry,
        Vector2 topLeft,
        Vector2 bottomRight,
        string title,
        string body,
        bool enabled,
        bool useGeneralFont,
        bool displaysOriginalSwapText,
        bool richOriginalBodyCaptureResolved,
        RichOriginalTextPresentation? richOriginalBodyPresentation,
        string surface,
        HoverTooltipAnchorKind anchorKind,
        DateTime updatedUtc)
    {
        if (previousEntry != null &&
            previousEntry.TopLeft == topLeft &&
            previousEntry.BottomRight == bottomRight &&
            string.Equals(previousEntry.Title, title, StringComparison.Ordinal) &&
            string.Equals(previousEntry.Body, body, StringComparison.Ordinal) &&
            previousEntry.Enabled == enabled &&
            previousEntry.UseGeneralFont == useGeneralFont &&
            previousEntry.DisplaysOriginalSwapText == displaysOriginalSwapText &&
            previousEntry.RichOriginalBodyCaptureResolved == richOriginalBodyCaptureResolved &&
            ReferenceEquals(
                previousEntry.RichOriginalBodyPresentation,
                richOriginalBodyPresentation) &&
            string.Equals(previousEntry.Surface, surface, StringComparison.Ordinal) &&
            previousEntry.AnchorKind == anchorKind)
        {
            previousEntry.Touch(updatedUtc);
            return previousEntry;
        }

        var preparedTitle = previousEntry != null &&
                            string.Equals(
                                previousEntry.Title,
                                title,
                                StringComparison.Ordinal)
            ? previousEntry.PreparedTitle
            : HoverTooltipPreparedText.Create(title);
        var preparedBody = previousEntry != null &&
                           string.Equals(
                               previousEntry.Body,
                               body,
                               StringComparison.Ordinal)
            ? previousEntry.PreparedBody
            : HoverTooltipPreparedText.Create(body);
        return new HoverTooltipEntry(
            topLeft,
            bottomRight,
            title,
            body,
            enabled,
            useGeneralFont,
            displaysOriginalSwapText,
            richOriginalBodyCaptureResolved,
            richOriginalBodyPresentation,
            surface,
            anchorKind,
            preparedTitle,
            preparedBody,
            updatedUtc);
    }

    /// <summary>
    /// Refreshes this entry without replacing its immutable render content.
    /// </summary>
    /// <param name="updatedUtc">The current registration or hover time.</param>
    internal void Touch(DateTime updatedUtc)
    {
        Interlocked.Exchange(ref this.lastUpdatedUtcTicks, updatedUtc.Ticks);
    }
}
