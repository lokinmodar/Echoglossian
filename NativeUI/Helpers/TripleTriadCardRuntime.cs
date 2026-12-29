// <copyright file="TripleTriadCardRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.NativeUI.Helpers;
using Lumina.Excel.Sheets;

namespace Echoglossian;

/// <summary>Displays the linked card in the read-only ItemDetail overlay.</summary>
public partial class Echoglossian
{
    private const string TripleTriadCardPrefetchKey = "TripleTriadCardPrefetch";

    private (uint Id, TranslationReuseScope Scope, long Revision, string Text, DateTime RetryAt)? visibleCard;

    /// <summary>Resolves only typed card links, never an item ID or visible label.</summary>
    /// <param name="item">The base item row.</param>
    /// <returns>The card row ID or zero for unrelated items.</returns>
    internal static uint GetTripleTriadCardId(Item item)
    {
        var link = item.AdditionalData;
        return link.Is<TripleTriadCard>() ? link.RowId : 0;
    }

    /// <summary>Collects sheet IDs without decoding text outside the bounded reconstruction pass.</summary>
    /// <param name="ids">The candidate card IDs, excluding the empty row.</param>
    /// <returns>Whether the sheet has any candidate cards.</returns>
    internal static bool TryCollectTripleTriadCardIds(out List<uint> ids)
    {
        var sheet = DManager.GetExcelSheet<TripleTriadCard>(ClientStateInterface.ClientLanguage);
        if (sheet == null)
        {
            ids = [];
            return false;
        }

        ids = sheet.Where(row => row.RowId != 0).Select(row => row.RowId).ToList();
        return ids.Count > 0;
    }

    /// <summary>Captures only the two translatable card fields.</summary>
    /// <param name="id">The linked card ID.</param>
    /// <param name="payload">The original card text.</param>
    /// <returns>Whether the sheet contains a named card.</returns>
    internal static bool TryBuildTripleTriadCardPayload(uint id, out ReferenceTextCanonicalPayload payload)
    {
        payload = new();
        var sheet = DManager.GetExcelSheet<TripleTriadCard>(ClientStateInterface.ClientLanguage);
        if (id == 0 || sheet == null || !sheet.TryGetRow(id, out var row))
        {
            return false;
        }

        return TryBuildDirectReferenceTextPayload(
            row.RowId,
            row.Name.ExtractText(),
            row.Description.ExtractText(),
            null,
            null,
            out payload);
    }

    /// <summary>Uses the current source for each missing translated field.</summary>
    /// <param name="card">The current card.</param>
    /// <param name="scope">The current language and engine policy.</param>
    /// <param name="hash">The card source hash.</param>
    /// <param name="complete">Whether all visible fields are translated.</param>
    /// <returns>The overlay block for this card.</returns>
    internal static string BuildTripleTriadCardText(
        ReferenceTextCanonicalPayload card,
        TranslationReuseScope scope,
        out string hash,
        out bool complete)
    {
        hash = card.ComputeSourceContentHash();
        var row = ReferenceTextCacheRegistry.TripleTriadCardTexts.TryFindCanonicalMatch(
            card.ReferenceId, scope, null, hash);
        var hasName = !string.IsNullOrWhiteSpace(row?.TranslatedName);
        var hasDescription = !string.IsNullOrWhiteSpace(row?.TranslatedDescription);
        complete = hasName && (card.Description == null || hasDescription);
        var name = hasName ? row!.TranslatedName! : card.Name;
        var description = hasDescription ? row!.TranslatedDescription : card.Description;
        return card.Description == null ? name : $"{name}\n\n{description}";
    }

    /// <summary>Rechecks the active selection on publication or after the shared retry interval.</summary>
    /// <param name="id">The current item link.</param>
    /// <param name="source">The captured source language.</param>
    /// <returns>The current card text, or null for an unrelated item.</returns>
    internal string? ResolveTripleTriadCardText(uint id, SourceClientLanguage source)
    {
        if (id == 0 || !this.TryCreateCapturedTranslationScope(source, out var scope))
        {
            this.visibleCard = null;
            return null;
        }

        var revision = ReferenceTextCacheRegistry.TripleTriadCardTexts.Revision;
        var now = DateTime.UtcNow;
        if (this.visibleCard is { } current && current.Id == id &&
            current.Scope == scope && current.Revision == revision && now < current.RetryAt)
        {
            return current.Text;
        }

        if (!TryBuildTripleTriadCardPayload(id, out var card))
        {
            this.visibleCard = null;
            return null;
        }

        var text = BuildTripleTriadCardText(card, scope, out var hash, out var complete);
        this.visibleCard = (id, scope, revision, text, complete ? DateTime.MaxValue : now + StructuredTooltipOnDemandPrefetchCooldown);
        if (!complete && this.ShouldPrefetchStructuredTooltips() &&
            this.TryAcquireStructuredTooltipOnDemandPrefetchSlot(
                BuildStructuredTooltipOnDemandPrefetchKey(TripleTriadCardPrefetchKey, source, scope, id, 0, hash)) &&
            this.TryResolveReferenceTextPrefetchRegistration(TripleTriadCardPrefetchKey, out var registration))
        {
            this.PrefetchReferenceTextOnDemand(registration, id, source, scope);
        }

        return text;
    }
}
