// <copyright file="DialoguePresentationTimingTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.Tests.TestDoubles;
using Echoglossian.UIOverlays.TranslationOverlay;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies that timing samples stay within one active debugger session and request.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialoguePresentationTimingTests
{
    /// <summary>Rebuilding handlers can repeat their local IDs but must never merge log samples.</summary>
    [Theory]
    [InlineData("Talk")]
    [InlineData("_BattleTalk")]
    public void Record_RecreatedHandlerKeepsItsOwnLogKeyAcrossStages(string addon)
    {
        var previousDirectory = Echoglossian.ConfigDirectory;
        var previousLog = Echoglossian.PluginLog;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            Echoglossian.ConfigDirectory = directory.FullName;
            Echoglossian.PluginLog = new NoOpPluginLog();
            PluginRuntimeFileLog.ResetForTests();
            DialoguePresentationTiming.SetDebuggerOpen(true);
            using var overlay = new TranslationOverlay();
            for (var i = 0; i < 2; i++)
            {
                var request = new DialogueRequestState();
                request.Advance();
                var sample = Assert.IsType<DialoguePresentationTiming>(DialoguePresentationTiming.Capture(request.Id));
                sample.Record(addon, request.Id, "published");
                sample.TrackFirstDraw(overlay.TrackFirstDraw, addon, original: true);
                overlay.CompleteFirstDraw(Assert.IsType<Action>(overlay.PendingFirstDraw), wasDrawn: true);
                sample.Record(addon, request.Id, DialoguePresentationTiming.NativeApplied);
            }

            PluginRuntimeFileLog.FlushForTests();
            PluginRuntimeFileLog.Shutdown();
            var prefix = $"[DialogueTiming] addon={addon} request=";
            var lines = File.ReadAllLines(Path.Combine(directory.FullName, "Echoglossian.log"));
            Assert.Equal(6, lines.Length);
            Assert.All(lines, line => Assert.Contains(prefix, line));
            var keys = lines.Select(line => line.Split(prefix)[1].Split(' ')[0]).ToArray();
            Assert.NotEqual(keys[0], keys[3]);
            foreach (var start in new[] { 0, 3 })
            {
                var key = prefix + keys[start];
                Assert.Contains(key + " stage=published ", lines[start]);
                Assert.Contains(key + " stage=overlay-original-drawn ", lines[start + 1]);
                Assert.Contains(key + " stage=native-applied ", lines[start + 2]);
            }
        }
        finally
        {
            DialoguePresentationTiming.SetDebuggerOpen(false);
            PluginRuntimeFileLog.ResetForTests();
            Echoglossian.ConfigDirectory = previousDirectory;
            Echoglossian.PluginLog = previousLog;
            directory.Delete(recursive: true);
        }
    }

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
