// <copyright file="ToDoListDutyAndFateHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.AddonHandlers.Toasts;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using Lumina.Text.ReadOnly;

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>
///     Translates the text inputs of the native _ToDoList duty and FATE sections.
/// </summary>
internal sealed unsafe class ToDoListDutyAndFateHandler : DbFirstGameWindowAddonHandler
{
    // The slot numbers follow the ToDoListStringArray layout in FFXIVClientStructs.
    private const int ActiveDutyTitle = 159;
    private const int DutyTextByTimer = 161;
    private const int DutyItemLabel = 163;
    private const int DutyItemTooltip = 164;
    private const int FirstDutyObjective = 165;
    private const int FateTitle = 185;
    private const int FateDetail = 186;
    private const int LevelSyncButtonText = 189;
    private const int FirstFateObjective = 190;
    private const int DutyTitleText = 210;
    private const int ReadyingDutyText = 211;
    private const int ObjectiveSlotCount = 10;
    private const byte ForceSubscribedAddonUpdate = 2;
    private const int FullRedrawRequested = 1;
    private const uint LevelSyncRowNodeId = 12;
    private const uint LevelSyncCheckboxNodeId = 4;
    private const int LevelSyncCheckIntervalMs = 250;

    private static readonly Regex ObjectiveCounterSuffix =
        new(@":\s*[0-9]+(?:\s*/\s*[0-9]+|%)?\s*$", RegexOptions.CultureInvariant);

    private bool hasDuty;
    private bool hasFate;
    private int dutyObjectiveCount;
    private int fateObjectiveCount;
    private bool dutyRedrawPending;
    private nint restoredTextRedrawAddon;
    private nint redrawFlagOwner;
    private nint levelSyncAddon;
    private bool checkLevelSyncAfterUpdate;
    private long nextLevelSyncCheck;
    private DbFirstGameWindowRuntimeState? levelSyncState;
    private (string Text, byte[] Bytes)? levelSyncLabel;
    private (string Text, byte Font, byte Size, byte Spacing, TextFlags Flags)? levelSyncMeasurement;
    private ushort levelSyncWidth;
    private (nint Row, float Original, float Applied)? levelSyncPosition;
    private NativeTextWidthReflow? levelSyncLayout;

    /// <summary>Initializes a new instance of the <see cref="ToDoListDutyAndFateHandler" /> class.</summary>
    /// <param name="config">The plugin configuration.</param>
    /// <param name="hoverTooltipManager">The shared tooltip manager.</param>
    /// <param name="translationService">The shared translation service.</param>
    /// <param name="disableTranslationAccordingToState">The same runtime exclusion used by the quest list.</param>
    public ToDoListDutyAndFateHandler(
        Config config,
        HoverTooltipManager hoverTooltipManager,
        TranslationService translationService,
        Func<bool> disableTranslationAccordingToState)
        : base(
            addonName: "_ToDoList",
            config: config,
            hoverTooltipManager: hoverTooltipManager,
            translationService: translationService,
            enabledSelector: configuration => configuration.Translate &&
                configuration.TranslateToDoList &&
                !disableTranslationAccordingToState(),
            useAtkValues: false,
            stringArrayDataType: StringArrayType.ToDoList,
            displayModeSelector: static configuration => configuration.ToDoListTranslationDisplayMode)
    {
        this.RegisterHandler(AddonEvent.PostRequestedUpdate, this.OnTrackerRedrawn);
    }

