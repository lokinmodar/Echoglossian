// <copyright file="OverlayTabTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI;
using Echoglossian.PluginUI.Tabs;
using System.Numerics;
using System.IO;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers UI identity helpers used by the overlay configuration tab.
/// </summary>
public sealed class OverlayTabTests
{
    /// <summary>Verifies that a missing image needs no active ImGui context.</summary>
    [Fact]
    public void DrawTooltip_MissingImage_SkipsImGui()
    {
        ConfigurationExamples.DrawTooltip(null);
    }

    /// <summary>Checks the example width limit, proportions and empty dimensions.</summary>
    [Theory]
    [InlineData(408, 135, 408, 135)]
    [InlineData(480, 160, 480, 160)]
    [InlineData(960, 240, 480, 120)]
    [InlineData(0, 135, 0, 0)]
    [InlineData(408, 0, 0, 0)]
    public void Fit_PreservesAspectRatioWithoutEnlarging(
        int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.Equal(
            new Vector2(expectedWidth, expectedHeight),
            ConfigurationExamples.Fit(new Vector2(width, height)));
    }

    /// <summary>
    ///     Ensures placement buckets use distinct ImGui IDs even when their
    ///     nested controls share the same visible labels.
    /// </summary>
    [Fact]
    public void BuildToastPlacementBucketId_ReturnsDistinctIdsForEachPlacement()
    {
        var ids = new string[]
        {
            OverlayTab.BuildToastPlacementBucketId("Top"),
            OverlayTab.BuildToastPlacementBucketId("Bottom"),
            OverlayTab.BuildToastPlacementBucketId("Left"),
            OverlayTab.BuildToastPlacementBucketId("Centre"),
            OverlayTab.BuildToastPlacementBucketId("Right"),
        };

        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    ///     Ensures ActionDetail and ItemDetail controls are reachable from the
    ///     visible vertical overlay tab list.
    /// </summary>
    [Fact]
    public void OverlayTab_RendersDetailsAndHoverTab()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "OverlayTab.cs"));

        Assert.Contains("Resources.TooltipTabTitle", source);
        Assert.Contains("changed |= TooltipTab.Draw(config);", source);
    }

    /// <summary>
    ///     Ensures the selection-dialog settings remain reachable from the
    ///     visible overlay tab flow.
    /// </summary>
    [Fact]
    public void OverlayTab_RendersSelectionDialogsTab()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
            root.FullName,
            "PluginUI",
            "Tabs",
            "OverlayTab.cs"));

        Assert.Contains("DrawTalkOverlay(config, examples.Talk)", source);
        Assert.Contains("Resources.SelectionDialogsTabTitle", source);
        Assert.Contains("changed |= SelectionDialogsTab.Draw(config, examples);", source);
        Assert.DoesNotContain("Resources.OverlayTabCutSceneSelectStringText", source);
    }

    /// <summary>
    ///     Finds the repository root from the test output directory.
    /// </summary>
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

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }
}
