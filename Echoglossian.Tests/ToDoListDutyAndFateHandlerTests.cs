// <copyright file="ToDoListDutyAndFateHandlerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Runtime.InteropServices;

using Echoglossian.NativeUI.AddonHandlers.Quest;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Checks the native text inputs selected for the _ToDoList sections.</summary>
public sealed class ToDoListDutyAndFateHandlerTests
{
    /// <summary>Checks the quest collector's row boundary using the live probe's component IDs.</summary>
    /// <param name="nodeId">The outer component ID.</param>
    /// <param name="expected">Whether the component belongs to a Duty or FATE.</param>
    [Theory]
    [InlineData(12u, true)]
    [InlineData(21001u, false)]
    [InlineData(21010u, false)]
    [InlineData(22001u, true)]
    [InlineData(22010u, true)]
    [InlineData(63101u, true)]
    [InlineData(73001u, true)]
    [InlineData(20901u, false)]
    [InlineData(70001u, false)]
    [InlineData(4u, false)]
    public void QuestCollector_ExcludesDutyAndFateComponents(uint nodeId, bool expected)
    {
        Assert.Equal(expected, ToDoListHandler.IsDutyOrFateRow(nodeId));
    }

    /// <summary>Checks that only Duty text changes require a full redraw.</summary>
    /// <param name="index">The native string-array index.</param>
    /// <param name="expected">Whether the slot belongs to the active Duty text.</param>
    [Theory]
    [InlineData(159, true)]
    [InlineData(165, true)]
    [InlineData(166, false)]
    [InlineData(175, false)]
    [InlineData(185, false)]
    [InlineData(186, false)]
    [InlineData(190, false)]
    [InlineData(210, true)]
    public void IsDutyTextSlot_ExcludesFateAndTimerSlots(int index, bool expected)
    {
        Assert.Equal(expected, ToDoListDutyAndFateHandler.IsDutyTextSlot(index, 1));
    }

    /// <summary>Checks that the plugin releases its redraw flag after one update.</summary>
    [Fact]
    public void DutyRedraw_ReleasesThePluginRequest()
    {
        var flag = 0;
        Assert.True(ToDoListDutyAndFateHandler.TryBeginFullRedraw(ref flag));
        Assert.Equal(1, flag);

        ToDoListDutyAndFateHandler.EndFullRedraw(ref flag);
        Assert.Equal(0, flag);
    }

    /// <summary>Checks that native redraw requests and changes survive the plugin callback.</summary>
    [Fact]
    public void DutyRedraw_PreservesNativeRequests()
    {
        var pending = 1;
        Assert.False(ToDoListDutyAndFateHandler.TryBeginFullRedraw(ref pending));
        Assert.Equal(1, pending);

        var owned = 0;
        Assert.True(ToDoListDutyAndFateHandler.TryBeginFullRedraw(ref owned));
        owned = 2;
        ToDoListDutyAndFateHandler.EndFullRedraw(ref owned);
        Assert.Equal(2, owned);
    }

    /// <summary>Checks that cleanup redraws through the native method with a scoped full-redraw flag.</summary>
    /// <param name="useOriginalTable">Whether Dalamud has supplied the original table.</param>
    /// <param name="initialFlag">The game's own redraw flag at entry.</param>
    /// <param name="expectedUpdateFlag">The flag the native redraw should see.</param>
    [Theory]
    [InlineData(true, 0, 1)]
    [InlineData(true, 2, 2)]
    [InlineData(false, 0, 1)]
    public unsafe void RedrawRestoredText_UsesNativeUpdateAndPreservesFlag(
        bool useOriginalTable,
        int initialFlag,
        byte expectedUpdateFlag)
    {
        var sections = new ToDoListNumberArray { ForceFullRedraw = initialFlag };
        var numbers = new NumberArrayData { IntArray = (int*)&sections };
        var strings = default(StringArrayData);
        var numberArray = &numbers;
        var stringArray = &strings;
        var originalTable = new AtkUnitBase.AtkUnitBaseVirtualTable { OnRequestedUpdate = &RecordNativeRedraw };
        var hookedTable = default(AtkUnitBase.AtkUnitBaseVirtualTable);
        var addon = new AtkUnitBase { VirtualTable = useOriginalTable ? &hookedTable : &originalTable };

        ToDoListDutyAndFateHandler.RedrawRestoredText(
            &addon,
            useOriginalTable ? &originalTable : null,
            &numberArray,
            &stringArray,
            &sections);

        Assert.Equal(expectedUpdateFlag, strings.UpdateState);
        Assert.Equal(initialFlag, sections.ForceFullRedraw);
    }

    /// <summary>Checks active, inactive, and out-of-range objective slots.</summary>
    /// <param name="index">The native string-array index.</param>
    /// <param name="hasDuty">Whether the duty section is active.</param>
    /// <param name="dutyCount">The number of duty objectives.</param>
    /// <param name="hasFate">Whether the FATE section is active.</param>
    /// <param name="fateCount">The number of FATE objectives.</param>
    /// <param name="expected">Whether the slot is selected.</param>
    [Theory]
    [InlineData(159, true, 1, false, 0, true)]
    [InlineData(165, true, 1, false, 0, true)]
    [InlineData(166, true, 1, false, 0, false)]
    [InlineData(165, false, 1, true, 1, false)]
    [InlineData(186, true, 1, false, 1, false)]
    [InlineData(186, false, 0, true, 0, true)]
    [InlineData(190, false, 0, true, 1, true)]
    [InlineData(191, false, 0, true, 1, false)]
    [InlineData(162, true, 10, true, 10, false)]
    [InlineData(175, true, 99, true, 10, false)]
    [InlineData(188, true, 10, true, 10, false)]
    [InlineData(200, true, 10, true, 99, false)]
    [InlineData(9, true, 10, true, 10, false)]
    [InlineData(165, true, -1, false, 0, false)]
    public void IsActiveTextSlot_SelectsOnlyCurrentDutyAndFateText(
        int index,
        bool hasDuty,
        int dutyCount,
        bool hasFate,
        int fateCount,
        bool expected)
    {
        Assert.Equal(
            expected,
            ToDoListDutyAndFateHandler.IsActiveTextSlot(index, hasDuty, dutyCount, hasFate, fateCount));
    }

    /// <summary>Checks that a native line-break macro is preserved by declining plain-text replacement.</summary>
    [Fact]
    public void IsPlainText_RejectsNativeControlPayload()
    {
        var formattedObjective = new ReadOnlySeStringSpan([0x41, 0x02, 0x10, 0x01, 0x03, 0x42]);

        Assert.True(ToDoListDutyAndFateHandler.IsPlainText(new ReadOnlySeStringSpan("Arrive at the Wound"u8)));
        Assert.False(ToDoListDutyAndFateHandler.IsPlainText(formattedObjective));
    }

    /// <summary>Records the redraw flag visible to the simulated game update.</summary>
    /// <param name="addon">The tracker fixture.</param>
    /// <param name="numbers">The fixture's number array.</param>
    /// <param name="strings">The fixture's string array used to return the observed flag.</param>
    [UnmanagedCallersOnly]
    private static unsafe void RecordNativeRedraw(AtkUnitBase* addon, NumberArrayData** numbers, StringArrayData** strings)
    {
        (*strings)->UpdateState = (byte)((ToDoListNumberArray*)(*numbers)->IntArray)->ForceFullRedraw;
    }
}
