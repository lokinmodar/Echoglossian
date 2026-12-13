// <copyright file="OverlayIdleSynchronizationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Numerics;
using System.IO;

using Echoglossian.UIOverlays.TranslationOverlay;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the idle overlay synchronization policy used by the per-frame UI
///     callback.
/// </summary>
public sealed class OverlayIdleSynchronizationTests
{
    /// <summary>
    ///     Ensures an uncontended overlay exposes its current display state.
    /// </summary>
    [Fact]
    public void TryReadDisplay_ReturnsPublishedState()
    {
        using var overlay = new TranslationOverlay
        {
            Display = true,
        };

        Assert.True(overlay.TryReadDisplay(out var display));
        Assert.True(display);
    }

    /// <summary>
    ///     Ensures the UI callback reads the published flag without blocking
    ///     behind a concurrent overlay publication.
    /// </summary>
    [Fact]
    public void TryReadDisplay_ReturnsStateWhenPublicationOwnsSemaphore()
    {
        using var overlay = new TranslationOverlay
        {
            Display = true,
        };
        overlay.Semaphore.Wait();
        try
        {
            Assert.True(overlay.TryReadDisplay(out var display));
            Assert.True(display);
        }
        finally
        {
            overlay.Semaphore.Release();
        }
    }

    /// <summary>
    ///     Ensures hidden ordinary overlays do not synchronize native addon
    ///     bounds while the NamePlate registration can still publish content
    ///     during its synchronization step.
    /// </summary>
    [Fact]
    public void ShouldSynchronizeBeforeDraw_RequiresContentUnlessOptedIn()
    {
        using var overlay = new TranslationOverlay();
        var ordinary = new OverlayRegistration(
            overlay,
            CreateWindowConfig(),
            syncBeforeDraw: static () => true);
        var publishing = new OverlayRegistration(
            overlay,
            CreateWindowConfig(),
            syncBeforeDraw: static () => true,
            syncWhenHidden: true);

        Assert.False(ordinary.ShouldSynchronizeBeforeDraw(isDisplayed: false));
        Assert.True(ordinary.ShouldSynchronizeBeforeDraw(isDisplayed: true));
        Assert.True(publishing.ShouldSynchronizeBeforeDraw(isDisplayed: false));
    }

    /// <summary>
    ///     Ensures UI-frame overlay synchronization reads atomic publication
    ///     state instead of waiting behind a background publisher.
    /// </summary>
    [Fact]
    public void OverlaySynchronization_ContainsNoBlockingSemaphoreWait()
    {
        var root = FindRepositoryRoot();
        var drawer = File.ReadAllText(Path.Combine(
            root.FullName,
            "UIOverlays",
            "TranslationOverlay",
            "TranslationOverlayDrawer.cs"));
        var toastRuntime = File.ReadAllText(Path.Combine(
            root.FullName,
            "NativeUI",
            "AddonHandlers",
            "Toasts",
            "ToastGuiSupportedToastRuntime.cs"));

        Assert.DoesNotContain(".Semaphore.Wait(", drawer, StringComparison.Ordinal);
        Assert.DoesNotContain(".Semaphore.Wait(", toastRuntime, StringComparison.Ordinal);
        Assert.Contains("TryReadDisplay", drawer);
        Assert.Contains("TryReadDisplay", toastRuntime);
    }

    /// <summary>Creates the minimal overlay configuration used by policy tests.</summary>
    /// <returns>The test overlay configuration.</returns>
    private static TranslationWindowConfig CreateWindowConfig()
    {
        return new TranslationWindowConfig(
            TranslationOverlaySurfaceId.Talk,
            string.Empty,
            1f,
            1f,
            1f,
            Vector4.One,
            Vector2.Zero);
    }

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
