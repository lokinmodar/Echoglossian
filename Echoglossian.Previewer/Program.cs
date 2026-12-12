// <copyright file="Program.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Bindings.ImGui;

using Echoglossian.EFCoreSqlite;
using Echoglossian.LanguagesHandling;
using Echoglossian.Mock.Hosting;
using Echoglossian.PluginUI;
using Echoglossian.Previewer.Configuration;
using Echoglossian.Previewer.Fonts;
using Echoglossian.Previewer.Hosting;
using Echoglossian.Previewer.PluginWindows;
using Echoglossian.Previewer.Scenarios;
using Echoglossian.Previewer.Screenshots;
using Echoglossian.Previewer.Session;
using Echoglossian.Previewer.UI;
using Echoglossian.UIOverlays.TextPresentation;
using Echoglossian.UIOverlays.TranslationOverlay;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Newtonsoft.Json;

using System.Drawing;
using System.Numerics;

namespace Echoglossian.Previewer;

/// <summary>
///     Provides the standalone previewer process entry point.
/// </summary>
internal static class Program
{
    /// <summary>
    ///     Runs the requested standalone previewer command.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>A process exit code.</returns>
    internal static int Main(string[] args)
    {
        try
        {
            var commandLine = PreviewCommandLine.Parse(args);

            if (commandLine.BindingSmoke)
            {
                RunBindingSmoke();
            }

            if (commandLine.HostSmoke)
            {
                RunHostSmoke();
            }

            if (!string.IsNullOrWhiteSpace(commandLine.ScreenshotMode))
            {
                RunScreenshotExport(commandLine);
            }
            else if (!commandLine.BindingSmoke && !commandLine.HostSmoke)
            {
                RunInteractivePreviewAsync(commandLine).GetAwaiter().GetResult();
            }

            return 0;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>
    ///     Creates and destroys an ImGui context through the installed Dalamud
    ///     native binding.
    /// </summary>
    private static void RunBindingSmoke()
    {
        var context = ImGui.CreateContext();

        try
        {
            Console.WriteLine($"Dalamud ImGui binding OK: {ImGui.GetVersion()}");
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    /// <summary>
    ///     Creates a standalone host and presents one ImGui frame.
    /// </summary>
    private static void RunHostSmoke()
    {
        using PreviewHost host = new(
            new PreviewHostOptions
            {
                Width = 640,
                Height = 360,
                Title = "Echoglossian Preview Host Smoke",
                StartHidden = true,
            });

        host.RunFrame(
            static () => ImGui.TextUnformatted("Echoglossian preview host"));
    }

    /// <summary>
    ///     Runs the interactive preview shell.
    /// </summary>
    /// <param name="commandLine">The parsed command line.</param>
    private static async Task RunInteractivePreviewAsync(PreviewCommandLine commandLine)
    {
        using var session = PreviewSessionLoader.Load(
            new PreviewSessionSourceOptions(
                commandLine.ConfigPath,
                commandLine.DatabasePath,
                commandLine.OutputDirectory));
        var sourceConfiguration = session.Configuration;
        var editableConfiguration = session.EditableConfiguration;
        var scenario = PreviewScenarioCatalog.ResolveScenario(commandLine.Scenario);
        var viewport = PreviewScenarioCatalog.ResolveViewport(
            commandLine.ViewportWidth,
            commandLine.ViewportHeight);
        var (languages, selectedLanguage) = InitializePreviewLanguageRuntime(
            editableConfiguration);

        Echoglossian.SelectedLanguage = selectedLanguage;
        var fontAssetDiagnostics = PreviewFontCatalog.InitializePreviewAssets(
            selectedLanguage,
            editableConfiguration);
        var fontSelection = PreviewFontCatalog.Resolve(
            selectedLanguage,
            editableConfiguration.FontSize);

        using PreviewHost host = new(
            new PreviewHostOptions
            {
                Width = 1400,
                Height = 900,
                Title = "Echoglossian Overlay Previewer",
            });
        var fontRuntime = new PreviewFontRuntime(
            fontSelection,
            scenario.Title,
            scenario.TranslatedText,
            host.RecreateFontDeviceTexture);
        using var composition = new PreviewOverlayRendererFactory(host).Create(
            editableConfiguration,
            fontRuntime,
            fontSelection);
        using var configSaveScope = PushPreviewConfigSaveScope(session.ClonedConfigPath);
        var interactiveOutputDirectory = ResolveOutputDirectory(commandLine.OutputDirectory);
        var requestedPluginWindowBackendMode = commandLine.PluginWindowBackendMode;
        var restartRequested = false;
        do
        {
            restartRequested = false;
            var backendCreation = await CreatePluginWindowPreviewBackendAsync(
                requestedPluginWindowBackendMode,
                editableConfiguration,
                languages,
                session);
            using var pluginWindowBackend = backendCreation.Backend;
            using var shell = new PreviewShell(
                sourceConfiguration,
                editableConfiguration,
                fontSelection,
                session.Diagnostics.Concat(fontAssetDiagnostics).ToArray(),
                composition.Renderer,
                pluginWindowBackend,
                scenario,
                viewport);
            shell.SetPluginWindowBackendStatus(backendCreation.Status);
            host.Run(
                () =>
                {
                    composition.BeginDrawFrame();
                    shell.Draw();
                },
                () =>
                {
                    if (!shell.TryConsumeScreenshotRequest(
                        interactiveOutputDirectory,
                        out var request))
                    {
                        return;
                    }

                    var outputPath = Path.Combine(
                        request.OutputDirectory,
                        ScreenshotFileName.CreatePngName(
                            request.Mode,
                            request.Scenario.Key,
                            request.Viewport,
                            request.CaptureTarget));
                    try
                    {
                        var crop = CalculateInteractiveCrop(
                            request,
                            shell.LastRenderResult,
                            pluginWindowBackend,
                            ImGui.GetIO().DisplaySize,
                            host.FramebufferSize);

                        CaptureInteractiveScreenshot(
                            outputPath,
                            temporaryOutputPath => host.CapturePng(
                                temporaryOutputPath,
                                crop));
                        shell.SetLastScreenshotPath(outputPath);
                    }
                    catch (Exception exception) when (
                        IsExpectedInteractiveScreenshotFailure(exception))
                    {
                        HandleInteractiveScreenshotFailure(
                            request.CaptureTarget,
                            outputPath,
                            exception,
                            shell.SetLastScreenshotFailure);
                    }
                },
                () =>
                {
                    if (!shell.TryConsumePluginWindowBackendRestartRequest(
                        out var restartMode))
                    {
                        return true;
                    }

                    requestedPluginWindowBackendMode = restartMode;
                    restartRequested = true;
                    return false;
                });
        }
        while (restartRequested);
    }

    /// <summary>
    ///     Runs hidden deterministic screenshot export.
    /// </summary>
    /// <param name="commandLine">The parsed command line.</param>
    private static void RunScreenshotExport(PreviewCommandLine commandLine)
    {
        using var session = PreviewSessionLoader.Load(
            new PreviewSessionSourceOptions(
                commandLine.ConfigPath,
                commandLine.DatabasePath,
                commandLine.OutputDirectory));
        var sourceConfiguration = session.Configuration;
        var editableConfiguration = session.EditableConfiguration;
        if (commandLine.CaptureTarget is { } target && PreviewPluginWindowHost.IsPluginWindowTarget(target))
        {
            PluginCultureLocaleHelper.ApplyCulture(
                editableConfiguration.DefaultPluginCulture,
                PluginCultureLocaleHelper.GetWindowsDisplayLanguage);
        }

        var (languages, selectedLanguage) = InitializePreviewLanguageRuntime(
            editableConfiguration);
        Echoglossian.SelectedLanguage = selectedLanguage;
        var fontAssetDiagnostics = PreviewFontCatalog.InitializePreviewAssets(
            selectedLanguage,
            editableConfiguration);
        foreach (var diagnostic in fontAssetDiagnostics)
        {
            Console.Error.WriteLine(diagnostic);
        }

        var fontSelection = PreviewFontCatalog.Resolve(
            selectedLanguage,
            editableConfiguration.FontSize);
        var outputDirectory = ResolveOutputDirectory(commandLine.OutputDirectory);
        var mode = ParseScreenshotMode(commandLine.ScreenshotMode);
        var requestedViewport = PreviewScenarioCatalog.ResolveViewport(
            commandLine.ViewportWidth,
            commandLine.ViewportHeight);
        var scenarios = mode == ScreenshotMode.Batch
            ? PreviewScenarioCatalog.Defaults
            : [PreviewScenarioCatalog.ResolveScenario(commandLine.Scenario)];
        var viewports = mode == ScreenshotMode.Batch &&
            commandLine.ViewportWidth is null &&
            commandLine.ViewportHeight is null
            ? PreviewScenarioCatalog.ViewportPresets
            : [requestedViewport];
        var requests = new List<ScreenshotRequest>();
        foreach (var viewport in viewports)
        {
            foreach (var scenario in scenarios)
            {
                requests.Add(new ScreenshotRequest(
                    mode,
                    scenario,
                    viewport,
                    outputDirectory,
                    commandLine.CaptureTarget ?? GetCaptureTarget(mode)));
            }
        }

        using var configSaveScope = PushPreviewConfigSaveScope(session.ClonedConfigPath);
        IPluginWindowPreviewBackend? pluginWindowBackend = null;
        var runner = new BatchScreenshotRunner(
            sourceConfiguration,
            editableConfiguration,
            fontSelection,
            () =>
            {
                pluginWindowBackend = CreatePluginWindowPreviewBackendAsync(
                    commandLine.PluginWindowBackendMode,
                    editableConfiguration,
                    languages,
                    session,
                    commandLine.ConfigPage).GetAwaiter().GetResult().Backend;
                return pluginWindowBackend;
            });
        runner.Run(requests);
        if (pluginWindowBackend?.Status is { FallbackReason: not null } backendStatus)
        {
            Console.WriteLine(
                $"Plugin window backend: requested={backendStatus.RequestedMode}, " +
                $"effective={backendStatus.EffectiveMode}. Fallback: {backendStatus.FallbackReason}");
        }

        Console.WriteLine($"Wrote {requests.Count} screenshot(s) to {outputDirectory}");
    }

    private static string ResolveOutputDirectory(string? outputDirectory)
    {
        return string.IsNullOrWhiteSpace(outputDirectory)
            ? ScreenshotFileName.CreateDefaultOutputDirectory(DateTimeOffset.UtcNow)
            : outputDirectory;
    }

    /// <summary>
    /// Creates a context over the preview-owned database snapshot.
    /// </summary>
    /// <param name="databasePath">The optional snapshot path.</param>
    /// <returns>The snapshot context, or <see langword="null" /> when unavailable.</returns>
    internal static PreviewPluginWindowHost.DatabaseFactory? CreatePreviewDatabaseFactory(string? databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            return null;
        }

        var options = new DbContextOptionsBuilder<EchoglossianDbContext>()
            .UseSqlite(
                new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Pooling = false,
                }.ToString())
            .Options;
        return new PreviewPluginWindowHost.DatabaseFactory(options);
    }

    /// <summary>
    /// Creates real plugin windows over preview-owned configuration and database state.
    /// </summary>
    /// <param name="configuration">The preview-owned editable configuration.</param>
    /// <param name="languages">The available preview languages.</param>
    /// <param name="databasePath">The optional preview database snapshot.</param>
    /// <param name="capturePage">The optional config page to select for a capture.</param>
    /// <returns>The standalone plugin-window preview backend.</returns>
    private static StandalonePluginWindowPreviewBackend CreateStandalonePluginWindowPreviewBackend(
        Config configuration,
        IReadOnlyDictionary<int, LanguageInfo> languages,
        string? databasePath,
        (int Tab, int Surface, int Toast, bool Advanced)? capturePage)
    {
        var configWindowContext = CreatePreviewPluginWindowContext(
            configuration,
            languages);
        return StandalonePluginWindowPreviewBackend.Create(new PreviewPluginWindowHost(
            new PluginConfigWindowRenderer { CapturePage = capturePage },
            configWindowContext,
            CreatePreviewDatabaseFactory(databasePath),
            configuration));
    }

    /// <summary>
    ///     Selects a preview backend using only preview-session-owned state.
    /// </summary>
    /// <param name="requestedMode">The backend mode requested by the operator.</param>
    /// <param name="configuration">The preview-owned editable configuration.</param>
    /// <param name="languages">The available preview languages.</param>
    /// <param name="session">The preview-owned session artifacts.</param>
    /// <param name="capturePage">The optional config page to select for a capture.</param>
    /// <returns>The selected backend and its effective status.</returns>
    private static Task<(IPluginWindowPreviewBackend Backend, PluginWindowBackendStatus Status)>
        CreatePluginWindowPreviewBackendAsync(
            PluginWindowPreviewBackendMode requestedMode,
            Config configuration,
            IReadOnlyDictionary<int, LanguageInfo> languages,
            PreviewSessionArtifacts session,
            (int Tab, int Surface, int Toast, bool Advanced)? capturePage = null)
    {
        return PluginWindowPreviewBackendFactory.CreateAsync(
            requestedMode,
            async () => await CreateDalaMockHostedPluginWindowPreviewBackendAsync(session),
            () => CreateStandalonePluginWindowPreviewBackend(
                configuration,
                languages,
                session.ClonedDatabasePath,
                capturePage));
    }

    /// <summary>
    ///     Starts DalaMock over the preview session for hosted plugin-window rendering.
    /// </summary>
    /// <param name="session">The preview-owned session artifacts.</param>
    /// <returns>The DalaMock-hosted plugin-window backend.</returns>
    private static async Task<DalaMockHostedPluginWindowPreviewBackend>
        CreateDalaMockHostedPluginWindowPreviewBackendAsync(
            PreviewSessionArtifacts session)
    {
        var stateRoot = new DirectoryInfo(session.WorkingDirectory);
        var hostedSession = await HostedPreviewPluginSessionFactory.StartAsync(
            new HostedPreviewPluginOptions(
                stateRoot,
                stateRoot.CreateSubdirectory(".dalamock"),
                new FileInfo(session.ClonedConfigPath),
                session.ClonedDatabasePath,
                CreateWindow: false));

        try
        {
            return new DalaMockHostedPluginWindowPreviewBackend(
                hostedSession);
        }
        catch
        {
            hostedSession.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates config-window dependencies with explicit unavailable preview imagery.
    /// </summary>
    /// <param name="configuration">The preview-owned editable configuration.</param>
    /// <param name="languages">The available preview languages.</param>
    /// <returns>The preview-safe config-window context.</returns>
    internal static PluginConfigWindowContext CreatePreviewPluginWindowContext(
        Config configuration,
        IReadOnlyDictionary<int, LanguageInfo> languages)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(languages);
        return new PluginConfigWindowContext(
            configuration,
            languages,
            default,
            default,
            default,
            static () => { },
            configuration.PluginVersion)
        {
            ImagesAvailable = false,
            RuntimeActionsAvailable = false,
            PushGeneralFont = static () => NoOpDisposable.Instance,
            ApplyLanguageRuntimeChanges = static (_, _) => { },
        };
    }

    /// <summary>
    /// Persists config-window edits only to the preview-owned config clone.
    /// </summary>
    /// <param name="configPath">The preview-owned config path.</param>
    /// <param name="configuration">The edited preview configuration.</param>
    private static void SavePreviewConfiguration(string configPath, Config configuration)
    {
        File.WriteAllText(
            configPath,
            JsonConvert.SerializeObject(configuration, Formatting.Indented));
    }

    internal static Rectangle? CalculateInteractiveSurfaceCrop(
        ScreenshotRequest request,
        TranslationOverlayRenderResult renderResult,
        Vector2 displaySize,
        Vector2 framebufferSize)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(renderResult);
        if (request.Mode != ScreenshotMode.Surface &&
            request.CaptureTarget != PreviewCaptureTarget.OverlaySurface)
        {
            return null;
        }

        if (displaySize.X <= 0f ||
            displaySize.Y <= 0f ||
            framebufferSize.X <= 0f ||
            framebufferSize.Y <= 0f)
        {
            return Rectangle.Empty;
        }

        var displayWidth = checked((int)MathF.Ceiling(displaySize.X));
        var displayHeight = checked((int)MathF.Ceiling(displaySize.Y));
        var framebufferScale = new Vector2(
            framebufferSize.X / displaySize.X,
            framebufferSize.Y / displaySize.Y);
        return VeldridScreenshotCapture.CalculateSurfaceCrop(
            renderResult,
            displayWidth,
            displayHeight,
            request.SurfaceMargin,
            framebufferScale);
    }

    private static ScreenshotMode ParseScreenshotMode(string? value)
    {
        return value switch
        {
            "full" => ScreenshotMode.Full,
            "surface" => ScreenshotMode.Surface,
            "batch" => ScreenshotMode.Batch,
            _ => throw new ArgumentException(
                "Previewer screenshot mode must be full, surface, or batch."),
        };
    }

    /// <summary>
    ///     Resolves preview language metadata without constructing the live plugin.
    /// </summary>
    /// <param name="languageId">The configured language identifier.</param>
    /// <returns>The language metadata used by font and RTL preview paths.</returns>
    internal static LanguageInfo ResolvePreviewLanguage(int languageId)
    {
        var languages = Echoglossian.CreateLanguagesDictionary();
        return ResolvePreviewLanguage(languages, languageId);
    }

    /// <summary>
    /// Resolves preview language metadata from a supplied language dictionary.
    /// </summary>
    /// <param name="languages">The available plugin languages.</param>
    /// <param name="languageId">The configured language identifier.</param>
    /// <returns>The configured or fallback language metadata.</returns>
    internal static LanguageInfo ResolvePreviewLanguage(
        IReadOnlyDictionary<int, LanguageInfo> languages,
        int languageId)
    {
        return ResolvePreviewLanguageEntry(languages, languageId).Value;
    }

    /// <summary>
    /// Resolves preview language metadata and repairs an invalid configured identifier.
    /// </summary>
    /// <param name="languages">The available plugin languages.</param>
    /// <param name="configuration">The preview-owned mutable configuration.</param>
    /// <returns>The configured or fallback language metadata.</returns>
    internal static LanguageInfo NormalizePreviewLanguage(
        IReadOnlyDictionary<int, LanguageInfo> languages,
        Config configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var selectedLanguage = ResolvePreviewLanguageEntry(
            languages,
            configuration.Lang);
        configuration.Lang = selectedLanguage.Key;
        return selectedLanguage.Value;
    }

    /// <summary>
    /// Initializes preview language metadata and configuration flags using the plugin runtime policy.
    /// </summary>
    /// <param name="configuration">The preview-owned mutable configuration.</param>
    /// <returns>The initialized language dictionary and selected language.</returns>
    internal static (Dictionary<int, LanguageInfo> Languages, LanguageInfo SelectedLanguage)
        InitializePreviewLanguageRuntime(Config configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var languages = Echoglossian.CreateLanguagesDictionary();
        LanguageEngineSupport.ApplySupportTo(languages);
        var selectedLanguage = global::Echoglossian.TargetLanguageRuntimeState.Synchronize(
            configuration,
            languages);
        return (languages, selectedLanguage);
    }

    /// <summary>
    /// Determines whether an interactive screenshot exception is expected during capture or output.
    /// </summary>
    /// <param name="exception">The capture exception to classify.</param>
    /// <returns><see langword="true" /> when the failure can be reported without ending the preview session; otherwise, <see langword="false" />.</returns>
    internal static bool IsExpectedInteractiveScreenshotFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception is InvalidOperationException or
            ArgumentException or
            IOException or
            UnauthorizedAccessException or
            System.Runtime.InteropServices.ExternalException or
            Veldrid.VeldridException;
    }

    /// <summary>
    /// Reports an interactive capture failure without interrupting the preview host.
    /// </summary>
    /// <param name="captureTarget">The requested screenshot target.</param>
    /// <param name="outputPath">The requested output path.</param>
    /// <param name="exception">The expected capture exception.</param>
    /// <param name="reportFailure">The status callback used to report the failure.</param>
    internal static void HandleInteractiveScreenshotFailure(
        PreviewCaptureTarget captureTarget,
        string outputPath,
        Exception exception,
        Action<string> reportFailure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(reportFailure);
        reportFailure(CreateScreenshotFailureMessage(captureTarget, outputPath, exception));
    }

    /// <summary>
    /// Captures an interactive screenshot to a private path before replacing
    /// its requested output path.
    /// </summary>
    /// <param name="outputPath">The requested published output path.</param>
    /// <param name="capturePng">Writes the PNG to the supplied private path.</param>
    internal static void CaptureInteractiveScreenshot(
        string outputPath,
        Action<string> capturePng)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(capturePng);

        var temporaryOutputPath = CreateInteractiveTemporaryOutputPath(outputPath);
        try
        {
            capturePng(temporaryOutputPath);
            File.Move(temporaryOutputPath, outputPath, overwrite: true);
        }
        finally
        {
            TryDeleteScreenshotFile(temporaryOutputPath);
        }
    }

