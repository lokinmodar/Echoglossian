// <copyright file="MapTextPersistenceHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.DBManagerUI;

/// <summary>
///     Builds canonical map-domain rows for shared reference-text persistence.
/// </summary>
internal static class MapTextPersistenceHelper
{
    /// <summary>
    ///     Creates one canonical map-domain row with a typed sheet identity.
    /// </summary>
    /// <param name="sourceKind">The canonical source-sheet family.</param>
    /// <param name="originalLang">The canonical source language.</param>
    /// <param name="translationLang">The requested target language.</param>
    /// <param name="translationEngine">The translation-engine identifier.</param>
    /// <param name="gameVersion">The captured game version.</param>
    /// <param name="originalPayload">The canonical original payload.</param>
    /// <param name="translatedPayload">The translated payload, when complete.</param>
    /// <returns>The canonical map-domain persistence row.</returns>
    internal static MapText CreateCanonicalRow(
        MapTextSourceKind sourceKind,
        string originalLang,
        string translationLang,
        int? translationEngine,
        string? gameVersion,
        ReferenceTextCanonicalPayload originalPayload,
        ReferenceTextCanonicalPayload? translatedPayload = null)
    {
        ArgumentNullException.ThrowIfNull(originalPayload);
        var expectedReferenceKind = sourceKind.ToString();
        if (!Enum.IsDefined(sourceKind) ||
            !string.Equals(
                originalPayload.ReferenceKind,
                expectedReferenceKind,
                StringComparison.Ordinal) ||
            (translatedPayload != null &&
             !string.Equals(
                 translatedPayload.ReferenceKind,
                 expectedReferenceKind,
                 StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "The map payload source kind does not match the row identity.",
                nameof(originalPayload));
        }

        var row = ReferenceTextPersistenceHelper.CreateCanonicalRow<MapText>(
            originalLang,
            translationLang,
            translationEngine,
            gameVersion,
            originalPayload,
            translatedPayload);
        row.SourceKind = sourceKind;
        return row;
    }
}