    /// <summary>Determines which string slots belong to the currently active sections.</summary>
    /// <param name="index">The string-array slot index.</param>
    /// <param name="hasDuty">Whether the duty section is active.</param>
    /// <param name="dutyObjectiveCount">The count of live duty objective rows.</param>
    /// <param name="hasFate">Whether the FATE section is active.</param>
    /// <param name="fateObjectiveCount">The count of live FATE objective rows.</param>
    /// <returns>True when the slot is a text field owned by an active section.</returns>
    internal static bool IsActiveTextSlot(
        int index,
        bool hasDuty,
        int dutyObjectiveCount,
        bool hasFate,
        int fateObjectiveCount)
    {
        return (hasDuty && IsDutyTextSlot(index, dutyObjectiveCount)) ||
               (hasFate &&
                ((index is FateTitle or FateDetail or LevelSyncButtonText) ||
                 (uint)(index - FirstFateObjective) < Math.Clamp(fateObjectiveCount, 0, ObjectiveSlotCount)));
    }

    /// <summary>Identifies the Duty slots that require a native redraw after a write.</summary>
    /// <param name="index">The string-array slot index.</param>
    /// <param name="objectiveCount">The number of currently active Duty objectives.</param>
    /// <returns>True when the slot belongs to the Duty section.</returns>
    internal static bool IsDutyTextSlot(int index, int objectiveCount)
    {
        return index is ActiveDutyTitle or DutyTextByTimer or DutyItemLabel or
                   DutyItemTooltip or DutyTitleText or ReadyingDutyText ||
               (uint)(index - FirstDutyObjective) < Math.Clamp(objectiveCount, 0, ObjectiveSlotCount);
    }

