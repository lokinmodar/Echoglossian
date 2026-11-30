// <copyright file="HoverTooltipEntryTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Numerics;

using Echoglossian.NativeUI.Helpers;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
/// Covers reusable render content for generated hover tooltips.
/// </summary>
public sealed class HoverTooltipEntryTests
{
    /// <summary>
    /// Ensures identical registrations retain the same render-content object.
    /// </summary>
    [Fact]
    public void RefreshOrCreate_IdenticalRegistration_ReusesEntry()
    {
        var firstUpdate = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var secondUpdate = firstUpdate.AddSeconds(1);
        var first = CreateEntry(previousEntry: null, firstUpdate);

        var second = CreateEntry(first, secondUpdate);

        Assert.Same(first, second);
        Assert.Equal(secondUpdate, second.LastUpdatedUtc);
    }

    /// <summary>
    /// Ensures geometry changes replace only the entry shell while unchanged
    /// prepared title and body content remain shared.
    /// </summary>
    [Fact]
    public void RefreshOrCreate_GeometryChange_ReusesPreparedText()
    {
        var updatedUtc = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var first = CreateEntry(previousEntry: null, updatedUtc);

        var second = HoverTooltipEntry.RefreshOrCreate(
            first,
            new Vector2(5f, 5f),
            new Vector2(120f, 40f),
            first.Title,
            first.Body,
            first.Enabled,
            first.UseGeneralFont,
            first.DisplaysOriginalSwapText,
            first.RichOriginalBodyCaptureResolved,
            first.RichOriginalBodyPresentation,
            first.Surface,
            first.AnchorKind,
            updatedUtc.AddSeconds(1));

        Assert.NotSame(first, second);
        Assert.Same(first.PreparedTitle, second.PreparedTitle);
        Assert.Same(first.PreparedBody, second.PreparedBody);
    }

    /// <summary>
    /// Ensures wrapping is prepared once into reusable logical lines without
    /// hyphenating long words.
    /// </summary>
    [Fact]
    public void PreparedText_Create_WrapsAndPreSplitsLines()
    {
        var prepared = HoverTooltipPreparedText.Create(
            $"{new string('a', 60)} {new string('b', 30)}\r\nfinal");

        Assert.Equal(3, prepared.Lines.Length);
        Assert.Equal(new string('a', 60), prepared.Lines[0]);
        Assert.Equal(new string('b', 30), prepared.Lines[1]);
        Assert.Equal("final", prepared.Lines[2]);
        Assert.Equal(string.Join('\n', prepared.Lines), prepared.WrappedText);
    }

    /// <summary>
    /// Creates one stable registration for refresh tests.
    /// </summary>
    /// <param name="previousEntry">The previous registration, if any.</param>
    /// <param name="updatedUtc">The requested freshness timestamp.</param>
    /// <returns>The resolved registration entry.</returns>
    private static HoverTooltipEntry CreateEntry(
        HoverTooltipEntry? previousEntry,
        DateTime updatedUtc)
    {
        return HoverTooltipEntry.RefreshOrCreate(
            previousEntry,
            new Vector2(0f, 0f),
            new Vector2(100f, 40f),
            "Quest title",
            "Translated quest objective body",
            enabled: true,
            useGeneralFont: false,
            displaysOriginalSwapText: false,
            richOriginalBodyCaptureResolved: false,
            richOriginalBodyPresentation: null,
            "ToDoList",
            HoverTooltipAnchorKind.TextNode,
            updatedUtc);
    }
}
