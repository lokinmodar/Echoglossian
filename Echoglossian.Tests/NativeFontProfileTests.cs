// <copyright file="NativeFontProfileTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Diagnostics;
using System.Text;

using Echoglossian.NativeUI.Helpers;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Newtonsoft.Json;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies selection persistence, activation and installed font resolution.</summary>
public sealed class NativeFontProfileTests
{
    private const int Polish = 80;
    private const int Vietnamese = 110;

    /// <summary>Checks that transient initialization failures retry without a profile change or repeated warnings.</summary>
    [Fact]
    public void InitializationFailure_RetriesOncePerCooldown()
    {
        var plugin = new Echoglossian();
        var second = Stopwatch.Frequency;
        Assert.True(plugin.TryBeginNativeFontPreparation());
        Assert.False(plugin.TryBeginNativeFontPreparation());
        Assert.True(plugin.RecordNativeFontInitializationFailure(second));
        Assert.False(plugin.TryBeginNativeFontPreparation(second));
        Assert.False(plugin.TryBeginNativeFontPreparation(30 * second));
        Assert.True(plugin.TryBeginNativeFontPreparation(31 * second));
        Assert.False(plugin.TryBeginNativeFontPreparation(32 * second));

        Assert.False(plugin.RecordNativeFontInitializationFailure(33 * second));
        Assert.False(plugin.TryBeginNativeFontPreparation(62 * second));
        Assert.True(plugin.TryBeginNativeFontPreparation(64 * second));
        Assert.False(plugin.TryBeginNativeFontPreparation(100 * second));
    }

    /// <summary>Checks that session cleanup needs only live font sets and leaves game-owned selections intact.</summary>
    [Fact]
    public unsafe void ForgetCachedCopies_ClearsOnlyRetiringSelections()
    {
        AtkFontManager.FontSet* sets = stackalloc AtkFontManager.FontSet[3];
        var manager = new AtkFontManager { FontSets = sets };
        var copy = new AtkFontManager.Font();
        var original = new AtkFontManager.Font();
        sets[0] = new() { CurrentFont = &copy, CurrentFontSize = 14 };
        sets[1] = new() { CurrentFont = &original, CurrentFontSize = 18 };
        sets[2] = new() { CurrentFont = &copy, CurrentFontSize = 20 };

        Assert.True(NativeFontReplacement.ForgetCachedCopies(
            &manager, sets, [(FontType)0, (FontType)1], [(nint)(&copy)]));

        Assert.True(sets[0].CurrentFont == null);
        Assert.Equal(0, sets[0].CurrentFontSize);
        Assert.True(sets[1].CurrentFont == &original);
        Assert.Equal(18, sets[1].CurrentFontSize);
        Assert.True(sets[2].CurrentFont == &copy);
        Assert.Equal(20, sets[2].CurrentFontSize);
    }

    /// <summary>Checks that a manager with new or unloaded sets cannot retire another generation's selections.</summary>
    [Fact]
    public unsafe void ForgetCachedCopies_SkipsDetachedSets()
    {
        var copy = new AtkFontManager.Font();
        var captured = new AtkFontManager.FontSet { CurrentFont = &copy, CurrentFontSize = 14 };
        var current = new AtkFontManager.FontSet { CurrentFont = &copy, CurrentFontSize = 18 };
        var manager = new AtkFontManager { FontSets = &current };

        Assert.False(NativeFontReplacement.ForgetCachedCopies(&manager, &captured, [(FontType)0], [(nint)(&copy)]));
        manager.FontSets = null;
        Assert.False(NativeFontReplacement.ForgetCachedCopies(&manager, &captured, [(FontType)0], [(nint)(&copy)]));
        Assert.True(captured.CurrentFont == &copy);
        Assert.Equal(14, captured.CurrentFontSize);
        Assert.True(current.CurrentFont == &copy);
        Assert.Equal(18, current.CurrentFontSize);
    }