    /// <summary>Checks that a native value can be replaced without losing any control payload.</summary>
    /// <param name="value">The live string-array value.</param>
    /// <returns>True when the value contains only text payloads.</returns>
    internal static bool IsPlainText(ReadOnlySeStringSpan value)
    {
        foreach (var payload in value)
        {
            if (payload.Type != ReadOnlySePayloadType.Text)
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    protected override bool ShouldCaptureStringArrayValues(byte subscribedAddonsCount)
    {
        return this.TryRefreshSections(subscribedAddonsCount);
    }

    /// <inheritdoc />
    protected override bool ShouldWriteStringArrayValues(byte subscribedAddonsCount)
    {
        return this.TryRefreshSections(subscribedAddonsCount);
    }

    /// <inheritdoc />
    protected override bool ShouldCaptureStringArraySlot(int index)
    {
        return IsActiveTextSlot(index, this.hasDuty, this.dutyObjectiveCount, this.hasFate, this.fateObjectiveCount);
    }

    /// <inheritdoc />
    protected override bool CanRoundTripStringArrayValue(ReadOnlySeStringSpan value)
    {
        return IsPlainText(value);
    }

    /// <inheritdoc />
    protected override bool ShouldRequestStringArrayUpdates()
    {
        return true;
    }

    /// <inheritdoc />
    protected override void WriteStringArrayValue(StringArrayData* array, int index, string text)
    {
        base.WriteStringArrayValue(array, index, text);
        this.dutyRedrawPending |= this.hasDuty && IsDutyTextSlot(index, this.dutyObjectiveCount);
        if (this.dutyRedrawPending)
        {
            array->UpdateState = ForceSubscribedAddonUpdate;
        }
    }

    /// <inheritdoc />
    protected override void AfterRestoreStringArrayValues(AtkUnitBase* addon, StringArrayData* array)
    {
        this.restoredTextRedrawAddon = (nint)addon;
        array->UpdateState = ForceSubscribedAddonUpdate;
    }

    /// <inheritdoc />
    public override void OnPluginUnload()
    {
        if (this.levelSyncAddon != 0)
        {
            this.RestoreLevelSyncLayout(
                Echoglossian.GameGuiInterface.GetAddonByName<AddonToDoList>(this.AddonName));
        }

        base.OnPluginUnload();

        var pendingAddon = this.restoredTextRedrawAddon;
        this.restoredTextRedrawAddon = 0;
        this.dutyRedrawPending = false;
        if (pendingAddon == 0)
        {
            return;
        }

        var stage = AtkStage.Instance();
        var manager = stage == null ? null : stage->RaptureAtkUnitManager;
        var addon = manager == null ? null : manager->GetAddonByName(this.AddonName);
        if ((nint)addon != pendingAddon || !addon->IsVisible)
        {
            return;
        }

        var sections = GetRedrawSections(stage, addon);
        if (sections == null)
        {
            return;
        }

        var originalTable = Echoglossian.AddonLifecycle.GetOriginalVirtualTable((nint)addon->VirtualTable);
        RedrawRestoredText(
            addon,
            (AtkUnitBase.AtkUnitBaseVirtualTable*)originalTable,
            stage->GetNumberArrayData(),
            stage->GetStringArrayData(),
            sections);
    }

    /// <summary>Publishes restored text through the native update before listener removal.</summary>
    /// <param name="addon">The live tracker that owns the restored array.</param>
    /// <param name="originalTable">The original virtual table, or null if the table is unmodified.</param>
    /// <param name="numberArrays">The game's number arrays.</param>
    /// <param name="stringArrays">The game's string arrays.</param>
    /// <param name="sections">The tracker's native section state.</param>
    internal static void RedrawRestoredText(
        AtkUnitBase* addon,
        AtkUnitBase.AtkUnitBaseVirtualTable* originalTable,
        NumberArrayData** numberArrays,
        StringArrayData** stringArrays,
        ToDoListNumberArray* sections)
    {
        // The lifecycle detour could let either tracker handler reapply translations during unload.
        var table = originalTable == null ? addon->VirtualTable : originalTable;
        if (table == null || table->OnRequestedUpdate == null || numberArrays == null || stringArrays == null)
        {
            return;
        }

        var ownsFlag = TryBeginFullRedraw(ref sections->ForceFullRedraw);
        try
        {
            table->OnRequestedUpdate(addon, numberArrays, stringArrays);
        }
        finally
        {
            if (ownsFlag)
            {
                EndFullRedraw(ref sections->ForceFullRedraw);
            }
        }
    }

    /// <inheritdoc />
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        base.OnLifecycleEvent(evt, args);
        if (evt != AddonEvent.PreRequestedUpdate ||
            (!this.dutyRedrawPending && this.restoredTextRedrawAddon == 0))
        {
            return;
        }

        var addon = (AtkUnitBase*)args.Addon.Address;
        var restoredText = addon != null && this.restoredTextRedrawAddon == (nint)addon;
        this.restoredTextRedrawAddon = 0;
        this.dutyRedrawPending = false;
        var sections = GetRedrawSections(AtkStage.Instance(), addon);
        if (sections != null && (restoredText || HasLiveDuty(*sections)) &&
            TryBeginFullRedraw(ref sections->ForceFullRedraw))
        {
            this.redrawFlagOwner = (nint)sections;
        }
    }

    /// <inheritdoc />
    protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
    {
        this.RestoreLevelSyncLayout((AddonToDoList*)args.Addon.Address);
        base.OnCleanupEvent(evt, args);
    }

    /// <summary>Releases the redraw request and schedules a check after the tracker has positioned its rows.</summary>
    /// <param name="evt">The addon lifecycle event.</param>
    /// <param name="args">The addon lifecycle arguments.</param>
    private void OnTrackerRedrawn(AddonEvent evt, AddonArgs args)
    {
        if (this.redrawFlagOwner != 0)
        {
            var sections = GetLiveSections(AtkStage.Instance());
            if ((nint)sections == this.redrawFlagOwner)
            {
                EndFullRedraw(ref sections->ForceFullRedraw);
            }

            this.redrawFlagOwner = 0;
        }

        this.checkLevelSyncAfterUpdate = true;
    }

    /// <inheritdoc />
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        base.OnPreDrawEvent(evt, args);
        if (this.hasFate || this.levelSyncAddon != 0)
        {
            this.RefreshLevelSyncLayout(
                (AddonToDoList*)args.Addon.Address,
                this.hasFate ? this.CurrentRuntimeState : null,
                Environment.TickCount64);
        }
    }

