// <copyright file="ReferenceTextCacheRegistry.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.LocalizationPackages;

using DetailKind = Dalamud.Game.Gui.DetailKind;

namespace Echoglossian.Cache;

/// <summary>
///     Provides the specific reference-text caches used by action-adjacent
///     Excel-sheet families and aggregated text lookup helpers for
///     <c>ActionMenu</c>.
/// </summary>
public static class ReferenceTextCacheRegistry
{
    private static PackageProjection? activePackage;

    /// <summary>Gets one committed projection without changing ordinary text-only lookup indexes.</summary>
    internal static PackageProjection? ActivePackage => Volatile.Read(ref activePackage);

    /// <summary>Publishes the command and category fields as one revision after a successful commit.</summary>
    internal static void PublishPackage(PackageProjection? package)
    {
        if (!ReferenceEquals(Interlocked.Exchange(ref activePackage, package), package))
        {
            MainCommandTexts.NotifyPackageChanged();
            MainCommandCategoryTexts.NotifyPackageChanged();
        }
    }

    /// <summary>
    ///     Gets the combined reference-text cache revision used by aggregated
    ///     runtime lookup snapshots.
    /// </summary>
    public static int Revision
    {
        get
        {
            var hash = new HashCode();
            hash.Add(GeneralActionTexts.Revision);
            hash.Add(BuddyActionTexts.Revision);
            hash.Add(CompanyActionTexts.Revision);
            hash.Add(CraftActionTexts.Revision);
            hash.Add(PetActionTexts.Revision);
            hash.Add(EventActionTexts.Revision);
            hash.Add(BgcArmyActionTexts.Revision);
            hash.Add(AozActionTexts.Revision);
            hash.Add(PvPActionTexts.Revision);
            hash.Add(MountActionTexts.Revision);
            hash.Add(MainCommandTexts.Revision);
            hash.Add(EurekaMagiaActionTexts.Revision);
            return hash.ToHashCode();
        }
    }

    /// <summary>
    ///     Gets the specific GeneralAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<GeneralActionText> GeneralActionTexts { get; } =
        new("GeneralActionCacheManager");

    /// <summary>
    ///     Gets the specific BuddyAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<BuddyActionText> BuddyActionTexts { get; } =
        new("BuddyActionCacheManager");

    /// <summary>
    ///     Gets the specific CompanyAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<CompanyActionText> CompanyActionTexts { get; } =
        new("CompanyActionCacheManager");

    /// <summary>
    ///     Gets the specific CraftAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<CraftActionText> CraftActionTexts { get; } =
        new("CraftActionCacheManager");

    /// <summary>
    ///     Gets the specific PetAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<PetActionText> PetActionTexts { get; } =
        new("PetActionCacheManager");

    /// <summary>
    ///     Gets the specific EventAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<EventActionText> EventActionTexts { get; } =
        new("EventActionCacheManager");

    /// <summary>
    ///     Gets the specific EventItem cache.
    /// </summary>
    public static ReferenceTextCacheStore<EventItemText> EventItemTexts { get; } =
        new("EventItemCacheManager");

    /// <summary>
    ///     Gets the specific BgcArmyAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<BgcArmyActionText> BgcArmyActionTexts { get; } =
        new("BgcArmyActionCacheManager");

    /// <summary>
    ///     Gets the specific AozAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<AozActionText> AozActionTexts { get; } =
        new("AozActionCacheManager");

    /// <summary>
    ///     Gets the specific PvPAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<PvPActionText> PvPActionTexts { get; } =
        new("PvPActionCacheManager");

    /// <summary>
    ///     Gets the specific MountAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<MountActionText> MountActionTexts { get; } =
        new("MountActionCacheManager");

    /// <summary>
    ///     Gets the specific MainCommand sheet cache.
    /// </summary>
    public static ReferenceTextCacheStore<MainCommandText> MainCommandTexts { get; } =
        new("MainCommandCacheManager");

