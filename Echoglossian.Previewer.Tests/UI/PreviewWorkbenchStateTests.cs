// <copyright file="PreviewWorkbenchStateTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.DBManagerUI;
using Echoglossian.EFCoreSqlite;
using Echoglossian.Helpers;
using Echoglossian.Persistence;
using Echoglossian.Previewer.Scenarios;
using Echoglossian.Previewer.UI;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using System.Drawing;

using Xunit;

namespace Echoglossian.Previewer.Tests.UI;

/// <summary>
/// Covers unified preview workbench state defaults.
/// </summary>
public sealed class PreviewWorkbenchStateTests
{
    /// <summary>
    /// Gets the repository root discovered from the test output directory.
    /// </summary>
    private string RepositoryRoot => FindRepositoryRoot();

    /// <summary>
    /// Ensures the config renderer propagates preview runtime availability to
    /// the missing-assets management warning.
    /// </summary>
    [Fact]
    public void PluginConfigWindowRenderer_PropagatesRuntimeAvailabilityToMissingAssetsWarning()
    {
        var rendererSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "PluginConfigWindowRenderer.cs"));
        var helperSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "Helpers",
            "PluginAssetRequirementUiHelper.cs"));

        Assert.Contains(
            "this.DrawTranslationActivationSection(",
            rendererSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "context.RuntimeActionsAvailable);",
            rendererSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool runtimeActionsAvailable",
            helperSource,
            StringComparison.Ordinal);
        Assert.Contains("ImGui.BeginDisabled(!runtimeActionsAvailable)", helperSource, StringComparison.Ordinal);
        Assert.Contains("Resources.PreviewImageryUnavailableText", helperSource, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures preview runtime availability also reaches translation-engine
    /// and translator-metrics actions that can otherwise contact live
    /// providers or mutate shared glossary state.
    /// </summary>
    [Fact]
    public void PreviewRuntimeAvailability_PropagatesToEngineAndMetricsActions()
    {
        var rendererSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "PluginConfigWindowRenderer.cs"));
        var translationEnginesSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "Tabs",
            "TranslationEnginesTab.cs"));
        var metricsSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "TranslatorMetricsWindow.cs"));
        var previewHostSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "Echoglossian.Previewer",
            "UI",
            "PreviewPluginWindowHost.cs"));

        Assert.Contains(
            "TranslationEnginesTab.Draw(",
            rendererSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "context.RuntimeActionsAvailable);",
            rendererSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "bool runtimeActionsAvailable",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "LiveModelRefreshCoordinator.SuppressRequests()",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "runtimeActionsAvailable: false",
            previewHostSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "Resources.PreviewImageryUnavailableText",
            metricsSource,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures preview runtime suppression does not disable the entire engine
    /// configuration surface while still keeping passive live refresh requests
    /// centrally suppressed.
    /// </summary>
    [Fact]
    public void TranslationEnginesTab_PreviewRuntimeLeavesEngineFieldsEditable()
    {
        var translationEnginesSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "Tabs",
            "TranslationEnginesTab.cs"));

        Assert.Contains(
            "LiveModelRefreshCoordinator.SuppressRequests()",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "if (!runtimeActionsAvailable)" + Environment.NewLine +
            "        {" + Environment.NewLine +
            "            ImGui.BeginDisabled();" + Environment.NewLine +
            "        }",
            translationEnginesSource,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures sensitive provider credential labels are rendered through a
    /// password-masked input path rather than plain text.
    /// </summary>
    [Fact]
    public void FieldValidationHelper_MasksSensitiveCredentialLabels()
    {
        var resolveInputFlags = typeof(FieldValidationHelper).GetMethod(
            "ResolveInputFlags",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(resolveInputFlags);

        var chatGptFlags = resolveInputFlags.Invoke(
            null,
            [global::Echoglossian.Properties.Resources.ChatGptApiKey]);
        var awsSecretFlags = resolveInputFlags.Invoke(
            null,
            [global::Echoglossian.Properties.Resources.AWSSecretKey]);
        var geminiFlags = resolveInputFlags.Invoke(
            null,
            [global::Echoglossian.Properties.Resources.GeminiAPIKey]);
        var optionalApiKeyFlags = resolveInputFlags.Invoke(
            null,
            [global::Echoglossian.Properties.Resources.OptionalApiKeyLabel]);
        var nonSensitiveFlags = resolveInputFlags.Invoke(
            null,
            [global::Echoglossian.Properties.Resources.ModelEndpoint]);
        Assert.NotNull(chatGptFlags);
        Assert.NotNull(awsSecretFlags);
        Assert.NotNull(geminiFlags);
        Assert.NotNull(optionalApiKeyFlags);
        Assert.NotNull(nonSensitiveFlags);

        Assert.Equal("Password", chatGptFlags.ToString());
        Assert.Equal("Password", awsSecretFlags.ToString());
        Assert.Equal("Password", geminiFlags.ToString());
        Assert.Equal("Password", optionalApiKeyFlags.ToString());
        Assert.Equal("None", nonSensitiveFlags.ToString());
    }

    /// <summary>
    /// Ensures the workbench keeps one authoritative scenario owner instead of
    /// retaining a second scenario snapshot that can become stale.
    /// </summary>
    [Fact]
    public void PreviewWorkbenchState_DoesNotExposeDuplicateScenarioState()
    {
        Assert.Null(
            typeof(PreviewWorkbenchState).GetProperty(
                "Scenario",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic));
    }

    /// <summary>
    /// Ensures preview runtime availability reaches engine renderers that own
    /// provider links and explicit live-model refresh actions.
    /// </summary>
    [Fact]
    public void PreviewRuntimeAvailability_PropagatesToEngineRenderers()
    {
        var translationEnginesSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "Tabs",
            "TranslationEnginesTab.cs"));
        var chatGptSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "ChatGptEngineUI.cs"));
        var claudeSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "ClaudeEngineUI.cs"));
        var deepLSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "DeepLEngineUI.cs"));
        var geminiSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "GeminiEngineUI.cs"));
        var deepSeekSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "DeepSeekEngineUI.cs"));
        var lmStudioSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "LmStudioEngineUI.cs"));
        var ollamaSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "OllamaEngineUI.cs"));
        var openRouterSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "EngineConfigUI",
            "OpenRouterEngineUI.cs"));

        Assert.Contains(
            "DrawEngineConfiguration(",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "runtimeActionsAvailable);",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", chatGptSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", claudeSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", deepLSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", geminiSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", deepSeekSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", lmStudioSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", ollamaSource, StringComparison.Ordinal);
        Assert.Contains("bool runtimeActionsAvailable = true", openRouterSource, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures preview mode still lets operators edit the cloned glossary path
    /// while only runtime-owned glossary actions stay disabled.
    /// </summary>
    [Fact]
    public void DialogueGlossaryPath_RemainsEditableWhenRuntimeActionsUnavailable()
    {
        var translationEnginesSource = File.ReadAllText(Path.Combine(
            this.RepositoryRoot,
            "PluginUI",
            "Tabs",
            "TranslationEnginesTab.cs"));

        var pathScope = translationEnginesSource.IndexOf(
            "ImGui.BeginDisabled(!glossaryEnabled);", StringComparison.Ordinal);
        Assert.True(pathScope >= 0);
        var field = translationEnginesSource.IndexOf(
            "ref config.DialogueGlossaryFilePath,", pathScope, StringComparison.Ordinal);
        Assert.True(field > pathScope);
        var endScope = translationEnginesSource.IndexOf(
            "ImGui.EndDisabled();", pathScope, StringComparison.Ordinal);
        Assert.True(endScope > field);
        Assert.Contains(
            "var glossaryActionsAvailable = runtimeActionsAvailable && glossaryEnabled;",
            translationEnginesSource,
            StringComparison.Ordinal);
        Assert.True(translationEnginesSource.IndexOf(
            "ImGui.BeginDisabled(!glossaryActionsAvailable);", StringComparison.Ordinal) > endScope);
    }

    /// <summary>
    /// Ensures a new workbench starts with only the overlay visible.
    /// </summary>
    [Fact]
    public void CreateDefault_EnablesOverlayAndKeepsPluginWindowsClosed()
    {
        var state = PreviewWorkbenchState.CreateDefault(
            PreviewScenarioCatalog.ViewportPresets[1]);

        Assert.True(state.OverlayVisible);
        Assert.False(state.ConfigWindowOpen);
        Assert.False(state.DbManagerWindowOpen);
        Assert.False(state.TranslatorMetricsWindowOpen);
        Assert.Equal(PreviewCaptureTarget.FullFrame, state.CaptureTarget);
    }

    /// <summary>
    /// Ensures preview DB row loads can replace the live notification service.
    /// </summary>
    [Fact]
    public async Task DbEditorWindow_OpenAndSelectTable_UsesHostNotificationAdapter()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<EchoglossianDbContext>()
            .UseSqlite(connection)
            .Options;
        using var dbContext = new EchoglossianDbContext(options);
        dbContext.Database.EnsureCreated();
        await using var persistence = new PersistenceCoordinator(new PreviewPluginWindowHost.DatabaseFactory(options));
        var notificationCount = 0;
        using var window = new DbEditorWindow(
            dbContext.Model,
            persistence,
            _ => notificationCount++);

        window.OpenAndSelectTable("TalkMessage");
        await window.PendingPageLoad.WaitAsync(TimeSpan.FromSeconds(5));
        await window.PresentCompletedOperationsAsync();

        Assert.Equal(1, notificationCount);
    }

    /// <summary>
    /// Ensures a DB window opened by another plugin window is copied back to workbench state.
    /// </summary>
    [Fact]
    public async Task SynchronizeDbManagerState_AfterMetricsOpen_PreservesOpenRequest()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<EchoglossianDbContext>()
            .UseSqlite(connection)
            .Options;
        using var dbContext = new EchoglossianDbContext(options);
        await using var persistence = new PersistenceCoordinator(new PreviewPluginWindowHost.DatabaseFactory(options));
        using var window = new DbEditorWindow(dbContext.Model, persistence, static _ => { })
        {
            IsOpen = true,
        };
        var state = PreviewWorkbenchState.CreateDefault(
            PreviewScenarioCatalog.ViewportPresets[1]);

        PreviewPluginWindowHost.SynchronizeDbManagerState(state, window);

        Assert.True(state.DbManagerWindowOpen);
    }

    /// <summary>
    /// Ensures capture bounds become ready only after consecutive stable frames.
    /// </summary>
    [Fact]
    public void CaptureStabilityTracker_RequiresThreeConsecutiveStableBounds()
    {
        var tracker = new PreviewCaptureStabilityTracker(
            requiredStableFrames: 3,
            maximumObservationFrames: 6);
        var bounds = new Rectangle(20, 30, 900, 800);
        tracker.Begin(PreviewCaptureTarget.ConfigWindow);

        tracker.Observe(PreviewCaptureTarget.ConfigWindow, bounds);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, bounds);

        Assert.False(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out _));

        tracker.Observe(PreviewCaptureTarget.ConfigWindow, bounds);

        Assert.True(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out var stableBounds));
        Assert.Equal(bounds, stableBounds);
    }

    /// <summary>
    /// Ensures changing bounds resets the consecutive-frame stabilization count.
    /// </summary>
    [Fact]
    public void CaptureStabilityTracker_ChangedBounds_ResetsStability()
    {
        var tracker = new PreviewCaptureStabilityTracker(
            requiredStableFrames: 2,
            maximumObservationFrames: 5);
        var firstBounds = new Rectangle(20, 30, 900, 800);
        var changedBounds = new Rectangle(20, 30, 920, 800);
        tracker.Begin(PreviewCaptureTarget.ConfigWindow);

        tracker.Observe(PreviewCaptureTarget.ConfigWindow, firstBounds);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, changedBounds);

        Assert.False(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out _));

        tracker.Observe(PreviewCaptureTarget.ConfigWindow, changedBounds);

        Assert.True(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out var stableBounds));
        Assert.Equal(changedBounds, stableBounds);
    }

    /// <summary>
    /// Ensures repeatedly missing bounds produce an explicit failed capture state.
    /// </summary>
    [Fact]
    public void CaptureStabilityTracker_MissingBounds_ReachesFailureLimit()
    {
        var tracker = new PreviewCaptureStabilityTracker(
            requiredStableFrames: 2,
            maximumObservationFrames: 3);
        tracker.Begin(PreviewCaptureTarget.ConfigWindow);

        tracker.Observe(PreviewCaptureTarget.ConfigWindow, null);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, null);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, null);

        Assert.True(tracker.CaptureFailed);
        Assert.False(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out _));
    }

    /// <summary>
    /// Ensures plugin-window capture accepts only visible windows at their
    /// fixed deterministic dimensions.
    /// </summary>
    [Theory]
    [InlineData(true, 1000, 900, true)]
    [InlineData(false, 1000, 900, false)]
    [InlineData(true, 1000, 24, false)]
    [InlineData(true, 999, 900, false)]
    public void IsCaptureBoundsValid_RequiresVisibleExpectedBounds(
        bool isVisible,
        int width,
        int height,
        bool expected)
    {
        var valid = PreviewPluginWindowHost.IsCaptureBoundsValid(
            PreviewCaptureTarget.ConfigWindow,
            isVisible,
            new Rectangle(0, 0, width, height));

        Assert.Equal(expected, valid);
    }

    /// <summary>
    /// Ensures ending a capture releases layout while retaining completed bounds for consumption.
    /// </summary>
    [Fact]
    public void CaptureStabilityTracker_End_ReleasesLayoutAndRetainsCompletedBounds()
    {
        var tracker = new PreviewCaptureStabilityTracker(
            requiredStableFrames: 2,
            maximumObservationFrames: 3);
        var bounds = new Rectangle(20, 30, 900, 800);
        tracker.Begin(PreviewCaptureTarget.ConfigWindow);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, bounds);
        tracker.Observe(PreviewCaptureTarget.ConfigWindow, bounds);

        tracker.End();

        Assert.Null(tracker.Target);
        Assert.False(tracker.CaptureFailed);
        Assert.True(tracker.TryGetStableBounds(
            PreviewCaptureTarget.ConfigWindow,
            out var completedBounds));
        Assert.Equal(bounds, completedBounds);
    }

    /// <summary>
    /// Ensures language and font changes are identified as requiring a preview restart.
    /// </summary>
    [Theory]
    [InlineData(28, 24, false)]
    [InlineData(2, 24, true)]
    [InlineData(28, 31, true)]
    public void GetRuntimeRestartWarning_ReflectsAppliedRuntimeValues(
        int languageId,
        int fontSize,
        bool warningExpected)
    {
        var configuration = new Config
        {
            Lang = languageId,
            FontSize = fontSize,
        };

        var warning = PreviewShell.GetRuntimeRestartWarning(
            configuration,
            appliedLanguageId: 28,
            appliedFontSize: 24);

        Assert.Equal(warningExpected, warning is not null);
        if (warningExpected)
        {
            Assert.Contains("restart", warning, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Ensures preview config windows explicitly disable unavailable imagery.
    /// </summary>
    [Fact]
    public void CreatePreviewPluginWindowContext_UsesUnavailableImageryState()
    {
        var configuration = new Config { Lang = 28 };
        var languages = global::Echoglossian.Echoglossian.CreateLanguagesDictionary();

        var context = Program.CreatePreviewPluginWindowContext(
            configuration,
            languages);

        Assert.False(context.ImagesAvailable);
        Assert.False(context.RuntimeActionsAvailable);
        Assert.Equal(default, context.LogoTextureHandle);
        Assert.Equal(default, context.PixTextureHandle);
        Assert.Equal(default, context.CryptoTextureHandle);
    }

    /// <summary>
    /// Ensures preview database paths containing semicolons remain a single
    /// SQLite data-source value rather than being interpreted as connection options.
    /// </summary>
    [Fact]
    public void CreatePreviewDatabaseFactory_SemicolonInPath_PreservesFullDataSource()
    {
        const string databasePath = @"C:\preview;session\Echoglossian.db";
        var factory = Program.CreatePreviewDatabaseFactory(databasePath);
        Assert.NotNull(factory);
        using var context = factory.CreateDbContext();
        var builder = new SqliteConnectionStringBuilder(
            context.Database.GetDbConnection().ConnectionString);

        Assert.Equal(databasePath, builder.DataSource);
        Assert.False(builder.Pooling);
    }

    /// <summary>
    /// Finds the repository root by walking upward from the test output
    /// directory until the solution file is found.
    /// </summary>
    /// <returns>The absolute repository-root path.</returns>
    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Echoglossian.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not locate the Echoglossian repository root.");
    }
}
