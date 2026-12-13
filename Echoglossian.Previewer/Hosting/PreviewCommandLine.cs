// <copyright file="PreviewCommandLine.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Previewer.PluginWindows;
using Echoglossian.Previewer.UI;

namespace Echoglossian.Previewer.Hosting;

/// <summary>
///     Represents the stable command-line options accepted by the previewer.
/// </summary>
internal sealed class PreviewCommandLine
{
    /// <summary>
    ///     Gets the requested plugin-window preview backend mode.
    /// </summary>
    internal PluginWindowPreviewBackendMode PluginWindowBackendMode { get; private set; }

    /// <summary>
    ///     Gets a value indicating whether the native ImGui binding probe was
    ///     requested.
    /// </summary>
    internal bool BindingSmoke { get; private set; }

    /// <summary>
    ///     Gets a value indicating whether the future standalone host probe was
    ///     requested.
    /// </summary>
    internal bool HostSmoke { get; private set; }

    /// <summary>
    ///     Gets the absolute or relative configuration JSON path.
    /// </summary>
    internal string? ConfigPath { get; private set; }

    /// <summary>
    ///     Gets the absolute or relative source database path.
    /// </summary>
    internal string? DatabasePath { get; private set; }

    /// <summary>
    ///     Gets the requested overlay surface key.
    /// </summary>
    internal string? Scenario { get; private set; }

    /// <summary>
    ///     Gets the requested viewport width in pixels.
    /// </summary>
    internal int? ViewportWidth { get; private set; }

    /// <summary>
    ///     Gets the requested viewport height in pixels.
    /// </summary>
    internal int? ViewportHeight { get; private set; }

    /// <summary>
    ///     Gets the requested screenshot mode.
    /// </summary>
    internal string? ScreenshotMode { get; private set; }

    /// <summary>
    ///     Gets the requested plugin-window screenshot target.
    /// </summary>
    internal PreviewCaptureTarget? CaptureTarget { get; private set; }

    /// <summary>Gets the optional config window page to select for a capture.</summary>
    internal (int Tab, int Surface, int Toast, bool Advanced)? ConfigPage { get; private set; }

    /// <summary>
    ///     Gets the requested screenshot output directory.
    /// </summary>
    internal string? OutputDirectory { get; private set; }