    /// <summary>Fits the live checkbox after the game consumes the array and positions the tracker.</summary>
    /// <param name="addon">The live tracker.</param>
    /// <param name="applied">The active native payload, or null when no translation is applied.</param>
    /// <param name="now">Monotonic milliseconds at this draw.</param>
    internal void RefreshLevelSyncLayout(AddonToDoList* addon, DbFirstGameWindowRuntimeState? applied, long now)
    {
        if (addon == null || applied == null || !addon->IsVisible)
        {
            if (this.levelSyncAddon != 0)
            {
                this.RestoreLevelSyncLayout(addon);
            }

            return;
        }

        if (this.levelSyncAddon != (nint)addon)
        {
            this.RestoreLevelSyncLayout(null);
            this.levelSyncAddon = (nint)addon;
        }

        if (!ReferenceEquals(this.levelSyncState, applied))
        {
            if (!applied.OriginalPayload.StringArrayValues.TryGetValue(LevelSyncButtonText, out var original) ||
                !applied.TranslatedPayload.StringArrayValues.TryGetValue(LevelSyncButtonText, out var translated) ||
                string.IsNullOrEmpty(translated) || string.Equals(original, translated, StringComparison.Ordinal))
            {
                this.RestoreLevelSyncLayout(addon);
                this.levelSyncAddon = (nint)addon;
            }
            else if (this.levelSyncLabel?.Text != translated)
            {
                this.levelSyncLabel = (translated, Encoding.UTF8.GetBytes(translated));
                this.nextLevelSyncCheck = 0;
            }

            this.levelSyncState = applied;
        }

        if (this.levelSyncLabel == null || (!this.checkLevelSyncAfterUpdate && now < this.nextLevelSyncCheck))
        {
            return;
        }

        this.checkLevelSyncAfterUpdate = false;
        var row = addon->GetComponentNodeById(LevelSyncRowNodeId);
        // Timer updates can arrive together. Check just the live row until the next full geometry check.
        if (now < this.nextLevelSyncCheck && this.levelSyncPosition is { } position &&
            row != null && (nint)row == position.Row && row->X == position.Applied &&
            row->IsVisible() && addon->RightAligned)
        {
            return;
        }

        if (this.levelSyncLayout == null && this.levelSyncPosition == null && (row == null || !row->IsVisible()))
        {
            this.nextLevelSyncCheck = now + LevelSyncCheckIntervalMs;
            return;
        }

        this.nextLevelSyncCheck = now + LevelSyncCheckIntervalMs;
        this.UpdateLevelSyncButton(addon, row);
    }

