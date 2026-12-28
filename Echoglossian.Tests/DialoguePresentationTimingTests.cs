// <copyright file="DialoguePresentationTimingTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Talk;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies that timing samples stay within one active debugger session and request.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class DialoguePresentationTimingTests
{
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
            Assert.Null(sample.GetElapsedMilliseconds(8, firstNativeApply: true));
            Assert.True(sample.GetElapsedMilliseconds(7, firstNativeApply: false) >= 0);
            Assert.True(sample.GetElapsedMilliseconds(7, firstNativeApply: true) >= 0);
            Assert.Null(sample.GetElapsedMilliseconds(7, firstNativeApply: true));
            DialoguePresentationTiming.SetDebuggerOpen(false);
            DialoguePresentationTiming.SetDebuggerOpen(true);
            Assert.Null(sample.GetElapsedMilliseconds(7, firstNativeApply: false));
        }
        finally
        {
            DialoguePresentationTiming.SetDebuggerOpen(false);
        }
    }
}
