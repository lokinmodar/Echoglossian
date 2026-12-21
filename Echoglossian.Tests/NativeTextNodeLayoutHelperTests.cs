// <copyright file="NativeTextNodeLayoutHelperTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers reusable geometry calculations in the native text-node reflow
///     helper.
/// </summary>
public class NativeTextNodeLayoutHelperTests
{
    /// <summary>
    ///     Ensures releasing Tooltip reflow restores the game's sizing flags
    ///     while those flags are still owned by the helper.
    /// </summary>
    [Fact]
    public void ResolveReleasedTextReflowFlags_RestoresSuspendedAutomaticSizing()
    {
        var originalFlags = TextFlags.AutoAdjustNodeSize | TextFlags.MultiLine;
        var currentFlags = TextFlags.WordWrap |
                           TextFlags.MultiLine |
                           TextFlags.Edge;

        var resolved = NativeTextNodeLayoutHelper.ResolveReleasedTextReflowFlags(
            currentFlags,
            originalFlags);

        Assert.Equal(originalFlags | TextFlags.Edge, resolved);
    }

    /// <summary>Checks that a freshly repainted native tooltip can own a new set of sizing flags.</summary>
    [Fact]
    public void ResolveReleasedTextReflowFlags_PreservesNativeRepaint()
    {
        var currentFlags = TextFlags.AutoAdjustNodeSize | TextFlags.WordWrap | TextFlags.MultiLine;
        var resolved = NativeTextNodeLayoutHelper.ResolveReleasedTextReflowFlags(
            currentFlags,
            TextFlags.AutoAdjustNodeSize);

        Assert.Equal(currentFlags, resolved);
    }