    /// <summary>Reacquires the current nodes before repairing or releasing any owned geometry.</summary>
    /// <param name="addon">The tracker that owns the row.</param>
    /// <param name="row">The current level sync row, if it still exists.</param>
    private void UpdateLevelSyncButton(AddonToDoList* addon, AtkComponentNode* row)
    {
        var rowButton = row == null || row->Component == null
            ? null
            : row->Component->GetNodeById(LevelSyncCheckboxNodeId);
        var button = rowButton == null || rowButton->ParentNode != (AtkResNode*)row
            ? null
            : rowButton->GetAsAtkComponentCheckBox();
        var textNode = button == null ? null : button->ButtonTextNode;

        var background = button == null ? null : button->GetNineGridNodeById(2);
        var activeGroup = button == null ? null : button->GetResNodeById(3);
        var activeBackground = button == null ? null : button->GetNineGridNodeById(4);
        var highlight = button == null ? null : button->GetNineGridNodeById(6);
        var collision = button == null ? null : button->GetCollisionNodeById(7);
        ReadOnlySpan<nint> nodes = [(nint)row, (nint)rowButton, (nint)background,
            (nint)activeGroup, (nint)activeBackground, (nint)highlight, (nint)collision];
        if (this.levelSyncLabel is not { } label || textNode == null || !row->IsVisible() || !rowButton->IsVisible() ||
            !textNode->IsVisible() || !textNode->NodeText.AsSpan().SequenceEqual(label.Bytes) ||
            background == null || activeGroup == null || activeBackground == null || highlight == null || collision == null)
        {
            this.levelSyncLayout?.TryReapply(textNode, nodes, reuse: false);
            this.levelSyncLayout = null;
            this.RestoreLevelSyncPosition(row);
            return;
        }

        var measurement = (label.Text, textNode->AlignmentFontType, textNode->FontSize,
            textNode->CharSpacing, textNode->TextFlags);
        var reuse = this.levelSyncMeasurement == measurement && this.levelSyncWidth != 0;
        if (this.levelSyncLayout == null || !this.levelSyncLayout.TryReapply(textNode, nodes, reuse))
        {
            if (!reuse)
            {
                this.levelSyncWidth = NativeTextNodeLayoutHelper.MeasureReplacementCandidateWidth(textNode, label.Text);
                this.levelSyncMeasurement = measurement;
            }

            var padding = 2 * textNode->AtkResNode.GetXShort();
            this.levelSyncLayout = NativeTextWidthReflow.TryGrow(
                textNode, this.levelSyncWidth, background->Width - padding, nodes);
        }

        // The grids can retain their translated width while both component nodes revert to their ULD sizes.
        var gridWidth = Math.Max(background->Width, Math.Max(activeBackground->Width, highlight->Width));
        var extent = Math.Max(row->Width, rowButton->X + Math.Max(rowButton->Width, gridWidth));
        this.AlignLevelSyncRow(addon, row, extent);
    }

    /// <summary>Moves the common row so timeline 59 can still position the checkbox beside its icon.</summary>
    /// <param name="addon">The tracker that supplies the alignment and panel width.</param>
    /// <param name="row">The live sync row.</param>
    /// <param name="extent">The right edge of the complete control in row-local units.</param>
    private void AlignLevelSyncRow(AddonToDoList* addon, AtkComponentNode* row, float extent)
    {
        var panelWidth = addon->ListPanel.Width;
        if (panelWidth == 0 && row->ParentNode != null)
        {
            panelWidth = row->ParentNode->Width;
        }

        if (!addon->RightAligned || panelWidth == 0)
        {
            this.RestoreLevelSyncPosition(row);
            return;
        }

        var x = panelWidth - extent;
        if (row->X != x)
        {
            var originalX = this.levelSyncPosition is { } saved && saved.Row == (nint)row && row->X == saved.Applied
                ? saved.Original
                : row->X;
            this.levelSyncPosition = ((nint)row, originalX, x);
            row->SetXFloat(x);
        }
    }

    /// <summary>Restores only the horizontal offset still owned on the same live row.</summary>
    /// <param name="row">The current row, if present.</param>
    private void RestoreLevelSyncPosition(AtkComponentNode* row)
    {
        if (row != null && this.levelSyncPosition is { } saved && saved.Row == (nint)row && row->X == saved.Applied)
        {
            row->SetXFloat(saved.Original);
        }

        this.levelSyncPosition = null;
    }

    /// <summary>Releases the checkbox geometry while its tracker instance is still alive.</summary>
    /// <param name="addon">The live tracker.</param>
    private void RestoreLevelSyncLayout(AddonToDoList* addon)
    {
        this.levelSyncLabel = null;
        if (addon != null && this.levelSyncAddon == (nint)addon &&
            (this.levelSyncLayout != null || this.levelSyncPosition != null))
        {
            this.UpdateLevelSyncButton(addon, addon->GetComponentNodeById(LevelSyncRowNodeId));
        }

        this.levelSyncLayout = null;
        this.levelSyncPosition = null;
        this.levelSyncAddon = 0;
        this.levelSyncState = null;
        this.levelSyncMeasurement = null;
    }