    /// <summary>
    ///     Parses the supported previewer command-line arguments.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <returns>The parsed command-line options.</returns>
    /// <exception cref="ArgumentException">
    ///     Thrown when an argument is unknown or malformed.
    /// </exception>
    internal static PreviewCommandLine Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var commandLine = new PreviewCommandLine();

        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--binding-smoke":
                    commandLine.BindingSmoke = SetFlag(
                        commandLine.BindingSmoke,
                        "--binding-smoke");
                    break;
                case "--host-smoke":
                    commandLine.HostSmoke = SetFlag(
                        commandLine.HostSmoke,
                        "--host-smoke");
                    break;
                case "--config":
                    commandLine.ConfigPath = GetValue(args, ref index, "--config");
                    break;
                case "--db":
                    commandLine.DatabasePath = GetValue(args, ref index, "--db");
                    break;
                case "--scenario":
                    commandLine.Scenario = GetValue(args, ref index, "--scenario");
                    break;
                case "--viewport":
                    var viewport = ParseViewport(
                        GetValue(args, ref index, "--viewport"));
                    commandLine.ViewportWidth = viewport.Width;
                    commandLine.ViewportHeight = viewport.Height;
                    break;
                case "--screenshot":
                    commandLine.ScreenshotMode = ParseScreenshotMode(
                        GetValue(args, ref index, "--screenshot"));
                    break;
                case "--capture-target":
                    commandLine.CaptureTarget = ParseCaptureTarget(
                        GetValue(args, ref index, "--capture-target"));
                    break;
                case "--config-page":
                    commandLine.ConfigPage = ParseConfigPage(
                        GetValue(args, ref index, "--config-page"));
                    break;
                case "--output":
                    commandLine.OutputDirectory = GetValue(args, ref index, "--output");
                    break;
                case "--plugin-window-backend":
                    commandLine.PluginWindowBackendMode = ParsePluginWindowBackendMode(
                        GetValue(args, ref index, "--plugin-window-backend"));
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown previewer argument: {args[index]}");
            }
        }

        if (commandLine.CaptureTarget is not null &&
            commandLine.ScreenshotMode != "full")
        {
            throw new ArgumentException(
                "Previewer plugin-window capture targets require --screenshot full.");
        }

        if (commandLine.ConfigPage is not null &&
            (commandLine.CaptureTarget != PreviewCaptureTarget.ConfigWindow ||
             commandLine.PluginWindowBackendMode != PluginWindowPreviewBackendMode.Standalone))
        {
            throw new ArgumentException(
                "--config-page requires --capture-target config-window and --plugin-window-backend standalone.");
        }

        return commandLine;
    }

    /// <summary>Resolves the screenshot page within the configuration window.</summary>
    /// <param name="value">The page slug.</param>
    /// <returns>The config tab, surface page, toast page and advanced setup state.</returns>
    private static (int Tab, int Surface, int Toast, bool Advanced) ParseConfigPage(string value)
    {
        return value switch
        {
            "setup" => (0, 0, 0, false),
            "advanced" => (0, 0, 0, true),
            "talk" => (1, 0, 0, false),
            "battle-talk" => (1, 1, 0, false),
            "toast-general" => (1, 2, 0, false),
            "toast-screen-info" => (1, 2, 1, false),
            "toast-error" => (1, 2, 2, false),
            "toast-class-job" => (1, 2, 3, false),
            "toast-hint" => (1, 2, 4, false),
            "toast-quest" => (1, 2, 5, false),
            "subtitles" => (1, 3, 0, false),
            "mini-talk" => (1, 4, 0, false),
            "journal" => (1, 5, 0, false),
            "quest-windows" => (1, 6, 0, false),
            "maps" => (1, 7, 0, false),
            "selection-dialogs" => (1, 8, 0, false),
            "game-windows" => (1, 9, 0, false),
            "tooltips" => (1, 10, 0, false),
            "nameplates" => (1, 11, 0, false),
            "troubleshooting" => (2, 0, 0, false),
            "about" => (3, 0, 0, false),
            _ => throw new ArgumentException($"Unknown configuration page: {value}"),
        };
    }

    /// <summary>
    ///     Validates and returns a command-line flag value.
    /// </summary>
    /// <param name="currentValue">The current flag value.</param>
    /// <param name="option">The option name.</param>
    /// <returns><see langword="true" /> when the option was not repeated.</returns>
    private static bool SetFlag(bool currentValue, string option)
    {
        if (currentValue)
        {
            throw new ArgumentException($"Previewer argument is repeated: {option}");
        }

        return true;
    }

    /// <summary>
    ///     Reads the required value that immediately follows an option.
    /// </summary>
    /// <param name="args">The command-line arguments.</param>
    /// <param name="index">The index of the current option.</param>
    /// <param name="option">The option name.</param>
    /// <returns>The non-empty option value.</returns>
    private static string GetValue(
        IReadOnlyList<string> args,
        ref int index,
        string option)
    {
        if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            throw new ArgumentException($"Previewer argument requires a value: {option}");
        }

        index++;
        return args[index];
    }

    /// <summary>
    ///     Parses one positive viewport dimension pair.
    /// </summary>
    /// <param name="value">The viewport value in <c>widthxheight</c> form.</param>
    /// <returns>The parsed viewport dimensions.</returns>
    private static (int Width, int Height) ParseViewport(string value)
    {
        var dimensions = value.Split('x', 'X');

        if (dimensions.Length != 2 ||
            !int.TryParse(dimensions[0], out var width) ||
            !int.TryParse(dimensions[1], out var height) ||
            width <= 0 ||
            height <= 0)
        {
            throw new ArgumentException(
                "Previewer viewport must use positive widthxheight dimensions.");
        }

        return (width, height);
    }

    /// <summary>
    ///     Validates the requested screenshot capture mode.
    /// </summary>
    /// <param name="value">The requested screenshot mode.</param>
    /// <returns>The validated screenshot mode.</returns>
    private static string ParseScreenshotMode(string value)
    {
        if (value is "full" or "surface" or "batch")
        {
            return value;
        }

        throw new ArgumentException(
            "Previewer screenshot mode must be full, surface, or batch.");
    }

    /// <summary>
    ///     Validates a deterministic plugin-window capture target.
    /// </summary>
    /// <param name="value">The requested capture target.</param>
    /// <returns>The matching plugin-window target.</returns>
    private static PreviewCaptureTarget ParseCaptureTarget(string value)
    {
        return value switch
        {
            "config-window" => PreviewCaptureTarget.ConfigWindow,
            "db-manager-window" => PreviewCaptureTarget.DbManagerWindow,
            "translator-metrics-window" => PreviewCaptureTarget.TranslatorMetricsWindow,
            _ => throw new ArgumentException(
                "Previewer capture target must be config-window, " +
                "db-manager-window, or translator-metrics-window."),
        };
    }

    /// <summary>
    ///     Parses a requested plugin-window preview backend mode.
    /// </summary>
    /// <param name="rawValue">The raw command-line value.</param>
    /// <returns>The matching backend mode.</returns>
    /// <exception cref="ArgumentException">Thrown when the value is unsupported.</exception>
    internal static PluginWindowPreviewBackendMode ParsePluginWindowBackendMode(string? rawValue)
    {
        return rawValue?.Trim().ToLowerInvariant() switch
        {
            null or "" => PluginWindowPreviewBackendMode.Auto,
            "auto" => PluginWindowPreviewBackendMode.Auto,
            "standalone" => PluginWindowPreviewBackendMode.Standalone,
            "dalamock" => PluginWindowPreviewBackendMode.DalaMockHosted,
            _ => throw new ArgumentException(
                $"Preview plugin window backend '{rawValue}' is invalid. Use auto, standalone, or dalamock."),
        };
    }
}