    /// <summary>
    ///     Ensures compact measurement with a retained original layout baseline
    ///     returns to the same short height after a longer translation.
    /// </summary>
    /// <param name="primaryHeight">The captured primary container height.</param>
    /// <param name="secondaryHeight">The captured secondary container height.</param>
    [Theory]
    [InlineData(192, 42)]
    [InlineData(42, 192)]
    public void CompactTooltipReflow_ShortLongShortHasNoHeightHighWaterMark(
        ushort primaryHeight, ushort secondaryHeight)
    {
        ushort liveHeight = 192;
        ushort[] drawHeights = [38, 110, 38];
        ushort[] expectedContainerHeights = [46, 118, 46];

        for (var i = 0; i < drawHeights.Length; i++)
        {
            var measured = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
                liveWidth: 392,
                liveHeight: liveHeight,
                drawWidth: 368,
                drawHeight: drawHeights[i],
                textFlags: TextFlags.WordWrap | TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize,
                preferCompactWrappedHeight: true);
            var containerHeight = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
                primaryContainerExtent: primaryHeight,
                secondaryContainerExtent: secondaryHeight,
                currentTextExtent: 37,
                measuredTextExtent: measured.Height,
                minimumSecondaryPadding: 8,
                preferCompactDetachedBaseline: true);
            var containerWidth = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
                primaryContainerExtent: 408,
                secondaryContainerExtent: 408,
                currentTextExtent: 392,
                measuredTextExtent: measured.Width,
                minimumSecondaryPadding: 8);

            Assert.Equal(drawHeights[i], measured.Height);
            Assert.Equal(expectedContainerHeights[i], containerHeight);
            Assert.Equal((ushort)392, measured.Width);
            Assert.Equal((ushort)408, containerWidth);
            liveHeight = measured.Height;
        }
    }

    /// <summary>
    ///     Ensures compact tooltip baselines still grow to fit every measured
    ///     translated line plus the background's required vertical padding.
    /// </summary>
    /// <param name="drawHeight">The measured multiline translation height.</param>
    /// <param name="expectedHeight">The container height including padding.</param>
    [Theory]
    [InlineData(74, 82)]
    [InlineData(240, 248)]
    public void CompactTooltipReflow_PreservesLongTranslatedDrawHeightAndPadding(
        ushort drawHeight, ushort expectedHeight)
    {
        var measured = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
            liveWidth: 392,
            liveHeight: 42,
            drawWidth: 368,
            drawHeight: drawHeight,
            textFlags: TextFlags.WordWrap | TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize,
            preferCompactWrappedHeight: true);
        var containerHeight = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 192,
            secondaryContainerExtent: 42,
            currentTextExtent: 37,
            measuredTextExtent: measured.Height,
            minimumSecondaryPadding: 8,
            preferCompactDetachedBaseline: true);

        Assert.Equal(drawHeight, measured.Height);
        Assert.Equal(expectedHeight, containerHeight);
        Assert.Equal((ushort)392, measured.Width);
    }

    /// <summary>
    ///     Ensures wrapped text reflow prefers the draw height when the live
    ///     node height still reflects the stale one-line layout.
    /// </summary>
    [Fact]
    public void ResolveMeasuredTextExtent_PrefersDrawHeight_WhenWrappedNodeHeightIsStale()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
            liveWidth: 392,
            liveHeight: 42,
            drawWidth: 368,
            drawHeight: 74,
            textFlags: TextFlags.WordWrap | TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize);

        Assert.Equal((ushort)392, resolved.Width);
        Assert.Equal((ushort)74, resolved.Height);
    }

    /// <summary>
    ///     Ensures wrapped text measurement preserves the larger live height by
    ///     default when it may represent intentional game-owned padding rather
    ///     than a stale plugin-applied extent.
    /// </summary>
    [Fact]
    public void ResolveMeasuredTextExtent_PreservesWrappedLiveHeightByDefault_WhenItExceedsDrawHeight()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
            liveWidth: 392,
            liveHeight: 118,
            drawWidth: 368,
            drawHeight: 42,
            textFlags: TextFlags.WordWrap | TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize);

        Assert.Equal((ushort)392, resolved.Width);
        Assert.Equal((ushort)118, resolved.Height);
    }

    /// <summary>
    ///     Ensures zero-sized nodes still fall back to the text draw size.
    /// </summary>
    [Fact]
    public void ResolveMeasuredTextExtent_FallsBackToDrawSize_WhenLiveSizeIsMissing()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
            liveWidth: 0,
            liveHeight: 0,
            drawWidth: 120,
            drawHeight: 32,
            textFlags: default);

        Assert.Equal((ushort)120, resolved.Width);
        Assert.Equal((ushort)32, resolved.Height);
    }

    /// <summary>
    ///     Ensures wrapped native measurement does not keep a stale translated
    ///     high-water height when the live node was already left oversized by a
    ///     previous apply.
    /// </summary>
    [Fact]
    public void ResolveMeasuredTextExtent_IgnoresStaleWrappedLiveHeight_WhenDrawHeightIsShorter()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveMeasuredTextExtent(
            liveWidth: 392,
            liveHeight: 118,
            drawWidth: 368,
            drawHeight: 42,
            textFlags: TextFlags.WordWrap | TextFlags.MultiLine | TextFlags.AutoAdjustNodeSize,
            preferCompactWrappedHeight: true);

        Assert.Equal((ushort)392, resolved.Width);
        Assert.Equal((ushort)42, resolved.Height);
    }

    /// <summary>
    ///     Ensures pre-apply native width measurement honors explicit tooltip
    ///     line breaks instead of treating the whole payload as one unwrapped
    ///     line.
    /// </summary>
    [Fact]
    public void SplitMeasurementLines_SplitsExplicitCarriageReturnBreaks()
    {
        var lines = NativeTextNodeLayoutHelper.SplitMeasurementLines(
            "Linha um\rLinha dois\rLinha tres");

        Assert.Equal(
            [
                "Linha um",
                "Linha dois",
                "Linha tres",
            ],
            lines);
    }

    /// <summary>
    ///     Ensures the helper normalizes mixed Windows and Unix line endings so
    ///     native pre-apply width checks can measure the widest explicit line
    ///     instead of a concatenated paragraph.
    /// </summary>
    [Fact]
    public void SplitMeasurementLines_NormalizesMixedLineEndings()
    {
        var lines = NativeTextNodeLayoutHelper.SplitMeasurementLines(
            "Linha um\r\nLinha dois\nLinha tres");

        Assert.Equal(
            [
                "Linha um",
                "Linha dois",
                "Linha tres",
            ],
            lines);
    }

    /// <summary>
    ///     Ensures native reflow can widen the text node to the candidate text
    ///     draw width when the caller explicitly allows width growth.
    /// </summary>
    [Fact]
    public void ResolveReplacementWrapWidth_PrefersCandidateDrawWidth_WhenGrowthIsAllowed()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementWrapWidth(
            preferredWrapWidth: 171,
            candidateDrawWidth: 344,
            allowWidthGrowth: true);

        Assert.Equal((ushort)344, resolved);
    }

    /// <summary>
    ///     Ensures native reflow preserves the historical wrap width when the
    ///     caller does not allow horizontal growth.
    /// </summary>
    [Fact]
    public void ResolveReplacementWrapWidth_PreservesHistoricalWidth_WhenGrowthIsDisabled()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementWrapWidth(
            preferredWrapWidth: 171,
            candidateDrawWidth: 344,
            allowWidthGrowth: false);

        Assert.Equal((ushort)171, resolved);
    }

    /// <summary>
    ///     Ensures native reflow can still fall back to the candidate text draw
    ///     width when no historical wrap width is available.
    /// </summary>
    [Fact]
    public void ResolveReplacementWrapWidth_FallsBackToCandidateWidth_WhenHistoricalWidthIsMissing()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementWrapWidth(
            preferredWrapWidth: 0,
            candidateDrawWidth: 239,
            allowWidthGrowth: true);

        Assert.Equal((ushort)239, resolved);
    }

    /// <summary>
    ///     Ensures tooltip-style native reflow keeps the larger measured width
    ///     when the live text draw size still exceeds the preserved wrap width.
    /// </summary>
    [Fact]
    public void ResolveReplacementContainerWidth_PrefersMeasuredOverflow_WhenEnabled()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementContainerWidth(
            resolvedWrapWidth: 209,
            measuredWidth: 294,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)294, resolved);
    }

    /// <summary>
    ///     Ensures callers that do not opt into measured overflow continue to
    ///     preserve the historical wrap width.
    /// </summary>
    [Fact]
    public void ResolveReplacementContainerWidth_PreservesWrapWidth_WhenMeasuredOverflowIsDisabled()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementContainerWidth(
            resolvedWrapWidth: 209,
            measuredWidth: 294,
            preferMeasuredOverflow: false);

        Assert.Equal((ushort)209, resolved);
    }

    /// <summary>
    ///     Ensures native reflow still falls back to the preserved wrap width
    ///     when no post-apply measurement is available.
    /// </summary>
    [Fact]
    public void ResolveReplacementContainerWidth_FallsBackToWrapWidth_WhenMeasuredWidthIsMissing()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementContainerWidth(
            resolvedWrapWidth: 209,
            measuredWidth: 0,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)209, resolved);
    }

    /// <summary>
    ///     Ensures native signed-width underflow exposed through the unsigned
    ///     node field is rejected instead of expanding the Tooltip near 65K.
    /// </summary>
    [Fact]
    public void ResolveReplacementContainerWidth_RejectsUnsignedUnderflow()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolveReplacementContainerWidth(
            resolvedWrapWidth: 82,
            measuredWidth: 65503,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)82, resolved);
    }

    /// <summary>
    ///     Ensures post-apply native auto-sizing can keep a wider live text
    ///     node when the caller explicitly opted into preserving measured
    ///     overflow.
    /// </summary>
    [Fact]
    public void ResolvePostApplyTextNodeWidth_PreservesWiderNativeWidth_WhenMeasuredOverflowIsEnabled()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolvePostApplyTextNodeWidth(
            resolvedWrapWidth: 223,
            postApplyNodeWidth: 256,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)256, resolved);
    }

    /// <summary>
    ///     Ensures callers that do not opt into measured overflow still clamp
    ///     the live text node back to the preserved wrap width after native
    ///     reflow runs.
    /// </summary>
    [Fact]
    public void ResolvePostApplyTextNodeWidth_ReclampsToWrapWidth_WhenMeasuredOverflowIsDisabled()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolvePostApplyTextNodeWidth(
            resolvedWrapWidth: 223,
            postApplyNodeWidth: 256,
            preferMeasuredOverflow: false);

        Assert.Equal((ushort)223, resolved);
    }

    /// <summary>
    ///     Ensures post-apply sizing still falls back to the preserved wrap
    ///     width when the native node did not report any width after reflow.
    /// </summary>
    [Fact]
    public void ResolvePostApplyTextNodeWidth_FallsBackToWrapWidth_WhenNativeWidthIsMissing()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolvePostApplyTextNodeWidth(
            resolvedWrapWidth: 223,
            postApplyNodeWidth: 0,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)223, resolved);
    }

    /// <summary>
    ///     Ensures post-apply Tooltip sizing clamps the exact unsigned
    ///     underflow shape observed from native auto-sizing.
    /// </summary>
    [Fact]
    public void ResolvePostApplyTextNodeWidth_RejectsUnsignedUnderflow()
    {
        var resolved = NativeTextNodeLayoutHelper.ResolvePostApplyTextNodeWidth(
            resolvedWrapWidth: 82,
            postApplyNodeWidth: 65503,
            preferMeasuredOverflow: true);

        Assert.Equal((ushort)82, resolved);
    }

    /// <summary>
    ///     Ensures explicit Tooltip geometry can suspend native auto-sizing
    ///     without disabling wrapped multiline rendering.
    /// </summary>
    [Fact]
    public void ResolveSuspendedAutoAdjustTextFlags_PreservesWrappedRendering()
    {
        var currentFlags = TextFlags.Edge |
                           TextFlags.WordWrap |
                           TextFlags.MultiLine |
                           TextFlags.AutoAdjustNodeSize;

        var resolved = NativeTextNodeLayoutHelper
            .ResolveSuspendedAutoAdjustTextFlags(currentFlags);

        Assert.Equal(
            TextFlags.Edge | TextFlags.WordWrap | TextFlags.MultiLine,
            resolved);
    }

    /// <summary>
    ///     Ensures the secondary background width is left untouched when the
    ///     anchored node already fits inside the current bounds.
    /// </summary>
    [Fact]
    public void ResolveMinimumSecondaryWidthForAnchoredNode_ReturnsCurrentWidth_WhenAnchoredNodeIsAlreadyCovered()
    {
        var resolvedWidth = NativeTextNodeLayoutHelper.ResolveMinimumSecondaryWidthForAnchoredNode(
            secondaryContainerX: 100,
            currentSecondaryWidth: 220,
            anchoredNodeX: 260,
            anchoredNodeWidth: 24,
            preferredRightPadding: 8);

        Assert.Equal((ushort)220, resolvedWidth);
    }

    /// <summary>
    ///     Ensures the secondary background widens enough to cover an anchored
    ///     timer or spinner node when it would otherwise extend past the
    ///     current right edge.
    /// </summary>
    [Fact]
    public void ResolveMinimumSecondaryWidthForAnchoredNode_GrowsWidth_WhenAnchoredNodeExtendsPastCurrentBounds()
    {
        var resolvedWidth = NativeTextNodeLayoutHelper.ResolveMinimumSecondaryWidthForAnchoredNode(
            secondaryContainerX: 100,
            currentSecondaryWidth: 220,
            anchoredNodeX: 310,
            anchoredNodeWidth: 24,
            preferredRightPadding: 8);

        Assert.Equal((ushort)242, resolvedWidth);
    }

    /// <summary>
    ///     Ensures negative historical padding still results in coverage up to
    ///     the anchored node edge instead of shrinking the background further.
    /// </summary>
    [Fact]
    public void ResolveMinimumSecondaryWidthForAnchoredNode_ClampsNegativePaddingToZero()
    {
        var resolvedWidth = NativeTextNodeLayoutHelper.ResolveMinimumSecondaryWidthForAnchoredNode(
            secondaryContainerX: 100,
            currentSecondaryWidth: 220,
            anchoredNodeX: 330,
            anchoredNodeWidth: 20,
            preferredRightPadding: -12);

        Assert.Equal((ushort)250, resolvedWidth);
    }

    /// <summary>
    ///     Ensures container growth preserves the original padding when it is
    ///     already wider than the minimum requested padding.
    /// </summary>
    [Fact]
    public void ResolveExpandedContainerExtent_PreservesHistoricalPadding_WhenItAlreadyExceedsMinimum()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveExpandedContainerExtent(
            currentContainerExtent: 384,
            currentTextExtent: 368,
            measuredTextExtent: 392,
            minimumPadding: 8);

        Assert.Equal((ushort)408, resolvedExtent);
    }

    /// <summary>
    ///     Ensures dense tooltip backgrounds can enforce a minimum vertical or
    ///     horizontal cushion even when the original layout reported none.
    /// </summary>
    [Fact]
    public void ResolveExpandedContainerExtent_UsesMinimumPadding_WhenHistoricalPaddingIsTooSmall()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveExpandedContainerExtent(
            currentContainerExtent: 42,
            currentTextExtent: 42,
            measuredTextExtent: 74,
            minimumPadding: 8);

        Assert.Equal((ushort)82, resolvedExtent);
    }

    /// <summary>
    ///     Ensures tooltip-style native reflow can coordinate the primary
    ///     container with the secondary background when the background needs
    ///     extra horizontal padding beyond the primary container's historical
    ///     width.
    /// </summary>
    [Fact]
    public void ResolveSynchronizedContainerExtent_UsesLargestResolvedWidthAcrossTooltipContainers()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 171,
            secondaryContainerExtent: 171,
            currentTextExtent: 143,
            measuredTextExtent: 179,
            minimumSecondaryPadding: 24);

        Assert.Equal((ushort)203, resolvedExtent);
    }

    /// <summary>
    ///     Ensures tooltip-style native reflow can coordinate the primary
    ///     container with the secondary background when translated multiline
    ///     text needs extra vertical padding in the nine-grid.
    /// </summary>
    [Fact]
    public void ResolveSynchronizedContainerExtent_UsesLargestResolvedHeightAcrossTooltipContainers()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 42,
            secondaryContainerExtent: 42,
            currentTextExtent: 37,
            measuredTextExtent: 55,
            minimumSecondaryPadding: 8);

        Assert.Equal((ushort)63, resolvedExtent);
    }

    /// <summary>
    ///     Ensures detached-container synchronization keeps the historical
    ///     largest container extent by default so tooltip and toast surfaces do
    ///     not shrink their root containers unexpectedly.
    /// </summary>
    [Fact]
    public void ResolveSynchronizedContainerExtent_PreservesLargestDetachedBaseline_ByDefault()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 192,
            secondaryContainerExtent: 42,
            currentTextExtent: 37,
            measuredTextExtent: 38,
            minimumSecondaryPadding: 0);

        Assert.Equal((ushort)192, resolvedExtent);
    }

    /// <summary>
    ///     Ensures detached MiniTalk-style component roots can explicitly prefer
    ///     the compact bubble baseline when the detached primary container is
    ///     the stale oversize surface from a recycled slot.
    /// </summary>
    [Fact]
    public void ResolveSynchronizedContainerExtent_PrefersCompactDetachedBaseline_WhenRequestedAndPrimaryIsStale()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 192,
            secondaryContainerExtent: 42,
            currentTextExtent: 37,
            measuredTextExtent: 38,
            minimumSecondaryPadding: 0,
            preferCompactDetachedBaseline: true);

        Assert.Equal((ushort)43, resolvedExtent);
    }

    /// <summary>
    ///     Ensures detached MiniTalk-style component roots can also recover
    ///     when the visible nine-grid background is the stale oversize surface
    ///     from a recycled slot and the detached primary height is the compact
    ///     baseline that should win.
    /// </summary>
    [Fact]
    public void ResolveSynchronizedContainerExtent_PrefersCompactDetachedBaseline_WhenRequestedAndSecondaryIsStale()
    {
        var resolvedExtent = NativeTextNodeLayoutHelper.ResolveSynchronizedContainerExtent(
            primaryContainerExtent: 42,
            secondaryContainerExtent: 192,
            currentTextExtent: 37,
            measuredTextExtent: 38,
            minimumSecondaryPadding: 0,
            preferCompactDetachedBaseline: true);

        Assert.Equal((ushort)43, resolvedExtent);
    }

    /// <summary>
    ///     Ensures simple Tooltip width is rebuilt from measured text, its live
    ///     left inset, and the required right padding without a stale baseline.
    /// </summary>
    [Fact]
    public void ResolveExactDetachedContainerExtent_RebuildsTooltipWidth()
    {
        var resolved = NativeTextNodeLayoutHelper
            .ResolveExactDetachedContainerExtent(
                measuredTextExtent: 86,
                leadingInset: 8,
                minimumTrailingPadding: 8);

        Assert.Equal((ushort)102, resolved);
    }

    /// <summary>
    ///     Ensures simple Tooltip height combines the compact measured text
    ///     with the native one-line bottom padding.
    /// </summary>
    [Fact]
    public void ResolveExactDetachedContainerExtent_RebuildsTooltipHeight()
    {
        var resolved = NativeTextNodeLayoutHelper
            .ResolveExactDetachedContainerExtent(
                measuredTextExtent: 19,
                leadingInset: 0,
                minimumTrailingPadding: 5);

        Assert.Equal((ushort)24, resolved);
    }

    /// <summary>
    ///     Checks that alternating tooltip content is measured independently of
    ///     narrow, oversized, and invalid recycled widths.
    /// </summary>
    [Theory]
    [InlineData(238, 2, 254)]
    [InlineData(52, 238, 68)]
    [InlineData(238, 65503, 254)]
    [InlineData(65503, 52, 68)]
    public void TooltipWidth_UsesCurrentMeasurementAndAddsPaddingOnce(
        ushort measuredWidth,
        ushort recycledWidth,
        ushort expectedBackgroundWidth)
    {
        var textWidth = NativeTextNodeLayoutHelper.ResolveMeasuredWrapWidth(
            measuredWidth,
            recycledWidth);
        var backgroundWidth = NativeTextNodeLayoutHelper.ResolveExactDetachedContainerExtent(
            textWidth,
            leadingInset: 8,
            minimumTrailingPadding: 8);

        Assert.Equal(expectedBackgroundWidth, backgroundWidth);
    }

    /// <summary>Checks that two invalid native widths cannot create an oversized window.</summary>
    [Fact]
    public void ResolveMeasuredWrapWidth_RejectsBothInvalidWidths()
    {
        Assert.Equal(
            (ushort)0,
            NativeTextNodeLayoutHelper.ResolveMeasuredWrapWidth(65503, 65534));
    }

    /// <summary>
    ///     Checks that longer toast text wraps inside the existing banner
    ///     width and grows around the original center.
    /// </summary>
    [Theory]
    [InlineData(150, 220, 390)]
    [InlineData(320, 320, 340)]
    [InlineData(600, 500, 250)]
    public void WideToastWidth_FitsExistingBannerAndPreservesCenter(
        ushort measuredWidth,
        ushort expectedTextWidth,
        short expectedTextX)
    {
        const ushort OriginalTextWidth = 220;
        const ushort AvailableBannerWidth = 500;
        const short OriginalTextX = 390;

        var textWidth = NativeTextNodeLayoutHelper.ResolveBannerTextWidth(
            measuredWidth,
            OriginalTextWidth,
            AvailableBannerWidth);
        var textX = NativeTextNodeLayoutHelper.ResolveCenteredTextX(
            OriginalTextX,
            OriginalTextWidth,
            textWidth);

        Assert.Equal(expectedTextWidth, textWidth);
        Assert.Equal(expectedTextX, textX);
    }

    /// <summary>Checks that a reused oversized text box cannot exceed the active toast banner.</summary>
    [Fact]
    public void WideToastWidth_ClampsOversizedNativeTextSlot()
    {
        Assert.Equal((ushort)300, NativeTextNodeLayoutHelper.ResolveBannerTextWidth(210, 500, 300));
    }

    /// <summary>Checks that single-line controls grow by exactly the overflow measured by the game.</summary>
    /// <param name="drawWidth">The unwrapped width measured in the live font.</param>
    /// <param name="capacity">The width remaining after the control's padding.</param>
    /// <param name="expected">The amount by which to grow the control.</param>
    [Theory]
    [InlineData(250, 250, 0)]
    [InlineData(175, 250, 0)]
    [InlineData(325, 250, 75)]
    [InlineData(192, 146, 46)]
    [InlineData(65512, 146, 0)]
    public void NativeLabelWidth_GrowsByMeasuredOverflow(ushort drawWidth, int capacity, int expected)
    {
        Assert.Equal(expected, NativeTextWidthReflow.ResolveGrowth(drawWidth, capacity));
    }
}
