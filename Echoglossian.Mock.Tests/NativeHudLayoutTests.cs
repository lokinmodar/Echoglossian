// <copyright file="NativeHudLayoutTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Runtime.InteropServices;

using Dalamud.Game.Addon.Lifecycle;

using Echoglossian.Mock.Scenarios;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Quest;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>Replays probed HUD components with the renderer calls replaced by deterministic native stubs.</summary>
public sealed unsafe partial class NativeHudLayoutTests : IDisposable
{
    private readonly nint getComponent = AtkUnitBase.Addresses.GetComponentByNodeId.Value;
    private readonly nint getCheckbox = AtkResNode.Addresses.GetAsAtkComponentCheckBox.Value;
    private readonly nint getVisible = AtkResNode.Addresses.IsVisible.Value;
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
        AtkUnitBase.Addresses.GetComponentByNodeId.Value = this.getComponent;
        AtkResNode.Addresses.GetAsAtkComponentCheckBox.Value = this.getCheckbox;
        AtkResNode.Addresses.IsVisible.Value = this.getVisible;
        AtkComponentBase.Addresses.GetNodeById.Value = this.getNode;
        AtkResNode.Addresses.GetNodeType.Value = this.getType;
        AtkResNode.Addresses.GetAsAtkNineGridNode.Value = this.getGrid;
        AtkResNode.Addresses.GetAsAtkCollisionNode.Value = this.getCollision;
        AtkResNode.Addresses.GetXShort.Value = this.getX;
        AtkResNode.Addresses.SetXFloat.Value = this.setX;
        AtkResNode.Addresses.SetWidth.Value = this.setWidth;
        AtkTextNode.Addresses.GetTextDrawSize.Value = this.measure;
    }

    /// <summary>Replays the right-aligned FATE row with both fresh and previously widened controls.</summary>
    /// <param name="inherited">Whether the grids remain expanded inside a reset checkbox, as in the live probe.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LevelSync_KeepsTheButtonInsideTheTrackerAfterRedraw(bool inherited)
    {
        AtkUnitBase.Addresses.GetComponentByNodeId.Value =
            (nint)(delegate* unmanaged<AtkUnitBase*, uint, AtkComponentBase*>)&ReadButton;
        AtkResNode.Addresses.GetAsAtkComponentCheckBox.Value =
            (nint)(delegate* unmanaged<AtkResNode*, AtkComponentCheckBox*>)&ReadCheckbox;
        AtkResNode.Addresses.IsVisible.Value = (nint)(delegate* unmanaged<AtkResNode*, byte>)&ReadVisible;

        const string text = "Sincronização de Nível";
        var original = DbFirstGameWindowPayload.Empty;
        var translated = DbFirstGameWindowPayload.Empty;
        original.StringArrayValues[189] = "Level Sync";
        translated.StringArrayValues[189] = text;
        var state = new DbFirstGameWindowRuntimeState("en", "FATE", original, translated);
        var handler = new ToDoListDutyAndFateHandler(new Config(), null!, null!, static () => false);
        var lifecycle = new ScenarioAddonLifecycle();
        lifecycle.RegisterListener(
            AddonEvent.PostRequestedUpdate, "_ToDoList", handler.GetEventHandlers()[AddonEvent.PostRequestedUpdate]);
        var addon = new AddonToDoList { IsVisible = true, RightAligned = true };
        addon.ListPanel.Width = 400;
        var row = new AtkComponentNode { NodeId = 12, X = 198, Y = 53, Width = 202, NodeFlags = NodeFlags.Visible };
        var rootNodes = stackalloc AtkResNode*[] { (AtkResNode*)&row };
        addon.UldManager.NodeList = rootNodes;
        addon.UldManager.NodeListCount = 1;
        var checkbox = new AtkComponentNode
        {
            NodeId = 4, X = 12, Width = 190, ParentNode = (AtkResNode*)&row, NodeFlags = NodeFlags.Visible,
        };
        var rowNodes = stackalloc AtkResNode*[] { (AtkResNode*)&checkbox };
        var component = new AtkComponentBase { OwnerNode = &row };
        component.UldManager.NodeList = rowNodes;
        component.UldManager.NodeListCount = 1;
        row.Component = &component;
        var label = new AtkTextNode { NodeId = 5, Type = NodeType.Text, X = 22, Width = 146, NodeFlags = NodeFlags.Visible };
        byte* buffer = stackalloc byte[128];
        label.NodeText.StringPtr = buffer;
        label.NodeText.BufSize = 128;
        SetVisibleTitle(&label, "Level Sync");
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
        checkbox.Component = (AtkComponentBase*)&button;
        button.UldManager.RootNode = (AtkResNode*)&hit;
        button.UldManager.NodeList = nodes;
        button.UldManager.NodeListCount = 6;
        measuredWidth = 251;

        if (inherited)
        {
            // The probe recorded a 202-wide row and 190-wide checkbox even with 295-wide grids.
            normal.Width = activeGroup.Width = active.Width = highlight.Width = 295;
            label.Width = 251;
            hit.Width = 279;
            measuredWidth = 246;
        }

        handler.RefreshLevelSyncLayout(&addon, null, 0);
        Assert.Equal(0, componentReads);
        handler.RefreshLevelSyncLayout(&addon, state, 0);
        Assert.Equal(0, measurements);
        Assert.Equal(0, writes);
        SetVisibleTitle(&label, text);
        handler.RefreshLevelSyncLayout(&addon, state, 250);
        Assert.Equal(93f, row.X);
        Assert.Equal(53f, row.Y);
        Assert.Equal(inherited ? 202 : 307, row.Width);
        Assert.Equal(inherited ? 190 : 295, checkbox.Width);
        Assert.Equal(12f, checkbox.X);
        Assert.Equal(3837f, 3237 + 1.5f * (row.X + checkbox.X + normal.Width));
        Assert.Equal(392f, row.X + checkbox.X + hit.X + hit.Width);
        Assert.Equal(251, label.Width);
        Assert.Equal(295, normal.Width);
        Assert.Equal(295, activeGroup.Width);
        Assert.Equal(295, active.Width);
        Assert.Equal(295, highlight.Width);
        Assert.Equal(279, hit.Width);
        var initialWrites = inherited ? 1 : 9;
        Assert.Equal(1, measurements);
        Assert.Equal(initialWrites, writes);

        componentReads = 0;
        for (var i = 1; i <= 1000; i++)
        {
            lifecycle.Raise(AddonEvent.PostRequestedUpdate, "_ToDoList");
            lifecycle.Raise(AddonEvent.PostRequestedUpdate, "_ToDoList");
            handler.RefreshLevelSyncLayout(&addon, state, 250 + (i * 10));
        }

        Assert.Equal(40 * 6, componentReads);
        Assert.Equal(1, measurements);
        Assert.Equal(initialWrites, writes);

        // A later tracker refresh can reset just the row's origin, keeping every expanded width.
        row.X = 198;
        Assert.Equal(1, lifecycle.Raise(AddonEvent.PostRequestedUpdate, "_ToDoList"));
        handler.RefreshLevelSyncLayout(&addon, state, 10251);
        Assert.Equal(3837f, 3237 + 1.5f * (row.X + checkbox.X + highlight.Width));
        Assert.Equal(1, measurements);
        Assert.Equal(initialWrites + 1, writes);

        handler.RefreshLevelSyncLayout(&addon, null, 10252);
        Assert.Equal(198f, row.X);
        Assert.Equal(202, row.Width);
        Assert.Equal(190, checkbox.Width);
        Assert.Equal(inherited ? 251 : 146, label.Width);
        var originalGridWidth = inherited ? 295 : 190;
        Assert.Equal(originalGridWidth, normal.Width);
        Assert.Equal(originalGridWidth, activeGroup.Width);
        Assert.Equal(originalGridWidth, active.Width);
        Assert.Equal(originalGridWidth, highlight.Width);
        Assert.Equal(inherited ? 279 : 174, hit.Width);
        Assert.Equal((2 * initialWrites) + 1, writes);

        // Changing the HUD alignment must release our offset without undoing a position supplied by the game.
        handler.RefreshLevelSyncLayout(&addon, state, 11000);
        Assert.Equal(93f, row.X);
        addon.RightAligned = false;
        row.X = 0;
        handler.RefreshLevelSyncLayout(&addon, state, 11250);
        Assert.Equal(0f, row.X);
        handler.RefreshLevelSyncLayout(&addon, null, 11251);
        Assert.Equal(0f, row.X);

        // An addon replacement must never be used to release the old component's nodes.
        addon.RightAligned = true;
        row.X = 198;
        handler.RefreshLevelSyncLayout(&addon, state, 12000);
        Assert.Equal(93f, row.X);
        var other = new AddonToDoList();
        var beforeReplacement = writes;
        handler.RefreshLevelSyncLayout(&other, null, 12001);
        Assert.Equal(beforeReplacement, writes);
        Assert.Equal(93f, row.X);
    }

    /// <summary>Returns the checkbox owned by this fixture's component node.</summary>
    [UnmanagedCallersOnly]
    private static AtkComponentCheckBox* ReadCheckbox(AtkResNode* node) =>
        (AtkComponentCheckBox*)((AtkComponentNode*)node)->Component;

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
