// <copyright file="LeveLuminaResolver.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Lumina.Excel.Sheets;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>Indexes client-language Leve rows by the two fields visible in the browser.</summary>
internal sealed class LeveLuminaResolver
{
    private readonly Dictionary<(string Name, int Level), uint> ids = new();

    /// <summary>Builds the immutable lookup once, outside the addon callback.</summary>
    internal static LeveLuminaResolver Load(IDataManager manager, ClientLanguage language, CancellationToken token)
    {
        var index = new LeveLuminaResolver();
        foreach (var row in manager.GetExcelSheet<Leve>(language))
        {
            token.ThrowIfCancellationRequested();
            index.Add(row.RowId, row.Name.ExtractText(), row.ClassJobLevel);
        }

        return index;
    }

    /// <summary>Marks ambiguous names at the same level as unsuitable for canonical reuse.</summary>
    internal void Add(uint id, string name, int level)
    {
        if (id == 0 || string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var key = (name.Trim(), level);
        if (!this.ids.TryAdd(key, id) && this.ids[key] != id)
        {
            this.ids[key] = 0;
        }
    }

    /// <summary>Matches the complete title and one level, rejecting ranges and clipped titles.</summary>
    internal bool TryResolve(string title, string levelText, out uint id)
    {
        id = 0;
        var digits = levelText.AsSpan().Trim();
        while (!digits.IsEmpty && !char.IsAsciiDigit(digits[0]))
        {
            digits = digits[1..];
        }

        return int.TryParse(digits, out var level) &&
               this.ids.TryGetValue((title.Trim(), level), out id) && id != 0;
    }
}
