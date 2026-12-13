// <copyright file="NativeTextMutationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks the ownership records used by native quest text and main-menu hover labels.</summary>
public sealed class NativeTextMutationTests
{
    /// <summary>Repeated plugin writes retain the first game-owned value.</summary>
    [Fact]
    public void ReplacementOfOwnedTextRetainsOriginal()
    {
        var initial = default(NativeTextMutation).WithReplacement("Original quest", "Translated quest");
        var reapplied = initial.WithReplacement("Translated quest", "Updated translation");

        Assert.Equal("Original quest", reapplied.OriginalText);
        Assert.True(reapplied.Owns("Updated translation"));
        Assert.False(reapplied.Owns("Translated quest"));
        Assert.False(reapplied.Owns("Original quest"));
    }

    /// <summary>A game repaint releases the old value and starts a new original on the next write.</summary>
    [Fact]
    public void RepaintedSlotKeepsTheNewGameTextOnTheNextWrite()
    {
        var previous = default(NativeTextMutation).WithReplacement("Old label", "Translated label");
        Assert.False(previous.Owns("New game label"));

        var next = previous.WithReplacement("New game label", "Translated new label");

        Assert.Equal("New game label", next.OriginalText);
        Assert.True(next.Owns("Translated new label"));
        Assert.False(next.Owns("Translated label"));
    }
}
