// <copyright file="MapsConfigTabContractTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Verifies that every MapText-backed consumer has one canonical
///     configuration owner.
/// </summary>
public sealed class MapsConfigTabContractTests
{
    /// <summary>
    ///     Ensures the Maps category inside Whats, Whens and Hows owns Area Map,
    ///     Mini Map, Aethernet Window, Teleport Window and Area Toast settings.
    /// </summary>
    [Fact]
    public void WhatsWhensAndHowsMapsCategory_OwnsEveryMapTextConsumerSetting()
    {
        var root = FindRepositoryRoot();
        var rendererSource = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "PluginConfigWindowRenderer.cs"));
        var mapsSource = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "MapsTab.cs"));

        var overlaySource = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "OverlayTab.cs"));

        Assert.DoesNotContain("Resources.MapsTabTitle", rendererSource, StringComparison.Ordinal);
        Assert.Contains("Resources.MapsTabTitle", overlaySource, StringComparison.Ordinal);
        Assert.Contains("MapsTab.Draw(config)", overlaySource, StringComparison.Ordinal);
        Assert.Contains("config.TranslateAreaMap", mapsSource, StringComparison.Ordinal);
        Assert.Contains("Resources.MapAreaAndMiniMapDescription", mapsSource, StringComparison.Ordinal);
        Assert.Contains("config.TranslateAethernetWindow", mapsSource, StringComparison.Ordinal);
        Assert.Contains("config.TranslateTeleportWindow", mapsSource, StringComparison.Ordinal);
        Assert.Contains("DrawAreaToastSettings(config)", mapsSource, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Ensures map settings are not duplicated in the legacy Quest Windows
    ///     or Toast category selectors.
    /// </summary>
    [Fact]
    public void LegacyTabs_DoNotDuplicateMapConsumerSettings()
    {
        var root = FindRepositoryRoot();
        var questSource = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "QuestWindowsTab.cs"));
        var overlaySource = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "OverlayTab.cs"));
        var toastTabStart = overlaySource.IndexOf(
            "private static readonly string[] ToastOverlayTabs",
            StringComparison.Ordinal);
        var toastTabEnd = overlaySource.IndexOf("};", toastTabStart, StringComparison.Ordinal);
        var toastTabSource = overlaySource[toastTabStart..toastTabEnd];

        Assert.DoesNotContain("TranslateAreaMap", questSource, StringComparison.Ordinal);
        Assert.DoesNotContain("TranslateAethernetWindow", questSource, StringComparison.Ordinal);
        Assert.DoesNotContain("TranslateTeleportWindow", questSource, StringComparison.Ordinal);
        Assert.DoesNotContain("ToastOverlayTabAreaText", toastTabSource, StringComparison.Ordinal);
    }

    /// <summary>Finds the repository root from the test output directory.</summary>
    /// <returns>The repository root directory.</returns>
    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
