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

    private static readonly Regex ObjectiveCounterSuffix =
        new(@":\s*[0-9]+(?:\s*/\s*[0-9]+|%)?\s*$", RegexOptions.CultureInvariant);

    private bool hasDuty;
    private bool hasFate;
    private int dutyObjectiveCount;
    private int fateObjectiveCount;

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
        return (hasDuty &&
                ((index is ActiveDutyTitle or DutyTextByTimer or DutyItemLabel or
                    DutyItemTooltip or DutyTitleText or ReadyingDutyText) ||
                 (uint)(index - FirstDutyObjective) < Math.Clamp(dutyObjectiveCount, 0, ObjectiveSlotCount))) ||
               (hasFate &&
                ((index is FateTitle or FateDetail or LevelSyncButtonText) ||
                 (uint)(index - FirstFateObjective) < Math.Clamp(fateObjectiveCount, 0, ObjectiveSlotCount)));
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

        this.hasDuty = sections->HideDutyList == 0 &&
                       (sections->DutyState != 0 || sections->DutySectionEnable != 0);
        this.hasFate = sections->ShowFateUI != 0;
        this.dutyObjectiveCount = sections->DutyObjectiveCount;
        this.fateObjectiveCount = sections->FateObjectiveCount;
        return true;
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
