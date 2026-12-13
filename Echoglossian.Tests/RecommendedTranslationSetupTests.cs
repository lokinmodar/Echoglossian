// <copyright file="RecommendedTranslationSetupTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.NativeUI.Helpers;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Covers the settings applied by the one-click translation preset.</summary>
public sealed class RecommendedTranslationSetupTests
{
    /// <summary>Checks the released surface toggles and their recommended modes.</summary>
    /// <param name="languageId">The selected target language.</param>
    /// <param name="expected">The expected mode for surfaces with native and overlay support.</param>
    [Theory]
    [InlineData(110, JournalTranslationDisplayMode.NativeUiTranslation)]
    [InlineData(2, JournalTranslationDisplayMode.TooltipTranslation)]
    [InlineData(40, JournalTranslationDisplayMode.TooltipTranslation)]
    public void Apply_EnablesSupportedSurfacesWithLanguageAppropriateModes(
        int languageId,
        JournalTranslationDisplayMode expected)
    {
        var config = new Config { Lang = languageId, TranslateTooltips = false };
        var fields = typeof(Config).GetFields();
        var modes = fields.Where(field => field.FieldType == typeof(JournalTranslationDisplayMode)).ToArray();
        foreach (var field in modes)
        {
            field.SetValue(config, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips);
        }

        Assert.True(RecommendedTranslationSetup.Apply(config));

        foreach (var field in modes)
        {
            var mode = field.Name == nameof(Config.TooltipTranslationDisplayMode)
                ? JournalTranslationDisplayMode.TooltipTranslation
                : expected;
            Assert.True(Equals(field.GetValue(config), mode), field.Name);
        }

        var surfaceToggles = fields.Where(field =>
            field.FieldType == typeof(bool) &&
            field.Name.StartsWith("Translate", StringComparison.Ordinal) &&
            field.Name is not nameof(Config.Translate) and
                not nameof(Config.TranslateAlreadyTranslatedTexts) and
                not nameof(Config.TranslateNpcNames));
        Assert.All(surfaceToggles, field => Assert.True(Assert.IsType<bool>(field.GetValue(config)), field.Name));
        Assert.False(config.Translate);
        Assert.False(config.TranslateAlreadyTranslatedTexts);
        Assert.False(RecommendedTranslationSetup.Apply(config));
    }

    /// <summary>Checks that native font resolution retains the selected custom face and automatic fallback.</summary>
    [Fact]
    public void Apply_UsesExistingNativeFontProfileForRecommendedNativeModes()
    {
        const int languageId = 110;
        var custom = new NativeFontSelection(languageId, FontType.Axis, null, @"C:\Fonts\Custom.ttf");
        var config = new Config
        {
            Lang = languageId,
            Translate = true,
            ChosenTransEngine = 3,
            CopyTranslationToClipboard = true,
            UseCustomFonts = true,
            NativeFontSelections = [custom],
        };
        var language = Echoglossian.CreateLanguagesDictionary()[languageId];
        var fallbackPath = Path.Combine(AppContext.BaseDirectory, "Font", language.NativeGlyphFallbackFontName!);

        RecommendedTranslationSetup.Apply(config);
        var fonts = Echoglossian.GetActiveNativeFontProfile(config, fallbackPath, language.NativeGlyphFallbackCharacters);

        Assert.Equal(3, config.ChosenTransEngine);
        Assert.True(config.CopyTranslationToClipboard);
        Assert.Equal(custom, Assert.Single(config.NativeFontSelections));
        Assert.Equal(custom, Assert.Single(fonts, font => font.Family == FontType.Axis));
        Assert.Contains(fonts, font => font.Family != FontType.Axis && font.FilePath == fallbackPath);
    }
}
