// <copyright file="PluginStartupSmokeTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginRuntime.Startup;
using Echoglossian.Cache;
using Echoglossian.DBManagerUI;
using Echoglossian.DBHelpers;
using Echoglossian.Persistence;
using Echoglossian.EFCoreSqlite;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Mock.Hosting;
using Echoglossian.Properties;
using Echoglossian.NativeUI.AddonHandlers.Talk;
using Echoglossian.NativeUI.Handlers;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Translators.Capabilities;

using DalaMock.Core.Mocks.DalamudServices;
using DalaMock.Core.Plugin;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Echoglossian.Mock.Tests;

/// <summary>
/// Covers hosted startup, registration, SQLite operations and shutdown. Native
/// game UI behavior requires an in-game test.
/// </summary>
public class PluginStartupSmokeTests
{
    [Fact]
    public void TryReadLauncherGamePath_reads_the_game_path_from_valid_launcher_json()
    {
        var stateRoot = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "Echoglossian.Mock.Tests", Guid.NewGuid().ToString("N")));
        stateRoot.Create();

        try
        {
            var launcherDirectory = stateRoot.CreateSubdirectory("XIVLauncher");
            var launcherConfigPath = Path.Combine(launcherDirectory.FullName, "launcherConfigV3.json");
            const string expectedGamePath = @"D:\Games\Final Fantasy XIV";

            File.WriteAllText(
                launcherConfigPath,
                JsonSerializer.Serialize(new
                {
                    GamePath = expectedGamePath,
                }));

            TestBoot.TryReadLauncherGamePath(launcherConfigPath).Should().Be(expectedGamePath);
        }
        finally
        {
            if (stateRoot.Exists)
            {
                stateRoot.Delete(true);
            }
        }
    }

    [Fact]
    public void TryReadLauncherGamePath_returns_null_for_malformed_launcher_json()
    {
        var stateRoot = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "Echoglossian.Mock.Tests", Guid.NewGuid().ToString("N")));
        stateRoot.Create();

        try
        {
            var launcherDirectory = stateRoot.CreateSubdirectory("XIVLauncher");
            var launcherConfigPath = Path.Combine(launcherDirectory.FullName, "launcherConfigV3.json");

            File.WriteAllText(launcherConfigPath, "{ not-valid-json");

            TestBoot.TryReadLauncherGamePath(launcherConfigPath).Should().BeNull();
        }
        finally
        {
            if (stateRoot.Exists)
            {
                stateRoot.Delete(true);
            }
        }
    }

    [Fact]
    public void StartedPlugin_exposes_deterministic_cleanup()
    {
        typeof(StartedPlugin).GetInterfaces().Should().Contain(typeof(IDisposable));
    }

    [Fact]
    public void StartedPlugin_exposes_rail_owned_host_state_paths()
    {
        typeof(StartedPlugin).GetProperty("PluginSavePath").Should().NotBeNull();
        typeof(StartedPlugin).GetProperty("ConfigPath").Should().NotBeNull();
    }

    /// <summary>Checks that the automatic culture is applied before command registration on a fresh install.</summary>
    /// <param name="displayLanguage">The display language supplied to the startup host.</param>
    /// <param name="title">The expected configuration window title.</param>
    /// <param name="commandHelp">The expected help text stored by the command manager.</param>
    [Theory]
    [InlineData("pt-BR", "Configuração do Echoglossian", "Abre janela de configuração do Echoglossian")]
    [InlineData("fr-FR", "Configuration échoglossienne", "Ouvre la fenêtre de configuration Echoglossian")]
    [InlineData("pt-PT", "Configuração ecoglossiana", "Abre a janela de configuração do Echoglossian")]
    [InlineData("ja-JP", "Echoglossian Configuration", "Opens Echoglossian config window")]
    public async Task StartPluginAsync_LocalizesRegisteredCommandOnFreshInstall(
        string displayLanguage, string title, string commandHelp)
    {
        var previousResourceCulture = Resources.Culture;
        var previousThreadUiCulture = CultureInfo.CurrentUICulture;
        var previousDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;

        try
        {
            using var started = await new TestBoot(null, null, null, displayLanguage).StartPluginAsync();
            var commandManager = Assert.IsType<MockCommandManager>(global::Echoglossian.Echoglossian.CommandManager);
            Assert.Equal(commandHelp, commandManager.Commands["/eglo"].HelpMessage);
            Assert.Equal(title, Resources.ConfigWindowTitle);
            Assert.Equal("en", started.Plugin.LangToTranslateTo);
            Assert.Same(previousThreadUiCulture, CultureInfo.CurrentUICulture);
            Assert.Same(previousDefaultUiCulture, CultureInfo.DefaultThreadCurrentUICulture);

            var configFile = global::Echoglossian.Echoglossian.PluginInterface.ConfigFile;
            await started.Plugin.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configFile.FullName));
            Assert.Equal("auto", config.RootElement.GetProperty(nameof(Config.DefaultPluginCulture)).GetString());
            Assert.Equal(new Config().Lang, config.RootElement.GetProperty(nameof(Config.Lang)).GetInt32());
        }
        finally
        {
            Resources.Culture = previousResourceCulture;
        }
    }

    [Fact]
    public async Task StartPluginAsync_marks_expected_startup_stages()
    {
        using var started = await new TestBoot().StartPluginAsync();

        global::Echoglossian.Echoglossian.PluginInterface.Assembly.Should()
            .BeSameAs(typeof(EchoglossianAsyncPluginAdapter).Assembly);

        var snapshot = started.Plugin.StartupAudit.CaptureSnapshot();

        snapshot.HasStage(PluginStartupStage.CommandHandlersRegistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.PluginUiRegistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.RuntimeServicesBuilt).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.PersistenceCoordinatorStarted).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.RuntimeCachesPreloaded).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.FrameworkUpdateRegistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.AddonHandlersRegistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.OverlaysRegistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.StartupComplete).Should().BeTrue();
    }

    [Fact]
    public async Task StartPluginAsync_initializes_the_llm_capability_cache()
    {
        var stateRoot = new DirectoryInfo(Path.Combine(
            Path.GetTempPath(),
            "Echoglossian.Mock.Tests",
            Guid.NewGuid().ToString("N")));
        var seedDirectory = stateRoot.CreateSubdirectory("seed");
        var seedDatabasePath = Path.Combine(seedDirectory.FullName, "Echoglossian.db");
        using (var seedContext = new EchoglossianDbContext(seedDirectory.FullName))
        {
            seedContext.Database.Migrate();
            seedContext.LlmModelCapabilityRules.Add(
                LlmModelCapabilityRule.CreateExactModel(
                    "ChatGPT",
                    "OpenAI",
                    "https://api.openai.com/v1",
                    "gpt-5.6-terra",
                    LlmCapabilityParameterName.Temperature,
                    LlmCapabilitySupportState.Unsupported,
                    omitWhenDefaultOnly: true,
                    source: "Observed400",
                    reason: "provider rejected non-default temperature"));
            seedContext.SaveChanges();
        }

        try
        {
            using (var seedContext = new EchoglossianDbContext(seedDirectory.FullName))
            {
                seedContext.LlmModelCapabilityRules
                    .Should()
                    .ContainSingle(rule => rule.MatchValue == "gpt-5.6-terra");
            }

            LlmCapabilityCacheManager.Clear();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            await using var session = await HostedPreviewPluginSessionFactory.StartAsync(
                new HostedPreviewPluginOptions(
                    stateRoot,
                    new DirectoryInfo(Path.Combine(stateRoot.FullName, ".dalamock")),
                    new FileInfo(Path.Combine(stateRoot.FullName, "test.json")),
                    seedDatabasePath,
                    CreateWindow: false));
            await LlmCapabilityCacheManager.WaitUntilPreloadedAsync(
                CancellationToken.None);

            using (var context = new EchoglossianDbContext(
                global::Echoglossian.Echoglossian.ConfigDirectory))
            {
                context.LlmModelCapabilityRules
                    .Should()
                    .ContainSingle(rule => rule.MatchValue == "gpt-5.6-terra");
            }

            LlmCapabilityCacheManager.GetRuleDefinitions()
                .Should()
                .ContainSingle(rule => rule.MatchValue == "gpt-5.6-terra");
        }
        finally
        {
            LlmCapabilityCacheManager.Clear();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (stateRoot.Exists)
            {
                stateRoot.Delete(recursive: true);
            }
        }
    }

    /// <summary>Verifies the hosted plugin owns and cancels the DB-4 writer before disposal completes.</summary>
    [Fact]
    public async Task Dispose_cancels_tooltip_writer_and_rejects_new_writes()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var writer = (ActionItemTooltipPersistenceWriter)typeof(global::Echoglossian.Echoglossian)
            .GetField("actionItemTooltipPersistenceWriter", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(started.Plugin)!;
        writer.Should().NotBeNull();
        writer.ShutdownToken.IsCancellationRequested.Should().BeFalse();

        started.Dispose();

        writer.ShutdownToken.IsCancellationRequested.Should().BeTrue();
        var row = new ActionTooltip
        {
            ActionId = 1,
            OriginalLang = "en",
            TranslationLang = "pt",
            TranslationEngine = 0,
            GameVersion = "7.3",
            SourceContentHash = "hosted-lifetime-probe",
        };
        writer.TryPersist(row, out var completion).Should().Be(PersistenceAdmissionStatus.RejectedShutdown);
        (await completion).Status.Should().Be(PersistenceCompletionStatus.Rejected);
    }

    /// <summary>
    ///     Verifies the hosted plugin owns and retires the DB-7A dialogue
    ///     writer before disposal completes.
    /// </summary>
    [Fact]
    public async Task Dispose_cancels_dialogue_writer_and_rejects_new_writes()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var writer = (DialoguePersistenceWriter)typeof(
                global::Echoglossian.Echoglossian)
            .GetField(
                "dialoguePersistenceWriter",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(started.Plugin)!;
        writer.Should().NotBeNull();
        writer.ShutdownToken.IsCancellationRequested.Should().BeFalse();

        started.Dispose();

        writer.ShutdownToken.IsCancellationRequested.Should().BeTrue();
        var row = new TalkMessage(
            senderName: "Hosted speaker",
            originalTalkMessage: "Hosted dialogue",
            originalTalkMessageLang: "en",
            originalSenderNameLang: "en",
            translatedSenderName: "Hosted speaker",
            translatedTalkMessage: "Dialogo hospedado",
            translationLang: "pt",
            translationEngine: 0,
            rtlLangTranslationImageData: null,
            createdDate: DateTime.UtcNow,
            updatedDate: DateTime.UtcNow);
        var result = await writer.PersistAsync(
            row,
            new TranslationReuseScope("en", "pt", 0, false),
            upsert: false,
            cancellationToken: CancellationToken.None);

        result.Status.Should().Be(PersistenceCompletionStatus.Rejected);
    }

    /// <summary>
    ///     Verifies the hosted plugin owns and retires the DB-6 writer before
    ///     disposal completes.
    /// </summary>
    [Fact]
    public async Task Dispose_cancels_string_array_writer_and_rejects_new_writes()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var writer = (StringArrayDataPersistenceWriter)typeof(
                global::Echoglossian.Echoglossian)
            .GetField(
                "stringArrayDataPersistenceWriter",
                BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(started.Plugin)!;
        writer.Should().NotBeNull();
        writer.ShutdownToken.IsCancellationRequested.Should().BeFalse();

        started.Dispose();

        writer.ShutdownToken.IsCancellationRequested.Should().BeTrue();
        var row = new StringArrayDatas(
            "Character",
            0,
            null,
            null,
            "en",
            null,
            "pt",
            null,
            null,
            0,
            "7.3",
            DateTime.UtcNow,
            DateTime.UtcNow)
        {
            ContextKey = "Character:Profile",
            SourceContentHash = "hosted-lifetime-probe",
        };
        writer.TryPersist(row, out var completion).Should()
            .Be(PersistenceAdmissionStatus.RejectedShutdown);
        (await completion).Status.Should().Be(PersistenceCompletionStatus.Rejected);
    }

    /// <summary>Exercises the production ToDo reader and writer under the hosted plugin lifetime.</summary>
    [Fact]
    public async Task Hosted_ToDoReaderAndWriter_RoundTripAndRejectAfterShutdown()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var original = new ToDoText
        {
            AddonName = "ToDo",
            OriginalTextsAsText = """["Hosted objective"]""",
            OriginalLang = "en",
            TranslationLang = "pt-BR",
            TranslationEngine = 0,
            GameVersion = "hosted-db7d",
            SourceContentHash = "hosted-todo",
        };

        var plugin = started.Plugin;
        Assert.Null(await plugin.FindToDoTextAsync(original).WaitAsync(TimeSpan.FromSeconds(5)));

        original.TranslatedTextsAsText = """["Objetivo hospedado"]""";
        var written = await plugin.PersistToDoTextAsync(original).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PersistenceCompletionStatus.Succeeded, written.Status);

        var read = await plugin.FindToDoTextAsync(original).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(read);
        Assert.Equal(original.TranslatedTextsAsText, read.TranslatedTextsAsText);
        Assert.True(read.Id > 0);

        started.Dispose();
        var rejected = await plugin.PersistToDoTextAsync(original).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PersistenceCompletionStatus.Rejected, rejected.Status);
    }

    /// <summary>Checks shutdown stages and the end of an active dialogue timing session.</summary>
    [Fact]
    public async Task Dispose_marks_expected_shutdown_stages()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var commands = Assert.IsType<MockCommandManager>(global::Echoglossian.Echoglossian.CommandManager);
        Assert.Null(DialoguePresentationTiming.Capture(1));
        Assert.True(commands.ProcessCommand("/eglotranslatordebugger"));
        var sample = Assert.IsType<DialoguePresentationTiming>(DialoguePresentationTiming.Capture(1));

        started.Dispose();

        Assert.Null(sample.GetElapsedMilliseconds(1, "published"));
        Assert.Null(DialoguePresentationTiming.Capture(2));
        var snapshot = started.Plugin.StartupAudit.CaptureSnapshot();

        snapshot.HasStage(PluginStartupStage.DisposeStarted).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.PersistenceAdmissionsStopped).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.PluginUiUnregistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.FrameworkUpdateUnregistered).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.RuntimeServicesDisposed).Should().BeTrue();
        snapshot.HasStage(PluginStartupStage.DisposeComplete).Should().BeTrue();
    }

    /// <summary>Verifies unload remains pending until an accepted write has committed.</summary>
    [Fact]
    public async Task DisposeAsync_AwaitsAcceptedWrite()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var plugin = started.Plugin;
        var coordinator = (PersistenceCoordinator)typeof(global::Echoglossian.Echoglossian)
            .GetField("persistenceCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(plugin)!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new PersistenceWriteRequest(
            new PersistenceWorkKey("hosted-shutdown", "await-commit"),
            PersistencePriority.Interactive,
            async (context, token) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                context.Set<TalkMessage>().Add(new TalkMessage(
                    null, "Pending unload", "en", null, null, null, null, null, null, null, null));
                return PersistenceWriteMutation.ChangedResult;
            },
            static () => { });
        coordinator.TryScheduleWrite(request, out var completion)
            .Should().Be(PersistenceAdmissionStatus.Accepted);

        Task? disposal = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            disposal = plugin.DisposeAsync().AsTask();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (!plugin.StartupAudit.CaptureSnapshot().HasStage(PluginStartupStage.PersistenceAdmissionsStopped))
            {
                await Task.Delay(10, deadline.Token);
            }

            disposal.IsCompleted.Should().BeFalse();
            plugin.DisposeAsync().AsTask().Should().BeSameAs(disposal);
        }
        finally
        {
            release.TrySetResult();
            if (disposal is not null)
            {
                await disposal.WaitAsync(TimeSpan.FromSeconds(8));
            }
        }

        (await completion).Status.Should().Be(PersistenceCompletionStatus.Succeeded);
        await using var readContext = new EchoglossianDbContext(global::Echoglossian.Echoglossian.ConfigDirectory);
        (await readContext.Set<TalkMessage>().CountAsync(row => row.OriginalTalkMessage == "Pending unload"))
            .Should().Be(1);
    }

    /// <summary>Exercises admission from inside the owned addon's actual unload callback.</summary>
    [Fact]
    public async Task DisposeAsync_ClosesTranslationAndPersistenceBeforeAddonRestore()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var plugin = started.Plugin;
        var type = typeof(global::Echoglossian.Echoglossian);
        const BindingFlags InstanceField = BindingFlags.Instance | BindingFlags.NonPublic;
        var broker = (QueuedTranslationBroker)type.GetField("queuedTranslationBroker", InstanceField)!
            .GetValue(plugin)!;
        var coordinator = (PersistenceCoordinator)type.GetField("persistenceCoordinator", InstanceField)!
            .GetValue(plugin)!;
        var handlers = (List<(string AddonName, IAddonTranslationHandler Handler)>)type
            .GetField("registeredAddonHandlers", InstanceField)!.GetValue(plugin)!;
        var admissions = new TaskCompletionSource<(QueuedTranslationAdmission, PersistenceAdmissionStatus)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        handlers.Add(("ShutdownProbe", new UnloadProbe(() =>
        {
            var translation = broker.TryQueue(
                "unload-probe", () => Task.FromResult("unexpected"), null, "probe", null);
            var persistence = coordinator.TryScheduleRead(
                new PersistenceWorkKey("shutdown", "unload-probe"),
                PersistencePriority.Interactive,
                static (_, _) => Task.FromResult("unexpected"),
                null,
                out _);
            admissions.TrySetResult((translation, persistence));
        })));

        await plugin.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var result = await admissions.Task.WaitAsync(TimeSpan.FromSeconds(2));
        result.Should().Be((QueuedTranslationAdmission.RejectedShutdown, PersistenceAdmissionStatus.RejectedShutdown));
    }

    /// <summary>Proves a stalled settings flush cannot block the host or overlap the next load.</summary>
    [Fact]
    public async Task DisposeAsync_DeadlineKeepsReloadExcludedUntilBlockedSettingsFlushCompletes()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var plugin = started.Plugin;
        var field = typeof(global::Echoglossian.Echoglossian)
            .GetField("configurationSaveCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = (ConfigurationSaveCoordinator)field.GetValue(plugin)!;
        await original.CompleteAsync();

        var flushEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new ConfigurationSaveCoordinator((_, _) =>
        {
            flushEntered.TrySetResult();
            return finishFlush.Task;
        });
        field.SetValue(plugin, blocked);
        blocked.QueueSave(new Config());

        try
        {
            await flushEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await plugin.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(12));
            plugin.StartupAudit.CaptureSnapshot().HasStage(PluginStartupStage.DisposeComplete).Should().BeFalse();

            using var cancelLoad = new CancellationTokenSource();
            var reload = PluginShutdownGate.EnterAsync(cancelLoad.Token);
            try
            {
                reload.IsCompleted.Should().BeFalse();
            }
            finally
            {
                cancelLoad.Cancel();
                try
                {
                    await reload;
                    PluginShutdownGate.Exit();
                }
                catch (OperationCanceledException) when (cancelLoad.IsCancellationRequested)
                {
                    // A cancelled load never owns the lifetime.
                }
            }

            reload.IsCanceled.Should().BeTrue();
        }
        finally
        {
            finishFlush.TrySetResult();
            await plugin.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            // The timed-out host task has returned already. Wait for the
            // lifetime fence before disposing the mocked host or its files.
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await PluginShutdownGate.EnterAsync(guard.Token);
            PluginShutdownGate.Exit();
        }

        plugin.StartupAudit.CaptureSnapshot().HasStage(PluginStartupStage.DisposeComplete).Should().BeTrue();
    }

    /// <summary>Invokes a test observation exactly when the plugin restores an owned addon.</summary>
    /// <param name="onUnload">The unload observation.</param>
    private sealed class UnloadProbe(Action onUnload) : IAddonTranslationHandler, IPluginUnloadAwareAddonHandler
    {
        /// <inheritdoc />
        public Dictionary<AddonEvent, IAddonLifecycle.AddonEventDelegate> GetEventHandlers() => [];

        /// <inheritdoc />
        public void OnPluginUnload() => onUnload();
    }

    /// <summary>Verifies unloading flushes the last accepted settings snapshot to disk.</summary>
    [Fact]
    public async Task DisposeAsync_FlushesLastConfigurationSnapshot()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var config = new Config { DefaultPluginCulture = "en" };
        var engine = (int)global::Echoglossian.Echoglossian.TransEngines.Ollama;
        var limits = new Translators.DialogueHistoryLimits { MaxPriorTurns = 0, EstimatedTokenBudget = 256 };
        config.SetDialogueHistoryLimits(engine, limits);
        config.SetDialogueMode(engine, Translators.StructuredDialogueMode.PlainText);
        config.ReviewGoogleDialogueWithLlm = true;
        global::Echoglossian.Echoglossian.SaveConfig(config);
        config.DefaultPluginCulture = "pt-BR";
        var chatGpt = LlmCapabilityPolicyService.CreateScope(
            global::Echoglossian.Echoglossian.TransEngines.ChatGPT, "OpenAI", config.ChatGPTBaseUrl, "gpt-6.2-sol");
        var deepSeek = LlmCapabilityPolicyService.CreateScope(
            global::Echoglossian.Echoglossian.TransEngines.DeepSeek, "DeepSeek", config.DeepSeekBaseUrl, "deepseek-v4-pro");
        config.SetReasoningEffort(chatGpt, "low");
        config.SetReasoningEffort(deepSeek, "high");
        global::Echoglossian.Echoglossian.SaveConfig(config);
        // Edits after the last accepted snapshot must not reach disk during shutdown.
        config.SetReasoningEffort(chatGpt, null);
        config.SetReasoningEffort(deepSeek, "none");
        await started.Plugin.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));

        var configFile = global::Echoglossian.Echoglossian.PluginInterface.ConfigFile;
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(configFile.FullName));
        json.RootElement.GetProperty(nameof(Config.DefaultPluginCulture)).GetString()
            .Should().Be("pt-BR");
        var restored = Newtonsoft.Json.JsonConvert.DeserializeObject<Config>(json.RootElement.GetRawText())!;
        restored.GetDialogueHistoryLimits(engine).Should().Be(limits);
        restored.GetDialogueMode(engine).Should().Be(Translators.StructuredDialogueMode.PlainText);
        restored.ReviewGoogleDialogueWithLlm.Should().BeTrue();
        restored.GetSavedReasoningEffort(chatGpt).Should().Be("low");
        restored.GetSavedReasoningEffort(deepSeek).Should().Be("high");
    }

    /// <summary>Exercises editor read, edit and delete requests on the production coordinator.</summary>
    [Fact]
    public async Task Hosted_DbEditor_ReadsAndWritesDetachedRows()
    {
        using var started = await new TestBoot().StartPluginAsync();
        var coordinator = (PersistenceCoordinator)typeof(global::Echoglossian.Echoglossian)
            .GetField("persistenceCoordinator", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(started.Plugin)!;
        await using var context = new EchoglossianDbContext(global::Echoglossian.Echoglossian.ConfigDirectory);
        var row = new TalkMessage(
            null, "Original", "en", null, "Current sender", "Before", "pt-BR", 0, null, null, null);
        context.Set<TalkMessage>().Add(row);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var notifications = new System.Collections.Generic.List<string>();
        using var editor = new DbEditorWindow(
            context.Model,
            coordinator,
            notification => notifications.Add(notification.Content));
        editor.OpenAndSelectTable(nameof(TalkMessage));
        await editor.PendingPageLoad.WaitAsync(TimeSpan.FromSeconds(5));
        await editor.PresentCompletedOperationsAsync();
        notifications.Should().ContainSingle();

        var changes = new System.Collections.Generic.Dictionary<string, object?>
        {
            [nameof(TalkMessage.TranslatedTalkMessage)] = "After",
        };
        editor.OnSaveEdit(row, changes);
        changes[nameof(TalkMessage.TranslatedTalkMessage)] = "Uncaptured edit";
        await editor.PendingWrite.WaitAsync(TimeSpan.FromSeconds(5));
        await editor.PresentCompletedOperationsAsync();
        var updated = await context.Set<TalkMessage>().AsNoTracking().SingleAsync(item => item.Id == row.Id);
        updated.TranslatedTalkMessage.Should().Be("After");
        updated.TranslatedSenderName.Should().Be("Current sender");
        row.TranslatedTalkMessage.Should().Be("Before");

        await editor.PendingPageLoad.WaitAsync(TimeSpan.FromSeconds(5));
        await editor.PresentCompletedOperationsAsync();
        editor.OnDeleteEdit(updated);
        await editor.PendingWrite.WaitAsync(TimeSpan.FromSeconds(5));
        await editor.PresentCompletedOperationsAsync();
        (await context.Set<TalkMessage>().AnyAsync(item => item.Id == row.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task StartPluginAsync_keeps_host_state_out_of_the_test_working_directory()
    {
        using var started = await new TestBoot().StartPluginAsync();

        var workingDirectoryPath = NormalizeDirectoryPath(Environment.CurrentDirectory);
        var stateRootPath = NormalizeDirectoryPath(started.StateRoot.FullName);
        var pluginSavePath = NormalizeDirectoryPath(started.PluginSavePath.FullName);
        var configPath = Path.GetFullPath(started.ConfigPath.FullName);

        stateRootPath.StartsWith(workingDirectoryPath, StringComparison.OrdinalIgnoreCase).Should().BeFalse();
        pluginSavePath.StartsWith(stateRootPath, StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        configPath.StartsWith(stateRootPath, StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        started.PluginSavePath.Exists.Should().BeTrue();
        started.ConfigPath.Directory.Should().NotBeNull();
        NormalizeDirectoryPath(started.ConfigPath.Directory!.FullName)
            .Should()
            .Be(stateRootPath);
    }

    [Fact]
    public async Task StartPluginAsync_cleans_up_host_state_when_start_plugin_throws()
    {
        var stateRoot = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "Echoglossian.Mock.Tests", Guid.NewGuid().ToString("N")));
        Func<Func<Task>, Task> startPluginFailure = _ => throw new InvalidOperationException("synthetic start failure");

        var boot = new TestBoot(
            () => stateRoot,
            startPluginFailure,
            static (_, _, _, _, _) => Task.CompletedTask);

        Func<Task> act = async () => await boot.StartPluginAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("synthetic start failure");
        Directory.Exists(stateRoot.FullName).Should().BeFalse();
    }

    [Fact]
    public async Task StartPluginAsync_cleans_up_host_state_when_post_start_validation_throws()
    {
        var stateRoot = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "Echoglossian.Mock.Tests", Guid.NewGuid().ToString("N")));
        Func<MockContainer, global::Echoglossian.Echoglossian, DirectoryInfo, DirectoryInfo, FileInfo, Task> postStartValidationFailure =
            static (_, _, _, _, _) => throw new InvalidOperationException("synthetic validation failure");

        var boot = new TestBoot(
            () => stateRoot,
            static startPlugin => startPlugin(),
            postStartValidationFailure);

        Func<Task> act = async () => await boot.StartPluginAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("synthetic validation failure");
        Directory.Exists(stateRoot.FullName).Should().BeFalse();
    }

    /// <summary>
    /// Normalizes a directory path to its fully-qualified trailing-separator form.
    /// </summary>
    /// <param name="path">The directory path to normalize.</param>
    /// <returns>The normalized directory path.</returns>
    private static string NormalizeDirectoryPath(string path)
    {
        return Path.GetFullPath(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
    }
}
