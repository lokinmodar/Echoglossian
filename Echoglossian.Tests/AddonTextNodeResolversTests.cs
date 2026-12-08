// <copyright file="AddonTextNodeResolversTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Toasts;
using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers traversal guards used by shared native addon text-node resolvers.
/// </summary>
public class AddonTextNodeResolversTests
{
    /// <summary>Ensures cleanup can locate an owned text node after it is hidden.</summary>
    [Fact]
    public unsafe void ResolveReadableTextNodes_FindsHiddenTextDuringCleanup()
    {
        AtkUnitBase addon = default;
        AtkTextNode textNode = default;
        textNode.AtkResNode.Type = NodeType.Text;

        var content = "Quest title\0"u8;
        fixed (byte* text = content)
        {
            textNode.NodeText.StringPtr = text;
            textNode.NodeText.BufUsed = content.Length;
            var nodes = stackalloc AtkResNode*[1];
            nodes[0] = (AtkResNode*)&textNode;
            addon.UldManager.NodeList = nodes;
            addon.UldManager.NodeListCount = 1;

            Assert.Equal((NodeFlags)0, textNode.AtkResNode.NodeFlags);
            Assert.Equal((nint)nodes[0], Assert.Single(
                AddonTextNodeResolvers.ResolveReadableTextNodes(&addon, includeHidden: true)));
        }
    }

    /// <summary>
    ///     Ensures one resolver walk does not recurse through the same native
    ///     node address more than once when it is reachable from both a node
    ///     list and a sibling chain.
    /// </summary>
    [Fact]
    public void TryVisitNodeAddress_RejectsRepeatedStructuralNodes()
    {
        var visitedNodes = new HashSet<nint>();

        Assert.True(AddonTextNodeResolvers.TryVisitNodeAddress(
            visitedNodes,
            (nint)0x100));
        Assert.False(AddonTextNodeResolvers.TryVisitNodeAddress(
            visitedNodes,
            (nint)0x100));
        Assert.True(AddonTextNodeResolvers.TryVisitNodeAddress(
            visitedNodes,
            (nint)0x200));
    }

    /// <summary>
    ///     Ensures one resolver walk stops before unbounded native node traversal
    ///     can overflow the process stack.
    /// </summary>
    [Fact]
    public void TryVisitNodeAddress_RejectsWhenTraversalLimitReached()
    {
        var visitedNodes = new HashSet<nint>
        {
            (nint)0x100,
            (nint)0x200,
        };

        Assert.False(AddonTextNodeResolvers.TryVisitNodeAddress(
            visitedNodes,
            (nint)0x300,
            maxVisitedNodes: 2));
    }
}
