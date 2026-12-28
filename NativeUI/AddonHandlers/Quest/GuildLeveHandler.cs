// <copyright file="GuildLeveHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Common;

namespace Echoglossian.NativeUI.AddonHandlers.Quest;

/// <summary>Translates the leve browser. JournalDetail owns the selected leve's details.</summary>
internal sealed unsafe class GuildLeveHandler : DbFirstGameWindowAddonHandler
{
    private readonly Config config;
    private readonly Dictionary<nint, string> sheetKeys = new();
    private long nextRead;
    private nint owner;
    private Task<LeveLuminaResolver>? loading;
    private CancellationTokenSource? cancellation;
    private ClientLanguage? language;
    private LeveLuminaResolver? sheet;

    /// <summary>Uses the Journal setting and the shared GameWindow persistence and hover flow.</summary>
    internal GuildLeveHandler(
        Config config,
        HoverTooltipManager hover,
        TranslationService service,
        LeveLuminaResolver? sheet = null)
        : base(
            "GuildLeve",
            config,
            hover,
            service,
            static settings => settings.TranslateJournal,
            useAtkValues: false,
            useTextNodes: true,
            displayModeSelector: static settings => settings.JournalTranslationDisplayMode)
    {
        this.config = config;
        this.sheet = sheet;
    }

    /// <summary>Coalesces update bursts and bounds checks for silent row recycling.</summary>
    internal bool ShouldRead(long now)
    {
        if (now < this.nextRead)
        {
            return false;
        }

        this.nextRead = now + 150;
        return true;
    }

