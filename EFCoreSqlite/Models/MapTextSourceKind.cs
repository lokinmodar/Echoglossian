// <copyright file="MapTextSourceKind.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.EFCoreSqlite.Models;

/// <summary>
///     Identifies the canonical game sheet that owns one map-domain text row.
/// </summary>
public enum MapTextSourceKind
{
    /// <summary>
    ///     The source is a <c>PlaceName</c> sheet row.
    /// </summary>
    PlaceName = 1,

    /// <summary>
    ///     The source is a <c>Weather</c> sheet row.
    /// </summary>
    Weather = 2,
}