    /// <summary>
    /// Removes partial screenshot output and returns contextual capture failure text.
    /// </summary>
    /// <param name="captureTarget">The requested screenshot target.</param>
    /// <param name="outputPath">The requested output path.</param>
    /// <param name="exception">The expected capture exception.</param>
    /// <returns>The contextual failure message.</returns>
    internal static string HandleScreenshotFailure(
        PreviewCaptureTarget captureTarget,
        string outputPath,
        Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(exception);
        TryDeleteScreenshotFile(outputPath);
        return CreateScreenshotFailureMessage(captureTarget, outputPath, exception);
    }

    /// <summary>
    /// Creates contextual screenshot failure text without modifying an output path.
    /// </summary>
    /// <param name="captureTarget">The requested screenshot target.</param>
    /// <param name="outputPath">The requested output path.</param>
    /// <param name="exception">The capture exception.</param>
    /// <returns>The contextual capture failure message.</returns>
    internal static string CreateScreenshotFailureMessage(
        PreviewCaptureTarget captureTarget,
        string outputPath,
        Exception exception)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        ArgumentNullException.ThrowIfNull(exception);
        return $"{captureTarget} capture to {outputPath} failed: {exception.Message}";
    }

    /// <summary>
    /// Deletes partial screenshot output without replacing the original capture failure.
    /// </summary>
    /// <param name="outputPath">The partial output file path.</param>
    private static void TryDeleteScreenshotFile(string outputPath)
    {
        try
        {
            File.Delete(outputPath);
        }
        catch (Exception exception) when (
            exception is IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException)
        {
        }
    }

    /// <summary>
    /// Creates a same-directory private output path for interactive capture.
    /// </summary>
    /// <param name="outputPath">The requested published output path.</param>
    /// <returns>A unique temporary capture path on the same file system.</returns>
    private static string CreateInteractiveTemporaryOutputPath(string outputPath)
    {
        var fullOutputPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullOutputPath) ??
            throw new ArgumentException(
                "Interactive screenshot output path must include a directory.",
                nameof(outputPath));
        var fileName = Path.GetFileNameWithoutExtension(fullOutputPath);
        var extension = Path.GetExtension(fullOutputPath);
        return Path.Combine(
            directory,
            $".{fileName}.{Guid.NewGuid():N}.tmp{extension}");
    }

    /// <summary>
    /// Installs preview-owned configuration persistence for renderer-side saves.
    /// </summary>
    /// <param name="clonedConfigPath">The session-owned configuration clone path.</param>
    /// <returns>The save-scope lifetime.</returns>
    internal static IDisposable PushPreviewConfigSaveScope(string clonedConfigPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clonedConfigPath);
        return PluginConfigSaveScope.Push(
            config => SavePreviewConfiguration(clonedConfigPath, config));
    }

    /// <summary>
    /// Resolves the configured language entry or the deterministic fallback entry.
    /// </summary>
    /// <param name="languages">The available plugin languages.</param>
    /// <param name="languageId">The configured language identifier.</param>
    /// <returns>The configured or fallback language entry.</returns>
    private static KeyValuePair<int, LanguageInfo> ResolvePreviewLanguageEntry(
        IReadOnlyDictionary<int, LanguageInfo> languages,
        int languageId)
    {
        ArgumentNullException.ThrowIfNull(languages);
        if (languages.TryGetValue(languageId, out var language))
        {
            return new KeyValuePair<int, LanguageInfo>(languageId, language);
        }

        if (languages.TryGetValue(28, out var englishLanguage))
        {
            return new KeyValuePair<int, LanguageInfo>(28, englishLanguage);
        }

        KeyValuePair<int, LanguageInfo>? fallbackLanguage = null;
        foreach (var candidate in languages)
        {
            if (fallbackLanguage == null ||
                candidate.Key < fallbackLanguage.Value.Key)
            {
                fallbackLanguage = candidate;
            }
        }

        return fallbackLanguage ?? throw new InvalidOperationException(
            "Preview language dictionary is empty.");
    }

    /// <summary>
    /// Resolves an interactive screenshot crop from its explicit capture target.
    /// </summary>
    /// <param name="request">The interactive screenshot request.</param>
    /// <param name="renderResult">The latest overlay draw result.</param>
    /// <param name="pluginWindowBackend">The plugin-window preview backend.</param>
    /// <param name="displaySize">The logical ImGui display dimensions.</param>
    /// <param name="framebufferSize">The physical framebuffer dimensions.</param>
    /// <returns>The requested crop, or <see langword="null" /> for the full frame.</returns>
    private static Rectangle? CalculateInteractiveCrop(
        ScreenshotRequest request,
        TranslationOverlayRenderResult renderResult,
        IPluginWindowPreviewBackend pluginWindowBackend,
        Vector2 displaySize,
        Vector2 framebufferSize)
    {
        var crop = request.CaptureTarget switch
        {
            PreviewCaptureTarget.OverlaySurface => CalculateInteractiveSurfaceCrop(
                request,
                renderResult,
                displaySize,
                framebufferSize),
            PreviewCaptureTarget.ConfigWindow => CalculateInteractiveWindowCrop(
                pluginWindowBackend.TryGetStableCrop(PreviewCaptureTarget.ConfigWindow),
                displaySize,
                framebufferSize),
            PreviewCaptureTarget.DbManagerWindow => CalculateInteractiveWindowCrop(
                pluginWindowBackend.TryGetStableCrop(PreviewCaptureTarget.DbManagerWindow),
                displaySize,
                framebufferSize),
            PreviewCaptureTarget.TranslatorMetricsWindow => CalculateInteractiveWindowCrop(
                pluginWindowBackend.TryGetStableCrop(PreviewCaptureTarget.TranslatorMetricsWindow),
                displaySize,
                framebufferSize),
            _ => null,
        };

        return PreviewPluginWindowHost.IsPluginWindowTarget(request.CaptureTarget)
            ? BatchScreenshotRunner.RequireWindowCrop(crop, request.CaptureTarget)
            : crop;
    }

    /// <summary>
    /// Converts logical ImGui plugin-window bounds into physical framebuffer pixels.
    /// </summary>
    /// <param name="logicalCrop">The plugin window crop in logical ImGui coordinates.</param>
    /// <param name="displaySize">The logical ImGui display dimensions.</param>
    /// <param name="framebufferSize">The physical framebuffer dimensions.</param>
    /// <returns>The physical crop, or <see langword="null" /> when no window bounds are available.</returns>
    internal static Rectangle? CalculateInteractiveWindowCrop(
        Rectangle? logicalCrop,
        Vector2 displaySize,
        Vector2 framebufferSize)
    {
        if (logicalCrop is not { } crop)
        {
            return null;
        }

        if (displaySize.X <= 0f ||
            displaySize.Y <= 0f ||
            framebufferSize.X <= 0f ||
            framebufferSize.Y <= 0f)
        {
            return Rectangle.Empty;
        }

        var framebufferScale = new Vector2(
            framebufferSize.X / displaySize.X,
            framebufferSize.Y / displaySize.Y);
        return Rectangle.FromLTRB(
            checked((int)MathF.Floor(crop.Left * framebufferScale.X)),
            checked((int)MathF.Floor(crop.Top * framebufferScale.Y)),
            checked((int)MathF.Ceiling(crop.Right * framebufferScale.X)),
            checked((int)MathF.Ceiling(crop.Bottom * framebufferScale.Y)));
    }

    /// <summary>
    /// Maps command-line screenshot modes to their default capture targets.
    /// </summary>
    /// <param name="mode">The selected screenshot mode.</param>
    /// <returns>The matching capture target.</returns>
    private static PreviewCaptureTarget GetCaptureTarget(ScreenshotMode mode)
    {
        return mode == ScreenshotMode.Surface
            ? PreviewCaptureTarget.OverlaySurface
            : PreviewCaptureTarget.FullFrame;
    }

    /// <summary>
    /// Provides a no-op scope when the standalone default font is already active.
    /// </summary>
    private sealed class NoOpDisposable : IDisposable
    {
        /// <summary>Gets the shared no-op scope.</summary>
        internal static NoOpDisposable Instance { get; } = new();

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }
}