    /// <summary>Resolves the section state for the tracker's sole subscriber.</summary>
    /// <param name="stage">The active Atk stage.</param>
    /// <param name="addon">The tracker receiving the redraw.</param>
    /// <returns>The section state, or null when the array does not belong to this addon.</returns>
    private static ToDoListNumberArray* GetRedrawSections(AtkStage* stage, AtkUnitBase* addon)
    {
        var strings = stage == null ? null : stage->GetStringArrayData(StringArrayType.ToDoList);
        return addon != null && strings != null && strings->SubscribedAddonsCount == 1 &&
               strings->SubscribedAddons.Contains((byte)addon->Id)
            ? GetLiveSections(stage)
            : null;
    }

    /// <summary>Sets the game's full redraw flag for this update if the game has not already requested it.</summary>
    /// <param name="flag">The live full redraw flag.</param>
    /// <returns>True when the plugin owns the temporary redraw request.</returns>
    internal static bool TryBeginFullRedraw(ref int flag)
    {
        if (flag != 0)
        {
            return false;
        }

        flag = FullRedrawRequested;
        return true;
    }

    /// <summary>Releases an owned redraw request if it is still present after the game update.</summary>
    /// <param name="flag">The live full redraw flag.</param>
    internal static void EndFullRedraw(ref int flag)
    {
        if (flag == FullRedrawRequested)
        {
            flag = 0;
        }
    }

    /// <inheritdoc />
    protected override bool ShouldRestoreStaleStringArrayValues()
    {
        return true;
    }

    /// <inheritdoc />
    protected override List<nint> ResolveTextNodeAddresses(AtkUnitBase* addon)
    {
        return AddonTextNodeResolvers.ResolveReadableTextNodes(addon);
    }

    /// <inheritdoc />
    protected override string? GetFallbackHoverLookupText(string visibleText)
    {
        var counter = ObjectiveCounterSuffix.Match(visibleText);
        return counter.Success ? visibleText[..counter.Index].TrimEnd() : null;
    }

    /// <summary>Reads the sections and row counts that the game is currently rendering.</summary>
    /// <param name="subscribedAddonsCount">The number of consumers of the string array.</param>
    /// <returns>True when the array belongs to one subscriber and its schema is available.</returns>
    private bool TryRefreshSections(byte subscribedAddonsCount)
    {
        if (subscribedAddonsCount != 1)
        {
            return false;
        }

        var stage = AtkStage.Instance();
        if (stage == null)
        {
            return false;
        }

        var strings = stage->GetStringArrayData(StringArrayType.ToDoList);
        var sections = GetLiveSections(stage);
        if (strings == null ||
            strings->Size != sizeof(ToDoListStringArray) / sizeof(nint) ||
            sections == null)
        {
            return false;
        }

        this.hasDuty = HasLiveDuty(*sections);
        this.hasFate = sections->ShowFateUI != 0;
        this.dutyObjectiveCount = sections->DutyObjectiveCount;
        this.fateObjectiveCount = sections->FateObjectiveCount;
        return true;
    }

    /// <summary>Checks whether the Duty section is active in the game's display state.</summary>
    /// <param name="sections">The native section state.</param>
    /// <returns>True when the game is showing Duty content.</returns>
    private static bool HasLiveDuty(in ToDoListNumberArray sections)
    {
        return sections.HideDutyList == 0 &&
               (sections.DutyState != 0 || sections.DutySectionEnable != 0);
    }

    /// <summary>Gets the live section state if the game's number array matches the known schema.</summary>
    /// <param name="stage">The active Atk stage.</param>
    /// <returns>The live section state, or null when it is unavailable.</returns>
    internal static ToDoListNumberArray* GetLiveSections(AtkStage* stage)
    {
        var numbers = stage == null ? null : stage->GetNumberArrayData(NumberArrayType.ToDoList);
        return numbers != null && numbers->Size == sizeof(ToDoListNumberArray) / sizeof(int)
            ? (ToDoListNumberArray*)numbers->IntArray
            : null;
    }
}