    /// <summary>Verifies that the two source types survive saving without aliasing queued snapshots.</summary>
    [Fact]
    public void SetNativeFontSelection_StoresSourcesByLanguageAndFamily_AndPreservesOlderSnapshot()
    {
        var system = new NativeFontSelection(
            Polish,
            FontType.Axis,
            new SystemFontSelection("Arial", "Bold", 700, 5, 0),
            null);
        var file = new NativeFontSelection(Vietnamese, FontType.Jupiter, null, @"C:\Fonts\Title.otf");
        var config = new Config { UseCustomFonts = true };

        Assert.True(config.SetNativeFontSelection(Polish, FontType.Axis, system));
        var queued = config.CreatePersistenceSnapshot();
        Assert.True(config.SetNativeFontSelection(Vietnamese, FontType.Jupiter, file));
        Assert.False(config.SetNativeFontSelection(Vietnamese, FontType.Jupiter, file));

        var loaded = JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(config));
        Assert.NotNull(loaded);
        Assert.True(loaded.UseCustomFonts);
        Assert.Equal(new[] { system, file }, loaded.NativeFontSelections);
        Assert.Equal(system, Assert.Single(queued.NativeFontSelections));

        Assert.True(config.SetNativeFontSelection(Polish, FontType.Axis, null));
        Assert.Equal(file, Assert.Single(config.NativeFontSelections));
    }

    /// <summary>Verifies that profiles require a supported native or swap presentation.</summary>
    /// <param name="enabled">The custom fonts toggle.</param>
    /// <param name="translate">The main translation toggle.</param>
    /// <param name="lang">The selected language.</param>
    /// <param name="mode">The selected Talk mode.</param>
    /// <param name="expected">Whether the installed face should be used.</param>
    [Theory]
    [InlineData(false, true, Polish, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(true, false, Polish, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(true, true, Polish, JournalTranslationDisplayMode.TooltipTranslation, false)]
    [InlineData(true, true, 2, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(true, true, Polish, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(true, true, Vietnamese, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    public void GetActiveNativeFontProfile_ActivationFollowsLanguageAndDisplayMode(
        bool enabled,
        bool translate,
        int lang,
        JournalTranslationDisplayMode mode,
        bool expected)
    {
        var expectedSelection = new NativeFontSelection(lang, FontType.Axis, null, @"C:\Fonts\Dialogue.ttf");
        var config = new Config
        {
            UseCustomFonts = enabled,
            Translate = translate,
            Lang = lang,
            TranslateTalk = true,
            TalkTranslationDisplayMode = mode,
            NativeFontSelections =
            [
                new NativeFontSelection(lang + 1, FontType.Axis, null, @"C:\Fonts\Other.ttf"),
                expectedSelection,
            ],
        };

        var profile = Echoglossian.GetActiveNativeFontProfile(config);
        if (expected)
        {
            Assert.Equal(expectedSelection, Assert.Single(profile));
        }
        else
        {
            Assert.Empty(profile);
        }
    }

    /// <summary>Checks the default glyph fallback for the language and display mode.</summary>
    /// <param name="languageId">The target language ID.</param>
    /// <param name="translate">Whether translation is enabled.</param>
    /// <param name="mode">The Talk display mode.</param>
    /// <param name="expected">Whether the automatic fallback activates.</param>
    [Theory]
    [InlineData(80, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(110, true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    [InlineData(113, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(171, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(80, false, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(80, true, JournalTranslationDisplayMode.TooltipTranslation, false)]
    [InlineData(37, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(37, true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    [InlineData(8, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(9, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(14, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(53, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(55, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(64, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(71, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(86, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(99, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(101, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(107, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(164, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(2, true, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(21, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(43, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(103, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(Echoglossian.KoreanLanguageId, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(Echoglossian.KoreanLanguageId, true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    [InlineData(Echoglossian.KoreanLanguageId, true, JournalTranslationDisplayMode.TooltipTranslation, false)]
    [InlineData(Echoglossian.KoreanLanguageId, false, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(35, true, JournalTranslationDisplayMode.NativeUiTranslation, true)]
    [InlineData(35, true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    [InlineData(35, true, JournalTranslationDisplayMode.TooltipTranslation, false)]
    [InlineData(43, true, JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips, true)]
    [InlineData(43, true, JournalTranslationDisplayMode.TooltipTranslation, false)]
    [InlineData(89, true, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(144, true, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(165, true, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    [InlineData(28, true, JournalTranslationDisplayMode.NativeUiTranslation, false)]
    public void GetActiveNativeFontProfile_AutomaticFallbackRespectsLanguageAndNativeMode(
        int languageId,
        bool translate,
        JournalTranslationDisplayMode mode,
        bool expected)
    {
        var config = new Config
        {
            UseCustomFonts = false,
            Translate = translate,
            TranslateTalk = true,
            TalkTranslationDisplayMode = mode,
            Lang = languageId,
        };
        var language = Echoglossian.CreateLanguagesDictionary()[languageId];
        var path = language.NativeGlyphFallbackFontName is { } fileName
            ? Path.Combine(AppContext.BaseDirectory, "Font", fileName)
            : null;
        var profile = Echoglossian.GetActiveNativeFontProfile(config, path, language.NativeGlyphFallbackCharacters);

        if (!expected)
        {
            Assert.Empty(profile);
            return;
        }

        Assert.Equal(5, profile.Length);
        Assert.Contains(profile, item => item.Family == FontType.Axis);
        Assert.DoesNotContain(profile, item => item.Family == FontType.Miedinger);
        Assert.All(profile, item =>
        {
            Assert.Equal(languageId, item.LanguageId);
            Assert.Equal(path, item.FilePath);
            Assert.True(item.FillMissingGameGlyphs);
            Assert.Equal(language.NativeGlyphFallbackCharacters, item.GameGlyphFallbackCharacters);
        });
    }

    /// <summary>Checks that the recommended setup enables bundled glyph fallback for the expanded language set.</summary>
    /// <param name="languageId">The target language.</param>
    /// <param name="languageCode">The code associated with the selected language ID.</param>
    /// <param name="sample">Language-specific letters and marks the fallback must cover.</param>
    [Theory]
    [InlineData(12, "bs", "čđž")]
    [InlineData(29, "eo", "ĉĝĥĵŝŭ")]
    [InlineData(41, "haw", "āēīōūʻ")]
    [InlineData(46, "ig", "ịṅọụ")]
    [InlineData(69, "mi", "āēīōū")]
    [InlineData(84, "ru", "абвёя")]
    [InlineData(85, "sm", "āēīōūʻ")]
    [InlineData(92, "sl", "čšž")]
    [InlineData(105, "tk", "ňşž")]
    [InlineData(109, "uz", "ʻʼ")]
    [InlineData(126, "ba", "ҙҡҫ")]
    [InlineData(142, "sah", "ҕҥө")]
    [InlineData(147, "tk", "ňşž")]
    [InlineData(160, "kmr", "êîşû")]
    [InlineData(176, "bua", "үһө")]
    [InlineData(186, "tyv", "ңүө")]
    [InlineData(188, "uzbcyr", "ўғқҳ")]
    public void RecommendedSetup_ExpandedLanguagesUseRasterizableBundledFallback(
        int languageId, string languageCode, string sample)
    {
        var language = Echoglossian.CreateLanguagesDictionary()[languageId];
        Assert.Equal(languageCode, language.Code);
        Assert.Equal("NotoSans-Medium.ttf", language.NativeGlyphFallbackFontName);
        var repertoire = Assert.IsType<string>(language.NativeGlyphFallbackCharacters);
        var config = new Config { Lang = languageId, Translate = true, UseCustomFonts = false };
        var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");

        RecommendedTranslationSetup.Apply(config);
        Assert.Equal(JournalTranslationDisplayMode.NativeUiTranslation, config.TalkTranslationDisplayMode);
        Assert.Equal(JournalTranslationDisplayMode.NativeUiTranslation, config.JournalTranslationDisplayMode);
        var profile = Echoglossian.GetActiveNativeFontProfile(config, path, repertoire);
        Assert.Equal(5, profile.Length);
        Assert.Contains(profile, item => item.Family == FontType.Axis);
        Assert.Contains(profile, item => item.Family == FontType.Jupiter);
        Assert.All(profile, item =>
        {
            Assert.Equal(path, item.FilePath);
            Assert.True(item.FillMissingGameGlyphs);
            Assert.False(item.UsesPackedTextureChannels);
        });

        var letters = repertoire.EnumerateRunes().Where(Rune.IsLetter).Distinct().ToArray();
        var glyphs = NativeFontRasterizer.Rasterize(path, 14, letters);
        foreach (var character in (sample + sample.ToUpperInvariant()).EnumerateRunes())
        {
            Assert.Contains(character, letters);
        }

        Assert.Equal(letters.Length, glyphs.Count);
        Assert.All(glyphs.Values, glyph => Assert.Contains(glyph.Alpha, alpha => alpha != 0));
    }

    /// <summary>Checks the source face, sample character, and atlas size class for each dedicated repertoire.</summary>
    /// <param name="languageId">The target language.</param>
    /// <param name="fileName">The dedicated Noto asset.</param>
    /// <param name="sample">An ordinary character that the repertoire must provide.</param>
    /// <param name="packedChannels">Whether the repertoire requires compact packing.</param>
    [Theory]
    [InlineData(4, "NotoSansArmenian-Medium.ttf", '\u0561', false)]
    [InlineData(35, "NotoSansGeorgian-Medium.ttf", '\u10D0', false)]
    [InlineData(50, "NotoSansCJKjp-Regular.otf", '\u3042', true)]
    [InlineData(21, "NotoSansCJKsc-Regular.otf", '\u6C49', true)]
    [InlineData(16, "NotoSansCJKtc-Regular.otf", '\u9F9C', true)]
    [InlineData(22, "NotoSansCJKtc-Regular.otf", '\u9F9C', true)]
    [InlineData(163, "NotoSansCJKsc-Regular.otf", '\u6F22', true)]
    [InlineData(175, "NotoSansCJKtc-Regular.otf", '\u9F9C', true)]
    [InlineData(143, "NotoSansOlChiki-Regular.ttf", '\u1C5A', false)]
    [InlineData(146, "NotoSansEthiopic-Medium.ttf", '\u1200', false)]
    [InlineData(190, "NotoSansCanadianAboriginal-Regular.ttf", '\u1403', true)]
    [InlineData(191, "NotoSansCanadianAboriginal-Regular.ttf", '\u1403', true)]
    [InlineData(10, "NotoSansBengali-Medium.ttf", '\u09BF', false)]
    [InlineData(11, "NotoSansBengali-Medium.ttf", '\u09B7', false)]
    [InlineData(124, "NotoSansBengali-Medium.ttf", '\u09F0', false)]
    [InlineData(43, "NotoSansDevanagari-Medium.ttf", '\u093F', false)]
    [InlineData(70, "NotoSansDevanagari-Medium.ttf", '\u0933', false)]
    [InlineData(72, "NotoSansDevanagari-Medium.ttf", '\u0939', false)]
    [InlineData(127, "NotoSansDevanagari-Medium.ttf", '\u092C', false)]
    [InlineData(130, "NotoSansDevanagari-Medium.ttf", '\u0921', false)]
    [InlineData(136, "NotoSansDevanagari-Medium.ttf", '\u0915', false)]
    [InlineData(154, "NotoSansDevanagari-Medium.ttf", '\u092D', false)]
    [InlineData(157, "NotoSansDevanagari-Medium.ttf", '\u091B', false)]
    [InlineData(38, "NotoSansGujarati-Medium.ttf", '\u0A97', false)]
    [InlineData(77, "NotoSansGurmukhi-Medium.ttf", '\u0A2A', false)]
    [InlineData(51, "NotoSansJavanese-Regular.ttf", '\uA9A7', false)]
    [InlineData(52, "NotoSansKannada-Medium.ttf", '\u0C95', false)]
    [InlineData(19, "NotoSansKhmer-Medium.ttf", '\u1780', false)]
    [InlineData(58, "NotoSansLao-Medium.ttf", '\u0EA5', false)]
    [InlineData(67, "NotoSansMalayalam-Medium.ttf", '\u0D2E', false)]
    [InlineData(15, "NotoSansMyanmar-Medium.ttf", '\u1019', false)]
    [InlineData(76, "NotoSansOriya-Regular.ttf", '\u0B13', false)]
    [InlineData(90, "NotoSansSinhala-Medium.ttf", '\u0DC3', false)]
    [InlineData(100, "NotoSansTamil-Medium.ttf", '\u0BA4', false)]
    [InlineData(102, "NotoSansTelugu-Medium.ttf", '\u0C24', false)]
    [InlineData(103, "NotoSansThai-Medium.ttf", '\u0E44', false)]
    [InlineData(132, "NotoSerifTibetan-Regular.ttf", '\u0F62', false)]
    [InlineData(189, "NotoSerifTibetan-Regular.ttf", '\u0F56', false)]
    public void GetActiveNativeFontProfile_DedicatedScriptsUseTheirOwnFace(
        int languageId, string fileName, char sample, bool packedChannels)
    {
        var language = Echoglossian.CreateLanguagesDictionary()[languageId];
        Assert.Equal(fileName, language.NativeGlyphFallbackFontName);
        var repertoire = Assert.IsType<string>(language.NativeGlyphFallbackCharacters);
        Assert.Contains(sample, repertoire);
        Assert.DoesNotContain(repertoire, character => character is >= '\uE000' and <= '\uF8FF');

        var config = new Config
        {
            Lang = languageId,
            Translate = true,
            TranslateJournal = true,
            JournalTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips,
        };
        var path = Path.Combine(AppContext.BaseDirectory, "Font", fileName);
        var profile = Echoglossian.GetActiveNativeFontProfile(config, path, repertoire);

        Assert.Equal(5, profile.Length);
        Assert.All(profile, selection =>
        {
            Assert.Equal(path, selection.FilePath);
            Assert.Equal(packedChannels, selection.UsesPackedTextureChannels);
        });
    }

    /// <summary>Checks the Korean repertoire when only the Journal addon requests native text.</summary>
    [Fact]
    public void GetActiveNativeFontProfile_KoreanJournalUsesHangulAndHonorsCustomFamily()
    {
        const int languageId = Echoglossian.KoreanLanguageId;
        var custom = new NativeFontSelection(languageId, FontType.Axis, null, @"C:\Fonts\Dialogue.ttf");
        var config = new Config
        {
            Lang = languageId,
            Translate = true,
            TranslateTalk = false,
            TranslateJournal = true,
            JournalTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslation,
            UseCustomFonts = true,
            NativeFontSelections = [custom],
        };

        var korean = Echoglossian.CreateLanguagesDictionary()[languageId];
        Assert.Equal("NotoSansCJKkr-Regular.otf", korean.NativeGlyphFallbackFontName);
        var hangul = Assert.IsType<string>(korean.NativeGlyphFallbackCharacters);
        Assert.Equal(11172, hangul.Length);
        Assert.All(hangul, character => Assert.InRange(character, '\uAC00', '\uD7A3'));
        Assert.Equal(11172, hangul.Distinct().Count());

        var path = Path.Combine(AppContext.BaseDirectory, "Font", korean.NativeGlyphFallbackFontName!);
        var profile = Echoglossian.GetActiveNativeFontProfile(config, path, hangul);
        Assert.Equal(5, profile.Length);
        var axis = Assert.Single(profile, selection => selection.Family == FontType.Axis);
        Assert.False(axis.FillMissingGameGlyphs);
        Assert.Equal(custom.FilePath, axis.FilePath);
        Assert.Contains(hangul, axis.ReplacementCharacters);
        Assert.All(profile.Where(selection => selection.Family != FontType.Axis), selection =>
        {
            Assert.Equal(path, selection.FilePath);
            Assert.Equal(hangul, selection.GameGlyphFallbackCharacters);
        });
    }

    /// <summary>Checks that a custom font replaces the automatic request for its family only.</summary>
    [Fact]
    public void GetActiveNativeFontProfile_CustomSelectionWinsForItsFamily()
    {
        var selected = new NativeFontSelection(Polish, FontType.Axis, null, @"C:\Fonts\Custom.ttf");
        var config = new Config
        {
            UseCustomFonts = true,
            Translate = true,
            TranslateTalk = true,
            TalkTranslationDisplayMode = JournalTranslationDisplayMode.NativeUiTranslation,
            Lang = Polish,
            NativeFontSelections = [selected],
        };
        var fallbackPath = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium.ttf");

        var profile = Echoglossian.GetActiveNativeFontProfile(config, fallbackPath, "A\u0141");

        Assert.Equal(selected, Assert.Single(profile, item => item.Family == FontType.Axis));
        Assert.All(profile.Where(item => item.Family != FontType.Axis), item => Assert.True(item.FillMissingGameGlyphs));
        Assert.DoesNotContain(nameof(NativeFontSelection.GameGlyphFallbackCharacters), JsonConvert.SerializeObject(profile));
    }

    /// <summary>Verifies that loaded FDT variants map to the chosen native family.</summary>
    /// <param name="family">The configured family.</param>
    /// <param name="fdtName">An actual native filename shape.</param>
    /// <param name="expected">Whether the family may use this variant.</param>
    [Theory]
    [InlineData(FontType.Axis, "AXIS_12.fdt", true)]
    [InlineData(FontType.Jupiter, "Jupiter_20.fdt", true)]
    [InlineData(FontType.JupiterLarge, "Jupiter_46.fdt", true)]
    [InlineData(FontType.TrumpGothic, "TrumpGothic_23.fdt", true)]
    [InlineData(FontType.MiedingerMed, "MiedingerMid_14.fdt", true)]
    [InlineData(FontType.Miedinger, "Meidinger_20.fdt", true)]
    [InlineData(FontType.Miedinger, "MiedingerMid_14.fdt", false)]
    [InlineData(FontType.Axis, "Jupiter_16.fdt", false)]
    public void IsFamilyVariant_KeepsGameFontFamiliesSeparate(FontType family, string fdtName, bool expected)
    {
        Assert.Equal(expected, NativeFontReplacement.IsFamilyVariant(family, fdtName));
    }

    /// <summary>Checks that a standalone OpenType file can be rasterized directly from its path.</summary>
    [Fact]
    public void Rasterize_SelectedOtfFile_UsesItsGlyphs()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Font", "NotoSans-Medium-Custom2.otf");
        var selection = new NativeFontSelection(Polish, FontType.Jupiter, null, path);
        var capitalA = new Rune('A');

        var glyphs = NativeFontRasterizer.Rasterize(selection, 14, [capitalA]);

        Assert.Contains(glyphs[capitalA].Alpha, alpha => alpha != 0);
    }

    /// <summary>Checks that the documented system source resolves and rasterizes its exact face.</summary>
    [Fact]
    public void OpenSystemFace_EnumeratedWindowsFace_RasterizesPolishTurkishAndVietnamese()
    {
        var selected = SystemFontCatalog.GetInstalledFaces().First(
            face => face.FamilyName == "Arial" && face.Weight == 700 &&
                face.Stretch == 5 && face.Style == 0);
        var config = new NativeFontSelection(Vietnamese, FontType.Axis, selected, null);
        Rune[] characters = [new('Ł'), new('İ'), new('ệ')];

        var glyphs = NativeFontRasterizer.Rasterize(config, 14, characters);

        Assert.Equal(characters.Length, glyphs.Count);
        foreach (var character in characters)
        {
            Assert.Contains(glyphs[character].Alpha, alpha => alpha != 0);
        }
    }
}
