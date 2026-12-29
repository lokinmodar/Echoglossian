// <copyright file="UnendingCodexHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Threading.Tasks;
using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.NativeUI.AddonHandlers.Toasts;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace Echoglossian.NativeUI.AddonHandlers.Common;

/// <summary>Translates only the selected Codex detail pair using the shared GameWindow store.</summary>
internal sealed unsafe class UnendingCodexHandler : DbFirstGameWindowAddonHandler
{
    internal const string Name = "AkatsukiNote";
    private Task<Dictionary<string, Entry>>? catalog;
    private ClientLanguage language;
    private long nextCheck;
    private long catalogRetryAt;
    private Selection? selection;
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
    internal static Dictionary<string, Entry> ReadCatalog(IDataManager data, ClientLanguage language)
    {
        var strings = data.GetExcelSheet<AkatsukiNoteString>(language);
        var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var row in data.GetSubrowExcelSheet<AkatsukiNote>(language))
        {
            foreach (var entry in row)
            {
                if (entry.Text.RowId == 0 || entry.Title.RowId == 0 ||
                    !strings.TryGetRow(entry.Text.RowId, out var bodyRow) ||
                    !strings.TryGetRow(entry.Title.RowId, out var titleRow))
                {
                    continue;
                }

                var body = bodyRow.Text.ExtractText().ReplaceLineEndings("\n");
                var title = titleRow.Text.ExtractText();
                if (string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                // Different unlock quests can share both string rows. A conflicting pair is ambiguous.
                var pair = new Entry(titleRow.RowId, bodyRow.RowId, title);
                result[body] = result.TryGetValue(body, out var previous) && previous != pair ? default : pair;
            }
        }

        return result;
    }

    /// <summary>Requires one unambiguous body and its matching title in the same draw.</summary>
    internal static Selection? SelectEntry(
        IReadOnlyDictionary<string, Entry> catalog,
        IReadOnlyDictionary<string, string> nodes)
    {
        Selection? result = null;
        foreach (var (key, value) in nodes)
        {
            if (!catalog.TryGetValue(value.ReplaceLineEndings("\n"), out var entry))
            {
                continue;
            }

            if (result != null || entry.BodyId == 0)
            {
                return null;
            }

            foreach (var (candidate, text) in nodes)
            {
                if (text == entry.Title && candidate != key)
                {
                    if (result != null)
                    {
                        return null;
                    }

                    result = new Selection(entry, candidate, key, value);
                }
            }

            if (result == null)
            {
                return null;
            }
        }

        return result;
    }

    /// <inheritdoc/>
    protected override bool ShouldReuseCompatiblePayloads() => false;

    /// <inheritdoc/>
    internal override GameWindow? FindCachedGameWindow(
        TranslationReuseScope scope,
        string? gameVersion,
        string originalJson,
        uint? classJobId)
    {
        // A version bump alone does not invalidate identical sheet IDs and source paragraphs.
        return base.FindCachedGameWindow(scope, gameVersion, originalJson, classJobId) ??
            GameWindowCacheManager.GetCandidates(Name, scope, gameVersion, classJobId, includeHistoricalVersions: true)
                .Where(row => row.OriginalWindowStrings == originalJson)
                .MaxBy(row => row.Id);
    }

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
        this.selection = null;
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
    private protected override string NormalizeCapturedTextNode(AtkTextNode* textNode, string visibleText)
    {
        return ReadSource(textNode->NodeText.AsSpan(), visibleText);
    }

    /// <summary>Decodes native line breaks using the same representation as AkatsukiNoteString.</summary>
    internal static string ReadSource(ReadOnlySpan<byte> bytes, string plainText)
    {
        if (!bytes.Contains((byte)0x02))
        {
            return plainText;
        }

        var payload = new ReadOnlySeStringSpan(bytes);
        // Validate() also rejects the game's zero-argument newline macro.
        foreach (var part in payload)
        {
            if (part.Type == ReadOnlySePayloadType.Invalid)
            {
                return string.Empty;
            }
        }

        return payload.ExtractText();
    }

    /// <inheritdoc/>
    protected override SortedDictionary<string, string> NormalizeCapturedTextNodes(
        SortedDictionary<string, string> nodes)
    {
        return this.SelectVisiblePair(this.catalog!.Result, nodes);
    }