    /// <summary>
    ///     Gets the specific MainCommandCategory sheet cache.
    /// </summary>
    public static ReferenceTextCacheStore<MainCommandCategoryText>
        MainCommandCategoryTexts { get; } =
            new("MainCommandCategoryCacheManager");

    /// <summary>
    ///     Gets the canonical map-domain sheet-text cache.
    /// </summary>
    public static ReferenceTextCacheStore<MapText> MapTexts { get; } =
        new("MapTextCacheManager");

    /// <summary>
    ///     Gets the specific EurekaMagiaAction cache.
    /// </summary>
    public static ReferenceTextCacheStore<EurekaMagiaActionText> EurekaMagiaActionTexts { get; } =
        new("EurekaMagiaActionCacheManager");

    /// <summary>
    ///     Gets the specific DeepDungeonItem cache.
    /// </summary>
    public static ReferenceTextCacheStore<DeepDungeonItemText> DeepDungeonItemTexts { get; } =
        new("DeepDungeonItemCacheManager");

    /// <summary>
    ///     Preloads every specific reference-text cache from SQLite.
    /// </summary>
    /// <param name="context">The startup-owned database context.</param>
    /// <param name="cancellationToken">Cancels startup reads.</param>
    /// <returns>A task completed after the caches have been preloaded.</returns>
    internal static async Task PreloadAllAsync(
        EchoglossianDbContext context,
        CancellationToken cancellationToken)
    {
        await GeneralActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await BuddyActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await CompanyActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await CraftActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await PetActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await EventActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await EventItemTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await BgcArmyActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await AozActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await PvPActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await MountActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await MainCommandTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await MainCommandCategoryTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await MapTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await EurekaMagiaActionTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
        await DeepDungeonItemTexts.PreloadAsync(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Clears every specific reference-text cache.
    /// </summary>
    public static void ClearAll()
    {
        GeneralActionTexts.Clear();
        BuddyActionTexts.Clear();
        CompanyActionTexts.Clear();
        CraftActionTexts.Clear();
        PetActionTexts.Clear();
        EventActionTexts.Clear();
        EventItemTexts.Clear();
        BgcArmyActionTexts.Clear();
        AozActionTexts.Clear();
        PvPActionTexts.Clear();
        MountActionTexts.Clear();
        PublishPackage(null);
        MainCommandTexts.Clear();
        MainCommandCategoryTexts.Clear();
        MapTexts.Clear();
        MapSheetCatalogRegistry.Clear();
        EurekaMagiaActionTexts.Clear();
        DeepDungeonItemTexts.Clear();
    }

    /// <summary>
    ///     Gets one aggregated canonical lookup snapshot across every
    ///     action-adjacent reference-text store used by ActionMenu.
    /// </summary>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <returns>The aggregated lookup snapshot.</returns>
    internal static CanonicalTextLookupSnapshot GetTextLookupSnapshot(
        TranslationReuseScope scope,
        string? gameVersion)
    {
        return CanonicalTextLookupSnapshot.Combine(
            GeneralActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            BuddyActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            CompanyActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            CraftActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            PetActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            EventActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            BgcArmyActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            AozActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            PvPActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            MountActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            MainCommandTexts.GetTextLookupSnapshot(
                scope,
                gameVersion),
            EurekaMagiaActionTexts.GetTextLookupSnapshot(
                scope,
                gameVersion));
    }

    /// <summary>
    ///     Tries to resolve one exact translated text from the specific
    ///     reference-text caches.
    /// </summary>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="originalText">The original text to translate.</param>
    /// <param name="translatedText">The resolved translated text.</param>
    /// <returns>
    ///     <see langword="true" /> when one translated text was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedText(
        TranslationReuseScope scope,
        string? gameVersion,
        string originalText,
        out string translatedText)
    {
        translatedText = string.Empty;

        return GeneralActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               BuddyActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               CompanyActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               CraftActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               PetActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               EventActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               BgcArmyActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               AozActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               PvPActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               MountActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               MainCommandTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText) ||
               EurekaMagiaActionTexts.TryFindTranslatedText(
                   scope,
                   gameVersion,
                   originalText,
                   out translatedText);
    }

