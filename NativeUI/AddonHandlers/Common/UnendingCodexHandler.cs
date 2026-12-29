// <copyright file="UnendingCodexHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Threading.Tasks;
using Echoglossian.NativeUI.AddonHandlers.Toasts;
using Lumina.Excel.Sheets;

namespace Echoglossian.NativeUI.AddonHandlers.Common;

/// <summary>Translates only the selected Codex detail pair using the shared GameWindow store.</summary>
internal sealed unsafe class UnendingCodexHandler : DbFirstGameWindowAddonHandler
{
    internal const string Name = "AkatsukiNote";
    private Task<Dictionary<string, string>>? catalog;
    private ClientLanguage language;
    private long nextCheck;
    private long catalogRetryAt;
    private string? bodyKey;
    private string? titleKey;
    private (Fit Input, bool Fits)? titleFit;
    private (Fit Input, bool Fits)? bodyFit;
    private string? drawnBody;
    private Reader? reader;

    /// <summary>Initializes a new instance of the <see cref="UnendingCodexHandler"/> class.</summary>
    internal UnendingCodexHandler(Config config, HoverTooltipManager hover, TranslationService service)
        : base(Name, config, hover, service, static c => c.TranslateUnendingCodex,
            useAtkValues: false, useTextNodes: true,
            displayModeSelector: static c => c.UnendingCodexTranslationDisplayMode)
    {
    }

    /// <summary>Gets the full managed text selected for the scrollable reader.</summary>
    internal string? ReaderBody => this.reader?.Body;