    /// <summary>Retains only the matched source keys for translation and presentation.</summary>
    internal SortedDictionary<string, string> SelectVisiblePair(
        IReadOnlyDictionary<string, Entry> entries,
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

        this.selection = SelectEntry(entries, nodes);
        if (this.selection is not { } current)
        {
            return new(StringComparer.Ordinal);
        }

        return new(StringComparer.Ordinal)
        {
            [current.TitleKey] = current.Entry.Title,
            [current.BodyKey] = current.Body,
        };
    }

    /// <inheritdoc/>
    private protected override DbFirstGameWindowPayload GetGameWindowTranslationSource(
        DbFirstGameWindowPayload originalPayload)
    {
        return this.selection is { } current && current.Matches(originalPayload)
            ? current.BuildSource()
            : DbFirstGameWindowPayload.Empty;
    }

    /// <inheritdoc/>
    private protected override DbFirstGameWindowPayload NormalizeResolvedTranslatedPayload(
        SourceClientLanguage sourceLanguage,
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        return this.selection is { } current && current.Matches(originalPayload)
            ? current.Project(translatedPayload)
            : DbFirstGameWindowPayload.Empty;
    }

    /// <inheritdoc/>
    private protected override bool ShouldAcceptResolvedTranslatedPayload(
        DbFirstGameWindowPayload originalPayload,
        DbFirstGameWindowPayload translatedPayload)
    {
        return !translatedPayload.IsEmpty;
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

            // The shared plain-text writer cannot restore embedded SeString macros.
            if (node->NodeText.AsSpan().Contains((byte)0x02) ||
                !targetPayload.TextNodes.TryGetValue(key, out var replacement) ||
                string.IsNullOrWhiteSpace(replacement))
            {
                return false;
            }

            var live = this.ReadTextNode(node);
            ref var fit = ref key == this.selection?.TitleKey ? ref this.titleFit : ref this.bodyFit;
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
        if (this.selection is { } current && current.Matches(originalPayload) &&
            nodes.TryGetValue(current.TitleKey, out var title) && nodes.TryGetValue(current.BodyKey, out var body) &&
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

    /// <summary>The two AkatsukiNoteString references shared by equivalent unlock subrows.</summary>
    internal readonly record struct Entry(uint TitleId, uint BodyId, string Title);

    /// <summary>Maps stable sheet text to the nodes of one verified live entry.</summary>
    internal readonly record struct Selection(Entry Entry, string TitleKey, string BodyKey, string Body)
    {
        /// <summary>Checks the live source before using the sheet references.</summary>
        internal bool Matches(DbFirstGameWindowPayload source)
        {
            return source.TextNodes.Count == 2 &&
                source.TextNodes.TryGetValue(this.TitleKey, out var title) && title == this.Entry.Title &&
                source.TextNodes.TryGetValue(this.BodyKey, out var body) && body == this.Body;
        }

        /// <summary>Splits long entries before batching and leaves blank lines out of provider requests.</summary>
        internal DbFirstGameWindowPayload BuildSource()
        {
            var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                [$"s{this.Entry.TitleId}"] = this.Entry.Title,
            };
            var lines = this.Body.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(lines[i]))
                {
                    fields[this.LineKey(i)] = lines[i];
                }
            }

            return new(new(), new(), fields);
        }

        /// <summary>Reconstructs the body with its paragraph breaks only after all parts have arrived.</summary>
        internal DbFirstGameWindowPayload Project(DbFirstGameWindowPayload translated)
        {
            if (!translated.TextNodes.TryGetValue($"s{this.Entry.TitleId}", out var title) ||
                string.IsNullOrWhiteSpace(title))
            {
                return DbFirstGameWindowPayload.Empty;
            }

            var lines = this.Body.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    continue;
                }

                if (!translated.TextNodes.TryGetValue(this.LineKey(i), out var line) || string.IsNullOrWhiteSpace(line))
                {
                    return DbFirstGameWindowPayload.Empty;
                }

                lines[i] = line;
            }

            return new(new(), new(), new(StringComparer.Ordinal)
            {
                [this.TitleKey] = title,
                [this.BodyKey] = string.Join('\n', lines),
            });
        }

        /// <summary>Orders lines within the referenced sheet row independently of node IDs.</summary>
        private string LineKey(int index) => $"s{this.Entry.BodyId}:{index:D3}";
    }

    /// <summary>Managed reader content for the last verified page.</summary>
    private sealed record Reader(string Title, string Body, bool Original);
}