    /// <summary>
    ///     Tries to resolve one exact canonical original text from the specific
    ///     reference-text caches.
    /// </summary>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="translatedText">The translated text to reverse.</param>
    /// <param name="originalText">The resolved canonical original text.</param>
    /// <returns>
    ///     <see langword="true" /> when one original text was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindOriginalText(
        TranslationReuseScope scope,
        string? gameVersion,
        string translatedText,
        out string originalText)
    {
        originalText = string.Empty;

        return GeneralActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               BuddyActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               CompanyActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               CraftActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               PetActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               EventActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               BgcArmyActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               AozActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               PvPActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               MountActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               MainCommandTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText) ||
               EurekaMagiaActionTexts.TryFindOriginalText(
                   scope,
                   gameVersion,
                   translatedText,
                   out originalText);
    }

    /// <summary>
    ///     Determines whether one canonical original text already exists in
    ///     the specific reference-text caches.
    /// </summary>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="originalText">The canonical original text to test.</param>
    /// <returns>
    ///     <see langword="true" /> when the original text exists in one of
    ///     the specific reference-text caches; otherwise <see langword="false" />.
    /// </returns>
    public static bool ContainsOriginalText(
        TranslationReuseScope scope,
        string? gameVersion,
        string originalText)
    {
        return GeneralActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               BuddyActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               CompanyActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               CraftActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               PetActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               EventActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               BgcArmyActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               AozActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               PvPActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               MountActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               MainCommandTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText) ||
               EurekaMagiaActionTexts.ContainsOriginalText(
                   scope,
                   gameVersion,
                   originalText);
    }

    /// <summary>
    ///     Tries to resolve one translated action-adjacent reference payload by
    ///     stable identity within the requested sheet family.
    /// </summary>
    /// <param name="actionKind">The hovered action family.</param>
    /// <param name="referenceId">The sheet-row identifier.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when one translated payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedActionIdentityPayload(
        DetailKind actionKind,
        uint referenceId,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();
        if (actionKind is DetailKind.MainCommand or DetailKind.ExtraCommand &&
            ActivePackage?.Find(nameof(MainCommandText), referenceId, scope, gameVersion) is { } command)
        {
            return command.TryResolveCommand(scope, gameVersion, out payload);
        }

        return actionKind switch
        {
            DetailKind.GeneralAction => TryFindTranslatedIdentityPayload(
                GeneralActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.BuddyAction or DetailKind.Companion or DetailKind.BuddyOrder =>
                TryFindTranslatedIdentityPayload(
                    BuddyActionTexts,
                    referenceId,
                    scope,
                    gameVersion,
                    out payload),
            DetailKind.CompanyAction => TryFindTranslatedIdentityPayload(
                CompanyActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.CraftingAction => TryFindTranslatedIdentityPayload(
                CraftActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.PetOrder => TryFindTranslatedIdentityPayload(
                PetActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.Mount => TryFindTranslatedIdentityPayload(
                MountActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.BgcArmyAction => TryFindTranslatedIdentityPayload(
                BgcArmyActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.EurekaMagiaAction => TryFindTranslatedIdentityPayload(
                EurekaMagiaActionTexts,
                referenceId,
                scope,
                gameVersion,
                out payload),
            DetailKind.MainCommand or DetailKind.ExtraCommand =>
                TryFindTranslatedIdentityPayload(
                    MainCommandTexts,
                    referenceId,
                    scope,
                    gameVersion,
                    out payload),
            _ => false,
        };
    }

    /// <summary>
    ///     Tries to resolve one translated action-adjacent reference payload
    ///     whose canonical source content exactly matches the active tooltip.
    /// </summary>
    /// <param name="actionKind">The hovered action family.</param>
    /// <param name="originalPayload">The active canonical reference payload.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when an exact canonical payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedActionCanonicalPayload(
        DetailKind actionKind,
        ReferenceTextCanonicalPayload originalPayload,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();
        if (actionKind is DetailKind.MainCommand or DetailKind.ExtraCommand)
        {
            // The MainCommand writer hashes command metadata in addition to visible text.
            var hash = Echoglossian.ComputeMainCommandSourceContentHash(originalPayload);
            if (ActivePackage?.Find(nameof(MainCommandText), originalPayload.ReferenceId, scope, gameVersion, hash) is { } command)
            {
                return command.TryResolveCommand(scope, gameVersion, out payload);
            }

            return TryFindTranslatedCanonicalPayload(MainCommandTexts, originalPayload, scope, gameVersion, out payload, hash);
        }

        return actionKind switch
        {
            DetailKind.GeneralAction => TryFindTranslatedCanonicalPayload(
                GeneralActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.BuddyAction or DetailKind.Companion or DetailKind.BuddyOrder =>
                TryFindTranslatedCanonicalPayload(
                    BuddyActionTexts,
                    originalPayload,
                    scope,
                    gameVersion,
                    out payload),
            DetailKind.CompanyAction => TryFindTranslatedCanonicalPayload(
                CompanyActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.CraftingAction => TryFindTranslatedCanonicalPayload(
                CraftActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.PetOrder => TryFindTranslatedCanonicalPayload(
                PetActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.Mount => TryFindTranslatedCanonicalPayload(
                MountActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.BgcArmyAction => TryFindTranslatedCanonicalPayload(
                BgcArmyActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            DetailKind.EurekaMagiaAction => TryFindTranslatedCanonicalPayload(
                EurekaMagiaActionTexts,
                originalPayload,
                scope,
                gameVersion,
                out payload),
            _ => false,
        };
    }

    /// <summary>
    ///     Tries to resolve one translated action-adjacent reference payload by
    ///     stable identity across all action-adjacent families.
    /// </summary>
    /// <param name="referenceId">The sheet-row identifier.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when one translated payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedActionIdentityPayload(
        uint referenceId,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        return TryFindTranslatedIdentityPayload(
                   GeneralActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   BuddyActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   CompanyActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   CraftActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   PetActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   EventActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   BgcArmyActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   AozActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   PvPActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   MountActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   MainCommandTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   EurekaMagiaActionTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload);
    }

    /// <summary>
    ///     Tries to resolve one translated item-adjacent reference payload by
    ///     stable identity.
    /// </summary>
    /// <param name="referenceId">The sheet-row identifier.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when one translated payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedItemIdentityPayload(
        uint referenceId,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        return TryFindTranslatedIdentityPayload(
                   EventItemTexts,
                   referenceId,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedIdentityPayload(
                   DeepDungeonItemTexts,
                   referenceId,
                   scope,
                   gameVersion,
               out payload);
    }

    /// <summary>
    ///     Tries to resolve one translated item-adjacent reference payload
    ///     whose canonical source content exactly matches the active tooltip.
    /// </summary>
    /// <param name="originalPayload">The active canonical reference payload.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when an exact canonical payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    public static bool TryFindTranslatedItemCanonicalPayload(
        ReferenceTextCanonicalPayload originalPayload,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
    {
        payload = new ReferenceTextCanonicalPayload();

        return TryFindTranslatedCanonicalPayload(
                   EventItemTexts,
                   originalPayload,
                   scope,
                   gameVersion,
                   out payload) ||
               TryFindTranslatedCanonicalPayload(
                   DeepDungeonItemTexts,
                   originalPayload,
                   scope,
                   gameVersion,
                   out payload);
    }

    /// <summary>
    ///     Tries to resolve one translated payload by exact row identity from a
    ///     specific reference-text cache.
    /// </summary>
    /// <typeparam name="TRow">The specific persisted row type.</typeparam>
    /// <param name="cacheStore">The cache store to query.</param>
    /// <param name="referenceId">The sheet-row identifier.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <returns>
    ///     <see langword="true" /> when one translated payload was found;
    ///     otherwise <see langword="false" />.
    /// </returns>
    private static bool TryFindTranslatedIdentityPayload<TRow>(
        ReferenceTextCacheStore<TRow> cacheStore,
        uint referenceId,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload)
        where TRow : ReferenceTextRowBase
    {
        payload = new ReferenceTextCanonicalPayload();

        var row = cacheStore.TryFindIdentityMatch(
            referenceId,
            scope,
            gameVersion);
        if (row == null)
        {
            return false;
        }

        var resolvedPayload = ReferenceTextCanonicalPayload.Deserialize(
            row.CanonicalPayloadAsText);
        if (resolvedPayload == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(row.OriginalName))
        {
            resolvedPayload.Name = row.OriginalName;
        }

        if (!string.IsNullOrWhiteSpace(row.OriginalDescription))
        {
            resolvedPayload.Description = row.OriginalDescription;
        }

        if (!string.IsNullOrWhiteSpace(row.TranslatedName))
        {
            resolvedPayload.TranslatedName = row.TranslatedName;
        }

        if (!string.IsNullOrWhiteSpace(row.TranslatedDescription))
        {
            resolvedPayload.TranslatedDescription = row.TranslatedDescription;
        }

        if (string.IsNullOrWhiteSpace(resolvedPayload.TranslatedName) ||
            (!string.IsNullOrWhiteSpace(resolvedPayload.Description) &&
             string.IsNullOrWhiteSpace(
                 resolvedPayload.TranslatedDescription)))
        {
            return false;
        }

        payload = resolvedPayload;
        return true;
    }

    /// <summary>
    ///     Tries to resolve one translated payload by exact canonical source
    ///     content from a specific reference-text cache.
    /// </summary>
    /// <typeparam name="TRow">The specific persisted row type.</typeparam>
    /// <param name="cacheStore">The cache store to query.</param>
    /// <param name="originalPayload">The active canonical source payload.</param>
    /// <param name="scope">The required translation reuse scope.</param>
    /// <param name="gameVersion">The current game version.</param>
    /// <param name="payload">The translated payload, if any.</param>
    /// <param name="sourceHash">A family-specific source hash when its writer uses a specialized contract.</param>
    /// <returns>
    ///     <see langword="true" /> when a complete exact canonical payload was
    ///     found; otherwise <see langword="false" />.
    /// </returns>
    private static bool TryFindTranslatedCanonicalPayload<TRow>(
        ReferenceTextCacheStore<TRow> cacheStore,
        ReferenceTextCanonicalPayload originalPayload,
        TranslationReuseScope scope,
        string? gameVersion,
        out ReferenceTextCanonicalPayload payload,
        string? sourceHash = null)
        where TRow : ReferenceTextRowBase
    {
        payload = new ReferenceTextCanonicalPayload();

        var row = cacheStore.TryFindCanonicalMatch(
            originalPayload.ReferenceId,
            scope,
            gameVersion,
            sourceHash ?? originalPayload.ComputeSourceContentHash());
        if (row == null)
        {
            return false;
        }

        var resolvedPayload = ReferenceTextCanonicalPayload.Deserialize(
            row.CanonicalPayloadAsText);
        if (resolvedPayload == null)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(row.OriginalName))
        {
            resolvedPayload.Name = row.OriginalName;
        }

        if (!string.IsNullOrWhiteSpace(row.OriginalDescription))
        {
            resolvedPayload.Description = row.OriginalDescription;
        }

        if (!string.IsNullOrWhiteSpace(row.TranslatedName))
        {
            resolvedPayload.TranslatedName = row.TranslatedName;
        }

        if (!string.IsNullOrWhiteSpace(row.TranslatedDescription))
        {
            resolvedPayload.TranslatedDescription = row.TranslatedDescription;
        }

        if (string.IsNullOrWhiteSpace(resolvedPayload.TranslatedName) ||
            (!string.IsNullOrWhiteSpace(resolvedPayload.Description) &&
             string.IsNullOrWhiteSpace(
                 resolvedPayload.TranslatedDescription)))
        {
            return false;
        }

        payload = resolvedPayload;
        return true;
    }

}
