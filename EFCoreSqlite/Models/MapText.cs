// <copyright file="MapText.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.EFCoreSqlite.Models;

/// <summary>
///     Represents one canonical map-domain text resolved from a game sheet.
/// </summary>
[Table("maptexts")]
public sealed class MapText : ReferenceTextRowBase
{
    /// <summary>
    ///     Gets or sets the canonical source-sheet family.
    /// </summary>
    public MapTextSourceKind SourceKind { get; set; }

    /// <summary>
    ///     Gets or sets the canonical PlaceName prepositional form.
    /// </summary>
    public string? OriginalNamePrepositional { get; set; }

    /// <summary>
    ///     Gets or sets the translated PlaceName prepositional form.
    /// </summary>
    public string? TranslatedNamePrepositional { get; set; }

    /// <inheritdoc />
    public override string ToString()
    {
        return
            $"SourceKind={this.SourceKind}, ReferenceId={this.ReferenceId}, OriginalName={this.OriginalName}, OriginalNamePrepositional={this.OriginalNamePrepositional}, TranslationLang={this.TranslationLang}, TranslationEngine={this.TranslationEngine}, GameVersion={this.GameVersion}, SourceContentHash={this.SourceContentHash}";
    }
}
