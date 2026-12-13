// <copyright file="AddonTextToastHandlerCacheOnlyTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.AddonHandlers.Toasts;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Validates the cache-only toast presentation path.</summary>
public sealed class AddonTextToastHandlerCacheOnlyTests
{
    /// <summary>
    ///     Ensures a committed cache hit becomes the active presentation without
    ///     requiring persistence or provider delegates.
    /// </summary>
    [Fact]
    public void Capture_CacheHit_PublishesResolvedState()
    {
        var handler = new TestCacheOnlyToastHandler(ResolveKnownLocation);

        Assert.True(handler.Capture("Old Gridania"));
        Assert.True(handler.TryGetResolved(
            out var originalText,
            out var translatedText,
            out var replacementText));
        Assert.Equal("Old Gridania", originalText);
        Assert.Equal("Gridânia Antiga", translatedText);
        Assert.Equal("Gridânia Antiga", replacementText);
    }

    /// <summary>
    ///     Ensures an unresolved new location clears the prior presentation
    ///     instead of reusing stale translated toast state.
    /// </summary>
    [Fact]
    public void Capture_CacheMiss_ClearsPriorResolvedState()
    {
        var clearCount = 0;
        var handler = new TestCacheOnlyToastHandler(
            ResolveKnownLocation,
            () => clearCount++);

        Assert.True(handler.Capture("Old Gridania"));
        Assert.False(handler.Capture("Unknown Location"));
        Assert.False(handler.TryGetResolved(
            out _,
            out _,
            out _));
        Assert.True(clearCount > 0);
    }

    /// <summary>Resolves the one canonical location used by these tests.</summary>
    /// <param name="visibleText">The visible native text.</param>
    /// <param name="sourceLanguage">The active original client language.</param>
    /// <param name="originalText">The canonical original text.</param>
    /// <param name="translatedText">The committed translated text.</param>
    /// <returns>True for the known location only.</returns>
    private static bool ResolveKnownLocation(
        string visibleText,
        SourceClientLanguage sourceLanguage,
        out string originalText,
        out string translatedText)
    {
        _ = sourceLanguage;
        if (string.Equals(
                visibleText,
                "Old Gridania",
                StringComparison.Ordinal))
        {
            originalText = "Old Gridania";
            translatedText = "Gridânia Antiga";
            return true;
        }

        originalText = string.Empty;
        translatedText = string.Empty;
        return false;
    }

    /// <summary>Exposes the protected cache-only state for unit validation.</summary>
    private sealed unsafe class TestCacheOnlyToastHandler : AddonTextToastHandler
    {
        /// <summary>Initializes a cache-only test handler.</summary>
        /// <param name="resolver">The deterministic presentation resolver.</param>
        /// <param name="clearOverlay">The overlay clear observer.</param>
        internal TestCacheOnlyToastHandler(
            ResolveCachedToastPresentationDelegate resolver,
            Action? clearOverlay = null)
            : base(
                new Config
                {
                    Translate = true,
                    TranslateToast = true,
                    TranslateAreaToast = true,
                },
                "_AreaText",
                (_, _, _) => { },
                clearOverlay ?? (() => { }),
                (_, _) => { },
                _ => null,
                text => text,
                resolver,
                config => config.TranslateAreaToast,
                config => config.AreaToastTranslationDisplayMode)
        {
        }

        /// <summary>Captures one source through the protected cache-only path.</summary>
        /// <param name="text">The visible source text.</param>
        /// <returns>True when the resolver produced a committed translation.</returns>
        internal bool Capture(string text)
        {
            return this.TryCaptureOrQueueToastSource(
                text,
                "test",
                new SourceClientLanguage("en", "en"));
        }

        /// <summary>Returns the active resolved presentation state.</summary>
        /// <param name="originalText">The canonical original text.</param>
        /// <param name="translatedText">The committed translated text.</param>
        /// <param name="replacementText">The native replacement text.</param>
        /// <returns>True when resolved state remains active.</returns>
        internal bool TryGetResolved(
            out string originalText,
            out string translatedText,
            out string replacementText)
        {
            return this.TryGetCurrentResolvedTranslation(
                out originalText,
                out translatedText,
                out replacementText);
        }
    }
}