    /// <inheritdoc />
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        // The pre-update events still expose the old rows. Read only at draw time.
        if (evt == AddonEvent.PreSetup)
        {
            this.nextRead = 0;
        }
    }

    /// <inheritdoc />
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        if ((!this.config.TranslateJournal && this.owner == 0) ||
            !this.ShouldRead(Environment.TickCount64) ||
            args.Addon.Address == 0 || !args.Addon.IsReady)
        {
            return;
        }

        if (this.owner != 0 && this.owner != args.Addon.Address)
        {
            // Discard ownership before cleanup so a replacement cannot inherit old writes.
            this.owner = 0;
            base.OnCleanupEvent(evt, args);
            this.sheetKeys.Clear();
        }

        if (this.config.TranslateJournal && !this.PrepareSheet(ClientStateInterface.ClientLanguage))
        {
            return;
        }

        this.owner = args.Addon.Address;
        this.RequestPreDrawRefresh();
        base.OnPreDrawEvent(evt, args);
        if (!this.config.TranslateJournal)
        {
            this.owner = 0;
        }
    }

    /// <inheritdoc />
    private protected override bool TryGetVisibleAddon(out AtkUnitBase* addon)
    {
        // The saved address is only an identity check. Always reacquire the live instance.
        addon = (AtkUnitBase*)GameGuiInterface.GetAddonByName<AddonGuildLeve>("GuildLeve");
        return addon != null && (nint)addon == this.owner && addon->IsReady && addon->IsVisible;
    }

    /// <inheritdoc />
    protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
    {
        if (args.Addon.Address == this.owner)
        {
            base.OnCleanupEvent(evt, args);
            this.sheetKeys.Clear();
            this.owner = 0;
            this.nextRead = 0;
        }
    }

    /// <summary>Starts one managed sheet read per client language and polls without blocking the framework.</summary>
    private bool PrepareSheet(ClientLanguage current)
    {
        if (this.language != current)
        {
            if (this.language.HasValue)
            {
                this.ResetSheet();
            }

            this.language = current;
            this.cancellation = new CancellationTokenSource();
            var token = this.cancellation.Token;
            var manager = DManager;
            this.loading = Task.Run(() => LeveLuminaResolver.Load(manager, current, token), token);
        }

        if (this.loading == null)
        {
            return true;
        }

        if (!this.loading.IsCompleted)
        {
            return false;
        }

        if (this.loading.IsCompletedSuccessfully)
        {
            this.sheet = this.loading.Result;
        }
        else
        {
            // Fall back to the exact GameWindow payload without retrying on every draw.
            if (this.loading.Exception is { } failure)
            {
                PluginRuntimeLog.Debug($"GuildLeve sheet unavailable: {failure.GetBaseException().GetType().Name}");
            }
        }

        this.loading = null;
        return true;
    }

    /// <inheritdoc />
    public override void OnPluginUnload()
    {
        this.ResetSheet();
    }

    /// <summary>Restores owned rows while their old language index is still available.</summary>
    private void ResetSheet()
    {
        base.OnPluginUnload();
        this.cancellation?.Cancel();
        this.cancellation?.Dispose();
        this.cancellation = null;
        this.loading = null;
        this.language = null;
        this.sheet = null;
        this.sheetKeys.Clear();
        this.owner = 0;
    }

    /// <inheritdoc />
    private protected override string ResolveTextNodeKey(AtkTextNode* node, string slot) =>
        this.sheetKeys.GetValueOrDefault((nint)node, slot);

    /// <summary>Reconstructs a sheet key from a fresh row, including an owned translated title.</summary>
    private void IdentifyTitle(AtkTextNode* title, AtkTextNode* level)
    {
        if (this.sheet == null)
        {
            return;
        }

        var name = this.ReadTextNode(title);
        var levelText = this.ReadTextNode(level);
        if (this.sheet.TryResolve(name, levelText, out var id))
        {
            this.sheetKeys[(nint)title] = $"Leve:{id}";
            return;
        }

        if (this.CurrentRuntimeState is not { } state)
        {
            return;
        }

        string? match = null;
        foreach (var (key, value) in state.TranslatedPayload.TextNodes)
        {
            if (value != name || !key.StartsWith("Leve:", StringComparison.Ordinal) ||
                !state.OriginalPayload.TextNodes.TryGetValue(key, out var source) ||
                !this.sheet.TryResolve(source, levelText, out var sourceId) || key != $"Leve:{sourceId}")
            {
                continue;
            }

            if (match != null)
            {
                return;
            }

            match = key;
        }

        if (match != null)
        {
            this.sheetKeys[(nint)title] = match;
        }
    }

    /// <inheritdoc />
    protected override bool ShouldReuseCompatiblePayloads() => false;

    /// <inheritdoc />
    protected override bool ShouldRestoreStaleTranslatedTextNodesOnPayloadChange() => true;

    /// <inheritdoc />
    private protected override bool TryProjectUpdatedLivePayload(
        DbFirstGameWindowPayload livePayload,
        DbFirstGameWindowRuntimeState previous,
        out DbFirstGameWindowPayload original,
        out DbFirstGameWindowPayload translated)
    {
        original = previous.OriginalPayload;
        translated = previous.TranslatedPayload;
        return livePayload.StructurallyEquals(original) || livePayload.StructurallyEquals(translated);
    }

    /// <inheritdoc />
    protected override List<nint> ResolveTextNodeAddresses(AtkUnitBase* addon)
    {
        this.sheetKeys.Clear();
        List<nint> result = [];
        if (addon == null || addon->UldManager.NodeList == null)
        {
            return result;
        }

        // Probe #237: only traverse the browser's known containers, never all descendants.
        var root = &addon->UldManager;
        var window = Node(root, 0);
        var caption = window == null ? null : Node(Component(window->ChildNode), 5);
        if (caption != null && IsText(caption->NextSiblingNode, 3))
        {
            result.Add((nint)caption->NextSiblingNode);
        }

        var empty = Node(root, 10);
        if (IsText(empty, 24))
        {
            result.Add((nint)empty);
        }

        for (var i = 0; i < root->NodeListCount; i++)
        {
            var label = root->NodeList[i];
            if (label != null && label->Type == NodeType.Text &&
                ((AtkTextNode*)label)->TextId is 598 or 599 && !result.Contains((nint)label))
            {
                result.Add((nint)label);
            }
        }

        var tree = Component(Node(root, 11));
        if (tree != null)
        {
            // The same slots are reused. Only the title, never the adjacent level, is translated.
            var row = Node(tree, 40);
            for (var i = 0; row != null && i < tree->NodeListCount; i++, row = row->NextSiblingNode)
            {
                var cells = Component(row);
                var title = Node(cells, 4);
                var level = Node(cells, 3);
                if (IsText(title, 3) && IsText(level, 4) && this.IsEffectivelyVisible(title))
                {
                    this.IdentifyTitle((AtkTextNode*)title, (AtkTextNode*)level);
                    result.Add((nint)title);
                }
            }

            AddLabels(result, tree, 1, 2, 3);
        }

        AddLabels(result, root, 21, 3, 2);
        return result;
    }

    /// <summary>Reads the probed level filter and craft selector sibling chains.</summary>
    private static void AddLabels(List<nint> result, AtkUldManager* list, int start, int slot, uint id)
    {
        var row = Node(list, start);
        for (var i = 0; row != null && i < list->NodeListCount; i++, row = row->NextSiblingNode)
        {
            var label = Node(Component(row), slot);
            if (!IsText(label, id))
            {
                break;
            }

            result.Add((nint)label);
        }
    }

    /// <summary>Checks the ULD bounds before following a probe path.</summary>
    private static AtkResNode* Node(AtkUldManager* list, int slot) =>
        list != null && list->NodeList != null && slot < list->NodeListCount ? list->NodeList[slot] : null;

    /// <summary>Only component nodes have a nested ULD manager.</summary>
    private static AtkUldManager* Component(AtkResNode* node)
    {
        if (node == null || (ushort)node->Type < 1000)
        {
            return null;
        }

        var component = ((AtkComponentNode*)node)->Component;
        return component == null ? null : &component->UldManager;
    }

    /// <summary>Rejects missing or repurposed cells.</summary>
    private static bool IsText(AtkResNode* node, uint id) =>
        node != null && node->Type == NodeType.Text && node->NodeId == id;
}
