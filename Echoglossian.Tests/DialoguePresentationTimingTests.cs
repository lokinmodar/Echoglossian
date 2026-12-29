// <copyright file="DialoguePresentationTimingTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.UIOverlays.TranslationOverlay;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies that timing samples stay within one active debugger session and request.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialoguePresentationTimingTests
{
    /// <summary>Skipped draws retain the current observation and late frames cannot consume its successor.</summary>
    [Fact]
    public void CompleteFirstDraw_OnlyConsumesMatchingSuccessfulFrameOnce()
    {
        using var overlay = new TranslationOverlay();
        var first = 0;
        var second = 0;
        overlay.TrackFirstDraw(() => first++);
        var stale = Assert.IsType<Action>(overlay.PendingFirstDraw);
        overlay.TrackFirstDraw(() => second++);
        var current = Assert.IsType<Action>(overlay.PendingFirstDraw);

        overlay.CompleteFirstDraw(stale, wasDrawn: true);
        overlay.CompleteFirstDraw(current, wasDrawn: false);
        Assert.Same(current, overlay.PendingFirstDraw);
        Assert.Equal(0, first);
        Assert.Equal(0, second);

        overlay.CompleteFirstDraw(current, wasDrawn: true);
        overlay.CompleteFirstDraw(current, wasDrawn: true);
        Assert.Equal(1, second);
        Assert.Null(overlay.PendingFirstDraw);
        overlay.TrackFirstDraw(stale);
        overlay.TrackFirstDraw(null);
        overlay.CompleteFirstDraw(stale, wasDrawn: true);
        Assert.Equal(0, first);
    }

    /// <summary>Closing and reopening the debugger cannot rearm a marker for an old dialogue.</summary>
    [Fact]
    public void TrackFirstDraw_RejectsClosedAndPreviousDebuggerSessions()
    {
        using var overlay = new TranslationOverlay();
        DialoguePresentationTiming.SetDebuggerOpen(true);
        try
        {
            var sample = Assert.IsType<DialoguePresentationTiming>(DialoguePresentationTiming.Capture(4));
            sample.TrackFirstDraw(overlay.TrackFirstDraw, "Talk", original: true);
            Assert.NotNull(overlay.PendingFirstDraw);
            overlay.TrackFirstDraw(null);
            DialoguePresentationTiming.SetDebuggerOpen(false);
            sample.TrackFirstDraw(overlay.TrackFirstDraw, "Talk", original: true);
            Assert.Null(overlay.PendingFirstDraw);
            DialoguePresentationTiming.SetDebuggerOpen(true);
            sample.TrackFirstDraw(overlay.TrackFirstDraw, "Talk", original: false);
            Assert.Null(overlay.PendingFirstDraw);
        }
        finally
        {
            DialoguePresentationTiming.SetDebuggerOpen(false);
        }
    }

    /// <summary>Late callbacks and repeated native applies cannot contribute timing samples.</summary>
    [Fact]
    public void Capture_OnlyReportsCurrentRequestsAndFirstNativeApply()
    {
        DialoguePresentationTiming.SetDebuggerOpen(false);
        Assert.Null(DialoguePresentationTiming.Capture(7));
        DialoguePresentationTiming.SetDebuggerOpen(true);
        try
        {
            var sample = Assert.IsType<DialoguePresentationTiming>(DialoguePresentationTiming.Capture(7));
            Assert.Null(sample.GetElapsedMilliseconds(8, "native-applied"));
            var lookup = sample.GetElapsedMilliseconds(7, "lookup-start");
            var queued = sample.GetElapsedMilliseconds(7, "publish-queued");
            var published = sample.GetElapsedMilliseconds(7, "published");
            Assert.True(lookup >= 0);
            Assert.True(queued >= lookup);
            Assert.True(published >= queued);
            Assert.True(sample.GetElapsedMilliseconds(7, "native-applied") >= 0);
            Assert.Null(sample.GetElapsedMilliseconds(7, "native-applied"));
            DialoguePresentationTiming.SetDebuggerOpen(false);
            DialoguePresentationTiming.SetDebuggerOpen(true);
            Assert.Null(sample.GetElapsedMilliseconds(7, "published"));
        }
        finally
        {
            DialoguePresentationTiming.SetDebuggerOpen(false);
        }
    }
}
