// <copyright file="UiSurfacePersistenceTestScope.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;
using Echoglossian.Cache;
using Echoglossian.DBHelpers;
using Echoglossian.Persistence;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Hosts the production DB-7B UI-surface writer for tests that create an
///     uninitialized plugin instance.
/// </summary>
internal sealed class UiSurfacePersistenceTestScope : IAsyncDisposable
{
    private static readonly FieldInfo WriterField =
        typeof(PluginEntry).GetField(
            "uiSurfacePersistenceWriter",
            BindingFlags.Instance | BindingFlags.NonPublic) ??
        throw new MissingFieldException(
            typeof(PluginEntry).FullName,
            "uiSurfacePersistenceWriter");

    private readonly PersistenceCoordinator coordinator;
    private readonly UiSurfacePersistenceWriter writer;

    private UiSurfacePersistenceTestScope(
        PluginEntry plugin,
        string configDirectory)
    {
        ToastMessageCacheManager.Clear();
        NamePlateCacheManager.Clear();
        ContextMenuTextCacheManager.Clear();
        this.coordinator = new PersistenceCoordinator(
            new EchoglossianDbContextRuntimeFactory(configDirectory));
        this.writer = new UiSurfacePersistenceWriter(this.coordinator);
        WriterField.SetValue(plugin, this.writer);
    }

    /// <summary>Creates a scope backed by the production persistence runtime.</summary>
    /// <param name="plugin">The uninitialized plugin instance under test.</param>
    /// <param name="configDirectory">The temporary database directory.</param>
    /// <returns>The initialized test scope.</returns>
    internal static UiSurfacePersistenceTestScope Create(
        PluginEntry plugin,
        string configDirectory)
    {
        return new UiSurfacePersistenceTestScope(plugin, configDirectory);
    }

    /// <summary>Publishes the committed startup projections.</summary>
    /// <returns>A task completed after all projections publish.</returns>
    internal Task PreloadAsync()
    {
        return this.writer.PreloadAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        this.writer.DisablePublication();
        await this.coordinator.DisposeAsync().ConfigureAwait(false);
        ToastMessageCacheManager.Clear();
        NamePlateCacheManager.Clear();
        ContextMenuTextCacheManager.Clear();
    }
}
