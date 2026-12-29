// <copyright file="UnendingCodexHandlerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Generic;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks whole-entry selection independently of native layout.</summary>
public sealed class UnendingCodexHandlerTests
{
    /// <summary>Rejects partial redraws and reuses the same identity when reopening a page.</summary>
    [Fact]
    public void SelectEntry_RequiresCurrentPairAcrossSwitchAndReopen()
    {
        var entries = new Dictionary<string, string> { ["A\nA"] = "First", ["B"] = "Second" };
        var nodes = new Dictionary<string, string> { ["1:0"] = "First", ["2:0"] = "A\r\nA" };
        var first = UnendingCodexHandler.SelectEntry(entries, nodes);
        Assert.Equal(("1:0", "2:0"), first);
        nodes["1:0"] = "Second";
        Assert.Equal(default, UnendingCodexHandler.SelectEntry(entries, nodes));
        nodes["2:0"] = "B";
        Assert.Equal(("1:0", "2:0"), UnendingCodexHandler.SelectEntry(entries, nodes));
        nodes.Clear();
        Assert.Equal(default, UnendingCodexHandler.SelectEntry(entries, nodes));
        nodes["2:0"] = "A\nA";
        nodes["1:0"] = "First";
        Assert.Equal(first, UnendingCodexHandler.SelectEntry(entries, nodes));
    }

    /// <summary>Never admits an ambiguous list label, duplicate body, or unmatched entry.</summary>
    [Theory]
    [InlineData("First")]
    [InlineData("A")]
    [InlineData("B")]
    public void SelectEntry_RejectsAmbiguousNodes(string duplicate)
    {
        var entries = new Dictionary<string, string> { ["A"] = "First", ["B"] = "Second" };
        var nodes = new Dictionary<string, string> { ["1:0"] = "First", ["2:0"] = "A", ["3:0"] = duplicate };
        Assert.Equal(default, UnendingCodexHandler.SelectEntry(entries, nodes));
    }
}
