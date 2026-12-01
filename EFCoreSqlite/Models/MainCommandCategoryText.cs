// <copyright file="MainCommandCategoryText.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.EFCoreSqlite.Models;

/// <summary>
///     Represents one canonical DB-first MainCommandCategory sheet payload.
/// </summary>
[Table("maincommandcategorytexts")]
public sealed class MainCommandCategoryText : ReferenceTextRowBase
{
    /// <summary>
    ///     Gets or sets the MainCommandCategory row identifier.
    /// </summary>
    [NotMapped]
    public uint MainCommandCategoryId
    {
        get => this.ReferenceId;
        set => this.ReferenceId = value;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return
            $"MainCommandCategoryId={this.MainCommandCategoryId}, OriginalName={this.OriginalName}, TranslationLang={this.TranslationLang}, TranslationEngine={this.TranslationEngine}, GameVersion={this.GameVersion}, SourceContentHash={this.SourceContentHash}";
    }
}
