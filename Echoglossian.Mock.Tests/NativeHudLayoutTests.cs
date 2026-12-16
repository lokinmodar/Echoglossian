// <copyright file="NativeHudLayoutTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Runtime.InteropServices;

using Echoglossian.NativeUI.AddonHandlers.Quest;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays probed HUD components with the renderer calls replaced by deterministic native stubs.</summary>
public sealed unsafe partial class NativeHudLayoutTests : IDisposable
{
    private readonly nint getNode = AtkComponentBase.Addresses.GetNodeById.Value;
    private readonly nint getType = AtkResNode.Addresses.GetNodeType.Value;
    private readonly nint getGrid = AtkResNode.Addresses.GetAsAtkNineGridNode.Value;
    private readonly nint getCollision = AtkResNode.Addresses.GetAsAtkCollisionNode.Value;
    private readonly nint getX = AtkResNode.Addresses.GetXShort.Value;
    private readonly nint setX = AtkResNode.Addresses.SetXFloat.Value;
    private readonly nint setWidth = AtkResNode.Addresses.SetWidth.Value;
    private readonly nint measure = AtkTextNode.Addresses.GetTextDrawSize.Value;

    private static ushort measuredWidth;
    private static int measurements;
    private static int writes;
    private static int componentReads;
    private static TextFlags measurementFlags;

    /// <summary>Installs the stubs for one case in the serial Mock test assembly.</summary>
    public NativeHudLayoutTests()
    {
        measurements = 0;
        writes = 0;
        componentReads = 0;
        AtkComponentBase.Addresses.GetNodeById.Value =
            (nint)(delegate* unmanaged<AtkComponentBase*, uint, AtkResNode*>)&FindNode;
        AtkResNode.Addresses.GetNodeType.Value = (nint)(delegate* unmanaged<AtkResNode*, NodeType>)&ReadType;
        AtkResNode.Addresses.GetAsAtkNineGridNode.Value = (nint)(delegate* unmanaged<AtkResNode*, AtkNineGridNode*>)&ReadGrid;
        AtkResNode.Addresses.GetAsAtkCollisionNode.Value = (nint)(delegate* unmanaged<AtkResNode*, AtkCollisionNode*>)&ReadCollision;
        AtkResNode.Addresses.GetXShort.Value = (nint)(delegate* unmanaged<AtkResNode*, short>)&ReadX;
        AtkResNode.Addresses.SetXFloat.Value = (nint)(delegate* unmanaged<AtkResNode*, float, void>)&WriteX;
        AtkResNode.Addresses.SetWidth.Value = (nint)(delegate* unmanaged<AtkResNode*, ushort, void>)&WriteWidth;
        AtkTextNode.Addresses.GetTextDrawSize.Value =
            (nint)(delegate* unmanaged<AtkTextNode*, ushort*, ushort*, byte*, int, int, byte, void>)&MeasureText;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        AtkComponentBase.Addresses.GetNodeById.Value = this.getNode;
        AtkResNode.Addresses.GetNodeType.Value = this.getType;
        AtkResNode.Addresses.GetAsAtkNineGridNode.Value = this.getGrid;
        AtkResNode.Addresses.GetAsAtkCollisionNode.Value = this.getCollision;
        AtkResNode.Addresses.GetXShort.Value = this.getX;
        AtkResNode.Addresses.SetXFloat.Value = this.setX;
        AtkResNode.Addresses.SetWidth.Value = this.setWidth;
        AtkTextNode.Addresses.GetTextDrawSize.Value = this.measure;
    }

