// <copyright file="UiSurfacePersistenceOperations.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite.Models;
using Microsoft.EntityFrameworkCore;

namespace Echoglossian.DBHelpers;

/// <summary>
///     Applies retry-safe toast, nameplate, and context-menu mutations in
///     coordinator-leased database contexts.
/// </summary>
internal static class UiSurfacePersistenceOperations
{
    /// <summary>Loads the complete historical toast projection.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The detached toast rows.</returns>
    internal static Task<List<ToastMessage>> LoadToastMessagesAsync(
        EchoglossianDbContext context,
        CancellationToken cancellationToken)
    {
        return context.ToastMessage
            .AsNoTracking()
            .OrderBy(static row => row.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Loads the complete nameplate projection.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The detached nameplate rows.</returns>
    internal static Task<List<NamePlateMessage>> LoadNamePlateMessagesAsync(
        EchoglossianDbContext context,
        CancellationToken cancellationToken)
    {
        return context.NamePlateMessages
            .AsNoTracking()
            .OrderBy(static row => row.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Loads the complete dedicated context-menu projection.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The detached context-menu rows.</returns>
    internal static Task<List<ContextMenuText>> LoadContextMenuTextsAsync(
        EchoglossianDbContext context,
        CancellationToken cancellationToken)
    {
        return context.ContextMenuTexts
            .AsNoTracking()
            .OrderBy(static row => row.Id)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Inserts one toast row when its historical identity is absent.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="row">The detached requested row.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The row to publish and whether persistence changed.</returns>
    internal static async Task<(ToastMessage Row, bool Changed)> UpsertToastAsync(
        EchoglossianDbContext context,
        ToastMessage row,
        CancellationToken cancellationToken)
    {
        var candidates = await context.ToastMessage
            .Where(candidate =>
                candidate.ToastType == row.ToastType &&
                candidate.OriginalToastMessage == row.OriginalToastMessage &&
                candidate.TranslationLang == row.TranslationLang &&
                candidate.TranslationEngine == row.TranslationEngine)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existing = candidates.FirstOrDefault(candidate =>
            RuntimeLanguageHelper.LanguagesMatch(
                candidate.OriginalLang,
                row.OriginalLang));
        if (existing != null)
        {
            return (CloneToast(existing), false);
        }

        var inserted = CloneToast(row);
        context.ToastMessage.Add(inserted);
        return (inserted, true);
    }

    /// <summary>Inserts one nameplate row when its historical identity is absent.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="row">The detached requested row.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The row to publish and whether persistence changed.</returns>
    internal static async Task<(NamePlateMessage Row, bool Changed)> UpsertNamePlateAsync(
        EchoglossianDbContext context,
        NamePlateMessage row,
        CancellationToken cancellationToken)
    {
        var candidates = await context.NamePlateMessages
            .Where(candidate =>
                candidate.NamePlateKind == row.NamePlateKind &&
                candidate.OriginalNamePlateText == row.OriginalNamePlateText &&
                candidate.TranslationLang == row.TranslationLang &&
                candidate.TranslationEngine == row.TranslationEngine)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existing = candidates.FirstOrDefault(candidate =>
            RuntimeLanguageHelper.LanguagesMatch(
                candidate.OriginalLang,
                row.OriginalLang));
        if (existing != null)
        {
            return (CloneNamePlate(existing), false);
        }

        var inserted = CloneNamePlate(row);
        context.NamePlateMessages.Add(inserted);
        return (inserted, true);
    }

    /// <summary>Upserts one dedicated context-menu row.</summary>
    /// <param name="context">The coordinator-leased context.</param>
    /// <param name="row">The detached requested row.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The row to publish and whether persistence changed.</returns>
    internal static async Task<(ContextMenuText Row, bool Changed)> UpsertContextMenuAsync(
        EchoglossianDbContext context,
        ContextMenuText row,
        CancellationToken cancellationToken)
    {
        var candidates = await context.ContextMenuTexts
            .Where(candidate =>
                candidate.AddonName == row.AddonName &&
                candidate.OriginalTextsAsText == row.OriginalTextsAsText &&
                candidate.GameVersion == row.GameVersion &&
                candidate.SourceContentHash == row.SourceContentHash &&
                candidate.TranslationLang == row.TranslationLang &&
                candidate.TranslationEngine == row.TranslationEngine)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var existing = candidates
            .Where(candidate => Echoglossian.LegacyWriteSourceLanguagesMatch(
                candidate.OriginalLang,
                row.OriginalLang))
            .OrderByDescending(static candidate =>
                candidate.UpdatedDate ?? candidate.CreatedDate ?? DateTime.MinValue)
            .ThenByDescending(static candidate => candidate.Id)
            .FirstOrDefault();
        if (existing == null)
        {
            var inserted = CloneContextMenu(row);
            context.ContextMenuTexts.Add(inserted);
            return (inserted, true);
        }

        if (string.Equals(
                existing.TranslatedTextsAsText,
                row.TranslatedTextsAsText,
                StringComparison.Ordinal))
        {
            return (CloneContextMenu(existing), false);
        }

        existing.TranslatedTextsAsText = row.TranslatedTextsAsText;
        existing.UpdatedDate = DateTime.Now;
        return (existing, true);
    }

    /// <summary>Creates a detached toast copy.</summary>
    /// <param name="row">The source row.</param>
    /// <returns>The detached copy.</returns>
    internal static ToastMessage CloneToast(ToastMessage row)
    {
        return new ToastMessage(
            row.ToastType,
            row.OriginalToastMessage,
            row.OriginalLang,
            row.TranslatedToastMessage,
            row.TranslationLang,
            row.TranslationEngine,
            row.CreatedDate,
            row.UpdatedDate)
        {
            Id = row.Id,
            RowVersion = row.RowVersion?.ToArray(),
        };
    }

    /// <summary>Creates a detached nameplate copy.</summary>
    /// <param name="row">The source row.</param>
    /// <returns>The detached copy.</returns>
    internal static NamePlateMessage CloneNamePlate(NamePlateMessage row)
    {
        return new NamePlateMessage(
            row.NamePlateKind,
            row.OriginalNamePlateText,
            row.OriginalLang,
            row.TranslatedNamePlateText,
            row.TranslationLang,
            row.TranslationEngine,
            row.CreatedDate,
            row.UpdatedDate)
        {
            Id = row.Id,
            RowVersion = row.RowVersion?.ToArray(),
        };
    }

    /// <summary>Creates a detached context-menu copy.</summary>
    /// <param name="row">The source row.</param>
    /// <returns>The detached copy.</returns>
    internal static ContextMenuText CloneContextMenu(ContextMenuText row)
    {
        return new ContextMenuText
        {
            Id = row.Id,
            AddonName = row.AddonName,
            OriginalTextsAsText = row.OriginalTextsAsText,
            OriginalLang = row.OriginalLang,
            TranslatedTextsAsText = row.TranslatedTextsAsText,
            TranslationLang = row.TranslationLang,
            TranslationEngine = row.TranslationEngine,
            GameVersion = row.GameVersion,
            SourceContentHash = row.SourceContentHash,
            CreatedDate = row.CreatedDate,
            UpdatedDate = row.UpdatedDate,
            RowVersion = row.RowVersion?.ToArray(),
        };
    }
}
