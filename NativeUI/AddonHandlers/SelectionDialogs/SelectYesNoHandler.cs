// <copyright file="SelectYesNoHandler.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.SelectionDialogs;

using global::Echoglossian.NativeUI.Helpers;

/// <summary>
///     Handles the generic yes/no dialog runtime.
/// </summary>
public sealed class SelectYesNoHandler : SelectionDialogHandlerBase
{
    private readonly Func<SelectionDialogText, SelectionDialogText?>
        findSelectionDialogText;
    private readonly Func<SelectionDialogText, CancellationToken, Task<SelectionDialogText?>>
        findSelectionDialogTextAsync;
    private readonly Func<SelectionDialogText, CancellationToken, Task<string>>
        insertSelectionDialogTextAsync;

    /// <summary>
    ///     Initializes a new instance of the <see cref="SelectYesNoHandler" />
    ///     class.
    /// </summary>
    public SelectYesNoHandler(
        Config config,
        TranslationService translationService,
        HoverTooltipManager hoverTooltipManager,
        Func<SelectionDialogText, SelectionDialogText?> findSelectionDialogText,
        Func<SelectionDialogText, CancellationToken, Task<SelectionDialogText?>>
            findSelectionDialogTextAsync,
        Func<SelectionDialogText, CancellationToken, Task<string>>
            insertSelectionDialogTextAsync,
        Func<string, string> normalizeReplacementText)
        : base(
            "SelectYesno",
            config,
            translationService,
            hoverTooltipManager,
            () => config.TranslateYesNoScreen,
            () => config.SelectYesNoTranslationDisplayMode,
            normalizeReplacementText)
    {
        this.findSelectionDialogText = findSelectionDialogText;
        this.findSelectionDialogTextAsync = findSelectionDialogTextAsync;
        this.insertSelectionDialogTextAsync = insertSelectionDialogTextAsync;
    }

    /// <inheritdoc />
    protected override bool TryFindStoredTranslation(
        SourceClientLanguage sourceLanguage,
        IReadOnlyList<string> originalTexts,
        out List<string> translatedTexts)
    {
        var lookup = this.BuildSelectionDialogLookup(sourceLanguage, originalTexts);
        var found = lookup != null ? this.findSelectionDialogText(lookup) : null;
        if (found == null || found.TranslatedTexts.Count != originalTexts.Count)
        {
            translatedTexts = [];
            return false;
        }

        translatedTexts = [.. found.TranslatedTexts];
        return true;
    }

    /// <inheritdoc />
    protected override async Task<List<string>?> FindStoredTranslationAsync(
        SourceClientLanguage sourceLanguage,
        IReadOnlyList<string> originalTexts,
        CancellationToken cancellationToken)
    {
        var lookup = this.BuildSelectionDialogLookup(sourceLanguage, originalTexts);
        var found = lookup != null
            ? await this.findSelectionDialogTextAsync(lookup, cancellationToken)
                .ConfigureAwait(false)
            : null;
        return found?.TranslatedTexts.Count == originalTexts.Count
            ? [.. found.TranslatedTexts]
            : null;
    }

    /// <inheritdoc />
    protected override Task<string> PersistTranslationAsync(
        SourceClientLanguage sourceLanguage,
        IReadOnlyList<string> originalTexts,
        IReadOnlyList<string> translatedTexts,
        CancellationToken cancellationToken)
    {
        var row = this.BuildSelectionDialogRow(
            sourceLanguage,
            originalTexts,
            translatedTexts);
        return row == null
            ? Task.FromResult("No data to save.")
            : this.insertSelectionDialogTextAsync(row, cancellationToken);
    }
}
