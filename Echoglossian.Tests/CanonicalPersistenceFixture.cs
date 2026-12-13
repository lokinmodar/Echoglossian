// <copyright file="CanonicalPersistenceFixture.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;

using Microsoft.EntityFrameworkCore;

namespace Echoglossian.Tests;

/// <summary>Seeds isolated SQLite fixtures using the same canonical merges as the runtime writer.</summary>
internal static class CanonicalPersistenceFixture
{
    /// <summary>Commits a canonical ActionTooltip seed row.</summary>
    /// <param name="configDirectory">The isolated database directory.</param>
    /// <param name="row">The row to merge.</param>
    /// <returns>The asynchronous seed operation.</returns>
    internal static Task UpsertAsync(string configDirectory, ActionTooltip row) =>
        SaveAsync(configDirectory, context => ActionTooltipPersistenceHelper.UpsertAsync(context, row, CancellationToken.None));

    /// <summary>Commits a canonical ItemTooltip seed row.</summary>
    /// <param name="configDirectory">The isolated database directory.</param>
    /// <param name="row">The row to merge.</param>
    /// <returns>The asynchronous seed operation.</returns>
    internal static Task UpsertAsync(string configDirectory, ItemTooltip row) =>
        SaveAsync(configDirectory, context => ItemTooltipPersistenceHelper.UpsertAsync(context, row, CancellationToken.None));

    /// <summary>Commits a canonical Trait seed row.</summary>
    /// <param name="configDirectory">The isolated database directory.</param>
    /// <param name="row">The row to merge.</param>
    /// <returns>The asynchronous seed operation.</returns>
    internal static Task UpsertAsync(string configDirectory, Trait row) =>
        SaveAsync(configDirectory, context => TraitPersistenceHelper.UpsertAsync(context, row, CancellationToken.None));

    /// <summary>Commits a canonical reference-text seed row.</summary>
    /// <typeparam name="TRow">The concrete reference-text entity.</typeparam>
    /// <param name="configDirectory">The isolated database directory.</param>
    /// <param name="row">The row to merge.</param>
    /// <param name="setSelector">Selects the matching table.</param>
    /// <returns>The asynchronous seed operation.</returns>
    internal static Task UpsertAsync<TRow>(
        string configDirectory,
        TRow row,
        Func<EchoglossianDbContext, DbSet<TRow>> setSelector)
        where TRow : ReferenceTextRowBase =>
        SaveAsync(configDirectory, context => ReferenceTextPersistenceHelper.UpsertReferenceTextAsync(
            context, row, setSelector, CancellationToken.None));

    /// <summary>Runs an isolated fixture merge and commits it before returning.</summary>
    /// <param name="configDirectory">The isolated database directory.</param>
    /// <param name="merge">The canonical merge.</param>
    /// <returns>The asynchronous seed operation.</returns>
    private static async Task SaveAsync(string configDirectory, Func<EchoglossianDbContext, Task> merge)
    {
        await using var context = new EchoglossianDbContext(configDirectory);
        await merge(context);
        await context.SaveChangesAsync();
    }
}
