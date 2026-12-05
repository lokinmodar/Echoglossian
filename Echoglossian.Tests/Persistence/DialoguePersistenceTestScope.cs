// <copyright file="DialoguePersistenceTestScope.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Reflection;

using Dalamud.Game;

using Echoglossian.DBHelpers;
using Echoglossian.LanguagesHandling;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Persistence;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
///     Hosts the production dialogue writer for tests that create an
///     uninitialized plugin instance.
/// </summary>
internal sealed class DialoguePersistenceTestScope : IAsyncDisposable
{
    private static readonly FieldInfo ActiveInstanceField =
        typeof(PluginEntry).GetField(
            "activeInstance",
            BindingFlags.Static | BindingFlags.NonPublic) ??
        throw new MissingFieldException(typeof(PluginEntry).FullName, "activeInstance");

    private static readonly FieldInfo DialogueWriterField =
        typeof(PluginEntry).GetField(
            "dialoguePersistenceWriter",
            BindingFlags.Instance | BindingFlags.NonPublic) ??
        throw new MissingFieldException(
            typeof(PluginEntry).FullName,
            "dialoguePersistenceWriter");

    private readonly PersistenceCoordinator coordinator;
    private readonly DialoguePersistenceWriter writer;
    private readonly QuestPlatePersistenceWriter questWriter;
    private readonly QuestPlateRuntimeCache questCache;
    private readonly object? previousActiveInstance;
    private readonly Dalamud.Plugin.Services.IClientState? previousClientState;
    private readonly Dictionary<int, LanguageInfo>? previousLanguages;
    private readonly bool replacedClientState;
    private readonly bool replacedLanguages;

    /// <summary>Gets the production writer hosted by this test scope.</summary>
    internal DialoguePersistenceWriter Writer => this.writer;

    private DialoguePersistenceTestScope(
        PluginEntry plugin,
        string configDirectory)
    {
        this.coordinator = new PersistenceCoordinator(
            new EchoglossianDbContextRuntimeFactory(configDirectory));
        this.writer = new DialoguePersistenceWriter(this.coordinator);
        DialogueWriterField.SetValue(plugin, this.writer);
        this.questCache = new QuestPlateRuntimeCache();
        this.questWriter = new QuestPlatePersistenceWriter(this.coordinator, this.questCache);
        typeof(PluginEntry).GetField("persistenceCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(plugin, this.coordinator);
        typeof(PluginEntry).GetField("questPlateRuntimeCache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(plugin, this.questCache);
        typeof(PluginEntry).GetField("questPlatePersistenceWriter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(plugin, this.questWriter);
        this.previousActiveInstance = ActiveInstanceField.GetValue(null);
        ActiveInstanceField.SetValue(null, plugin);

        this.previousClientState = PluginEntry.ClientStateInterface;
        this.replacedClientState = this.previousClientState == null;
        if (this.replacedClientState)
        {
            PluginEntry.ClientStateInterface =
                TranslationReuseScopeTests.CreateClientState(ClientLanguage.English);
        }

        this.previousLanguages = PluginEntry.LangDict;
        this.replacedLanguages = this.previousLanguages == null ||
                                 !this.previousLanguages.ContainsKey(28);
        if (this.replacedLanguages)
        {
            PluginEntry.LangDict = new Dictionary<int, LanguageInfo>(this.previousLanguages ?? [])
            {
                [28] = new LanguageInfo(
                    "pt-BR",
                    "Portuguese",
                    string.Empty,
                    string.Empty,
                    []),
            };
        }
    }

    /// <summary>
    ///     Creates a scope backed by the production pooled context factory and
    ///     bounded persistence coordinator.
    /// </summary>
    /// <param name="plugin">The uninitialized plugin instance under test.</param>
    /// <param name="configDirectory">The temporary database directory.</param>
    /// <returns>The initialized persistence scope.</returns>
    internal static DialoguePersistenceTestScope Create(
        PluginEntry plugin,
        string configDirectory)
    {
        return new DialoguePersistenceTestScope(plugin, configDirectory);
    }

    /// <summary>Marks test fixtures seeded outside the runtime writer as changed.</summary>
    internal void InvalidateQuestLookups() => this.questCache.AdvanceGeneration();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        this.writer.DisablePublication();
        this.questWriter.DisablePublication();
        ActiveInstanceField.SetValue(null, this.previousActiveInstance);
        await this.coordinator.DisposeAsync().ConfigureAwait(false);
        if (this.replacedLanguages)
        {
            PluginEntry.LangDict = this.previousLanguages!;
        }

        if (this.replacedClientState)
        {
            PluginEntry.ClientStateInterface = this.previousClientState!;
        }
    }
}