    /// <summary>Indexes localized string references once, without treating a list label as an entry title.</summary>
    internal static Dictionary<string, string> ReadCatalog(IDataManager data, ClientLanguage language)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in data.GetSubrowExcelSheet<AkatsukiNote>(language))
        {
            foreach (var entry in row)
            {
                if (entry.Text.RowId == 0 || entry.Title.RowId == 0)
                {
                    continue;
                }

                var body = entry.Text.Value.Text.ExtractText().ReplaceLineEndings("\n");
                var title = entry.Title.Value.Text.ExtractText();
                if (!string.IsNullOrWhiteSpace(body) && !string.IsNullOrWhiteSpace(title))
                {
                    if (result.TryGetValue(body, out var previous) && previous != title)
                    {
                        result[body] = string.Empty;
                    }
                    else
                    {
                        result[body] = title;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Requires one unambiguous body and its matching title in the same draw.</summary>
    internal static (string? Title, string? Body) SelectEntry(
        IReadOnlyDictionary<string, string> catalog,
        IReadOnlyDictionary<string, string> nodes)
    {
        string? body = null;
        string? title = null;
        foreach (var (key, value) in nodes)
        {
            if (!catalog.TryGetValue(value.ReplaceLineEndings("\n"), out var expected))
            {
                continue;
            }

            if (body != null || string.IsNullOrEmpty(expected))
            {
                return default;
            }

            body = key;
            foreach (var (candidate, text) in nodes)
            {
                if (text == expected && candidate != key)
                {
                    if (title != null)
                    {
                        return default;
                    }

                    title = candidate;
                }
            }
        }

        return title == null ? default : (title, body);
    }

    /// <inheritdoc/>
    protected override bool ShouldReuseCompatiblePayloads() => false;

    /// <inheritdoc/>
    protected override bool ShouldRestoreStaleTranslatedTextNodesOnPayloadChange() => true;

    /// <inheritdoc/>
    protected override void OnLifecycleEvent(AddonEvent evt, AddonArgs args)
    {
        // PreRefresh still describes the outgoing page. Capture after the game populates the nodes.
        this.nextCheck = 0;
        this.reader = null;
    }

    /// <inheritdoc/>
    protected override void OnCleanupEvent(AddonEvent evt, AddonArgs args)
    {
        this.reader = null;
        this.drawnBody = null;
        this.titleFit = null;
        this.bodyFit = null;
        this.nextCheck = 0;
        base.OnCleanupEvent(evt, args);
    }

    /// <inheritdoc/>
    protected override void OnPreDrawEvent(AddonEvent evt, AddonArgs args)
    {
        var now = Environment.TickCount64;
        if (now < this.nextCheck)
        {
            return;
        }

        this.nextCheck = now + 100;
        this.reader = null;
        var addon = GameGuiInterface.GetAddonByName<AtkUnitBase>(Name, 1);
        if (addon == null || !addon->IsReady || !addon->IsVisible || addon->RootNode == null ||
            (nint)addon != args.Addon.Address)
        {
            return;
        }

        var source = ClientStateInterface.ClientLanguage;
        if (this.catalog == null || this.language != source)
        {
            if (source == this.language && now < this.catalogRetryAt)
            {
                return;
            }

            this.language = source;
            var data = DManager;
            this.catalog = Task.Run(() => ReadCatalog(data, source));
        }

        if (this.catalog.IsFaulted)
        {
            PluginRuntimeLog.Debug(Name, $"Codex sheet unavailable: {this.catalog.Exception?.GetBaseException().Message}");
            this.catalog = null;
            this.catalogRetryAt = now + 30000;
            return;
        }

        if (this.catalog.IsCompletedSuccessfully)
        {
            // Recheck the selected payload even if a different page is cooling down.
            base.OnLifecycleEvent(evt, args);
        }
    }

    /// <inheritdoc/>
    protected override List<nint> ResolveTextNodeAddresses(AtkUnitBase* addon)
    {
        var nodes = AddonTextNodeResolvers.ResolveReadableTextNodes(addon);
        nodes.RemoveAll(static address => IsListItem((AtkResNode*)address));
        return nodes;
    }

    /// <summary>Excludes recycled list rows even when the list and detail labels are identical.</summary>
    private static bool IsListItem(AtkResNode* node)
    {
        for (var parent = node->ParentNode; parent != null; parent = parent->ParentNode)
        {
            if ((ushort)parent->Type >= 1000)
            {
                var component = ((AtkComponentNode*)parent)->Component;
                if (component == null || component->GetComponentType() is
                    ComponentType.List or ComponentType.TreeList or ComponentType.ListItemRenderer)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <inheritdoc/>
    protected override SortedDictionary<string, string> NormalizeCapturedTextNodes(
        SortedDictionary<string, string> nodes)
    {
        if (this.CurrentRuntimeState is { } state)
        {
            foreach (var (key, translated) in state.TranslatedPayload.TextNodes)
            {
                if (nodes.TryGetValue(key, out var live) && live == translated &&
                    state.OriginalPayload.TextNodes.TryGetValue(key, out var original))
                {
                    nodes[key] = original;
                }
            }
        }

        return this.SelectVisiblePair(this.catalog!.Result, nodes);
    }

    /// <summary>Retains only the matched source keys for translation and presentation.</summary>
    internal SortedDictionary<string, string> SelectVisiblePair(
        IReadOnlyDictionary<string, string> entries,
        SortedDictionary<string, string> nodes)
    {
        (this.titleKey, this.bodyKey) = SelectEntry(entries, nodes);
        if (this.titleKey == null || this.bodyKey == null)
        {
            return new(StringComparer.Ordinal);
        }

        return new(StringComparer.Ordinal)
        {
            [this.titleKey] = nodes[this.titleKey],
            [this.bodyKey] = nodes[this.bodyKey],
        };
    }

    /// <inheritdoc/>
    private protected override bool TryProjectUpdatedLivePayload(
        DbFirstGameWindowPayload livePayload,
        DbFirstGameWindowRuntimeState previous,
        out DbFirstGameWindowPayload original,
        out DbFirstGameWindowPayload translated)
    {
        original = previous.OriginalPayload;
        translated = previous.TranslatedPayload;
        return livePayload.MatchesOriginal(original);
    }

    /// <inheritdoc/>
    private protected override bool CanApplyNativeTextNodes(
        AtkUnitBase* addon, DbFirstGameWindowPayload sourcePayload, DbFirstGameWindowPayload targetPayload)
    {
        var ordinals = new Dictionary<uint, int>();
        var matches = 0;
        foreach (var address in this.ResolveTextNodeAddresses(addon))
        {
            var node = (AtkTextNode*)address;
            if (!this.IsEffectivelyVisible((AtkResNode*)node))
            {
                continue;
            }

            var key = DbFirstTextNodeKeyAllocator.ConsumeVisibleNode(ordinals, node->NodeId);
            if (!sourcePayload.TextNodes.TryGetValue(key, out var original))
            {
                continue;
            }

            if (!targetPayload.TextNodes.TryGetValue(key, out var replacement) || string.IsNullOrWhiteSpace(replacement))
            {
                return false;
            }

            var live = this.ReadTextNode(node);
            ref var fit = ref key == this.titleKey ? ref this.titleFit : ref this.bodyFit;
            if ((live != replacement && live != original) || !Fits(node, replacement, ref fit))
            {
                return false;
            }

            matches++;
        }

        return matches == 2;
    }

    /// <summary>Measures without changing the text, scroll range, or layout flags.</summary>
    private static bool Fits(AtkTextNode* node, string text, ref (Fit Input, bool Fits)? previous)
    {
        var input = new Fit(text, node->Width, node->Height, node->FontSize, node->TextFlags);
        if (previous is { } cached && cached.Input == input)
        {
            return cached.Fits;
        }

        ushort width = 0;
        ushort height = 0;
        fixed (byte* bytes = Encoding.UTF8.GetBytes(text + '\0'))
        {
            node->GetTextDrawSize(&width, &height, bytes, 0, -1, false);
        }

        var fits = width > 0 && height > 0 && width <= input.Width && height <= input.Height;
        previous = (input, fits);
        return fits;
    }

    /// <summary>Describes the last measured replacement for one live field.</summary>
    private readonly record struct Fit(string Text, ushort Width, ushort Height, byte Size, TextFlags Flags);

    /// <inheritdoc/>
    private protected override bool TryRegisterCustomHoverTooltips(
        AtkUnitBase* addon, DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload, JournalTranslationDisplayMode displayMode)
    {
        var showOriginal = TranslationDisplayModeHelper.ShowsOriginalTooltips(displayMode);
        var nodes = showOriginal ? originalPayload.TextNodes : translatedPayload.TextNodes;
        if (this.titleKey != null && this.bodyKey != null &&
            nodes.TryGetValue(this.titleKey, out var title) && nodes.TryGetValue(this.bodyKey, out var body) &&
            !string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(body))
        {
            this.reader = new(title, body, showOriginal);
        }

        return true;
    }

    /// <summary>Draws long entries in a movable, scrollable window independent of the list.</summary>
    internal void DrawReader()
    {
        if (this.reader is not { } page)
        {
            return;
        }

        var addon = GameGuiInterface.GetAddonByName<AtkUnitBase>(Name, 1);
        if (addon == null || !addon->IsReady || !addon->IsVisible)
        {
            return;
        }

        var viewport = ImGui.GetMainViewport();
        var size = Vector2.Min(new Vector2(510, 520), viewport.WorkSize);
        var beside = new Vector2(addon->X + addon->GetScaledWidth(true), addon->Y);
        var position = Vector2.Clamp(viewport.Pos + beside, viewport.WorkPos, viewport.WorkPos + viewport.WorkSize - size);
        ImGui.SetNextWindowSize(size, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(position, ImGuiCond.FirstUseEver);
        var visible = ImGui.Begin("###EchoglossianCodex", ImGuiWindowFlags.NoFocusOnAppearing);
        try
        {
            if (!visible)
            {
                return;
            }

            if (this.drawnBody != page.Body)
            {
                ImGui.SetScrollY(0);
                this.drawnBody = page.Body;
            }

            var font = page.Original ? Echoglossian.UINewFontHandler.GeneralFontHandle : Echoglossian.UINewFontHandler.LanguageFontHandle;
            font.Push();
            ImGui.PushTextWrapPos(0);
            try
            {
                ImGui.TextUnformatted(page.Title);
                ImGui.Separator();
                ImGui.TextUnformatted(page.Body);
            }
            finally
            {
                ImGui.PopTextWrapPos();
                font.Pop();
            }
        }
        finally
        {
            ImGui.End();
        }
    }

    /// <summary>Managed reader content for the last verified page.</summary>
    private sealed record Reader(string Title, string Body, bool Original);
}