    /// <summary>Replays row 12 at 150 percent HUD scale, including the checkbox animation and hit area.</summary>
    [Fact]
    public void LevelSync_ExpandsTheWholeRowLeftAndRestoresIt()
    {
        var row = new AtkComponentNode { X = 198, Y = 53, Width = 202 };
        var checkbox = new AtkComponentNode { X = 12, Width = 190, ParentNode = (AtkResNode*)&row };
        var label = new AtkTextNode { NodeId = 5, Type = NodeType.Text, X = 22, Width = 146 };
        var normal = new AtkNineGridNode { NodeId = 2, Type = NodeType.NineGrid, Width = 190 };
        var activeGroup = new AtkResNode { NodeId = 3, Type = NodeType.Res, Width = 190 };
        var active = new AtkNineGridNode { NodeId = 4, Type = NodeType.NineGrid, Width = 190 };
        var highlight = new AtkNineGridNode { NodeId = 6, Type = NodeType.NineGrid, Width = 190 };
        var hit = new AtkCollisionNode { NodeId = 7, Type = NodeType.Collision, X = 8, Width = 174 };
        var nodes = stackalloc AtkResNode*[]
        {
            (AtkResNode*)&hit, (AtkResNode*)&highlight, (AtkResNode*)&label,
            &activeGroup, (AtkResNode*)&active, (AtkResNode*)&normal,
        };
        var button = new AtkComponentCheckBox { OwnerNode = &checkbox, ButtonTextNode = &label };
        button.UldManager.RootNode = (AtkResNode*)&hit;
        button.UldManager.NodeList = nodes;
        button.UldManager.NodeListCount = 6;
        measuredWidth = 246;

        Assert.True(ToDoListDutyAndFateHandler.TryFitLevelSyncButton(
            &row, &button, "Sincronização de Nível", out var layout));

        Assert.NotNull(layout);
        Assert.Equal(98f, row.X);
        Assert.Equal(53f, row.Y);
        Assert.Equal(400f, row.X + row.Width);
        Assert.Equal(12f, checkbox.X);
        // Simulate timeline 59 assigning the checkbox's native position again.
        checkbox.X = 12;
        Assert.Equal(3837f, 3237 + 1.5f * (row.X + checkbox.X + checkbox.Width));
        Assert.Equal(246, label.Width);
        Assert.Equal(290, normal.Width);
        Assert.Equal(290, activeGroup.Width);
        Assert.Equal(290, active.Width);
        Assert.Equal(290, highlight.Width);
        Assert.Equal(274, hit.Width);
        Assert.True(layout.IsApplied());
        Assert.Equal(1, measurements);
        Assert.Equal(9, writes);

        layout.Restore();
        Assert.Equal(198f, row.X);
        Assert.Equal(202, row.Width);
        Assert.Equal(190, checkbox.Width);
        Assert.Equal(146, label.Width);
        Assert.Equal(190, normal.Width);
        Assert.Equal(190, activeGroup.Width);
        Assert.Equal(190, active.Width);
        Assert.Equal(190, highlight.Width);
        Assert.Equal(174, hit.Width);
    }

    /// <summary>Looks up a fixture node by its component-local ID.</summary>
    [UnmanagedCallersOnly]
    private static AtkResNode* FindNode(AtkComponentBase* component, uint id)
    {
        componentReads++;
        for (var i = 0; i < component->UldManager.NodeListCount; i++)
        {
            var node = component->UldManager.NodeList[i];
            if (node->NodeId == id)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>Reads the native node type from the fixture.</summary>
    [UnmanagedCallersOnly]
    private static NodeType ReadType(AtkResNode* node) => node->Type;

    /// <summary>Returns only nine-grid nodes.</summary>
    [UnmanagedCallersOnly]
    private static AtkNineGridNode* ReadGrid(AtkResNode* node) =>
        node->Type == NodeType.NineGrid ? (AtkNineGridNode*)node : null;

    /// <summary>Returns only collision nodes.</summary>
    [UnmanagedCallersOnly]
    private static AtkCollisionNode* ReadCollision(AtkResNode* node) =>
        node->Type == NodeType.Collision ? (AtkCollisionNode*)node : null;

    /// <summary>Returns local horizontal padding.</summary>
    [UnmanagedCallersOnly]
    private static short ReadX(AtkResNode* node) => (short)node->X;

    /// <summary>Records horizontal positioning.</summary>
    [UnmanagedCallersOnly]
    private static void WriteX(AtkResNode* node, float x)
    {
        writes++;
        node->X = x;
    }

    /// <summary>Records width writes.</summary>
    [UnmanagedCallersOnly]
    private static void WriteWidth(AtkResNode* node, ushort width)
    {
        writes++;
        node->Width = width;
    }

    /// <summary>Returns the test case's unscaled text extent.</summary>
    [UnmanagedCallersOnly]
    private static void MeasureText(AtkTextNode* node, ushort* width, ushort* height, byte* text, int start, int end, byte scale)
    {
        measurements++;
        measurementFlags = node->TextFlags;
        *width = measuredWidth;
        *height = 20;
    }
}
