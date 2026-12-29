// <copyright file="TranslationActivationGuardTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Xunit;
using Echoglossian.LanguagesHandling;

namespace Echoglossian.Tests;

/// <summary>
/// Covers translation activation blocking rules shared by the UI and runtime
/// safeguard paths.
/// </summary>
public class TranslationActivationGuardTests
{
    /// <summary>Incomplete provider credentials must leave offline package use available.</summary>
    [Fact]
    public void GetBlockReason_PackageWithMissingFallbackKey_LeavesPackageEnabledAndProviderBlocked()
    {
        var config = new Config
        {
            UseCustomLocalizationPackage = true,
            FillPackageGaps = true,
            ChosenTransEngine = (int)Echoglossian.TransEngines.ChatGPT,
            ChatGptApiKey = string.Empty,
            ChatGPTBaseUrl = string.Empty,
        };
        var language = new LanguageInfo("en", "English", "NotoSansJP-VF-1.ttf", string.Empty, [config.ChosenTransEngine]);
        Assert.Equal(TranslationActivationGuard.BlockReason.None, TranslationActivationGuard.GetBlockReason(config, language));
        Assert.False(config.AllowsTranslationProvider(config.ChosenTransEngine));
        config.UseCustomLocalizationPackage = false;
        Assert.Equal(TranslationActivationGuard.BlockReason.EngineConfigurationIncomplete,
            TranslationActivationGuard.GetBlockReason(config, language));
    }

    /// <summary>
    /// Ensures stale persisted unsupported flags do not keep normal supported
    /// languages blocked now that hard-coded unsupported ids are no longer the
    /// source of truth.
    /// </summary>
    [Fact]
    public void GetBlockReason_EnglishWithStaleUnsupportedFlag_DoesNotReturnUnsupportedLanguage()
    {
        var config = new Config
        {
            Lang = 28,
            UnsupportedLanguage = true,
        };

        var language = new LanguageInfo(
            "en",
            "English",
            "NotoSansJP-VF-1.ttf",
            string.Empty,
            [ (int)Echoglossian.TransEngines.Google ]);

        var result = TranslationActivationGuard.GetBlockReason(config, language);

        Assert.NotEqual(
            TranslationActivationGuard.BlockReason.UnsupportedLanguage,
            result);
    }

    /// <summary>
    /// Ensures stale persisted unsupported flags do not keep approved RTL
    /// languages blocked.
    /// </summary>
    [Fact]
    public void GetBlockReason_RtlLanguageWithStaleUnsupportedFlag_DoesNotReturnUnsupportedLanguage()
    {
        var config = new Config
        {
            Lang = 2,
            UnsupportedLanguage = true,
        };

        var language = new LanguageInfo(
            "ar",
            "Arabic",
            "NotoSansArabic-Medium.ttf",
            string.Empty,
            [ (int)Echoglossian.TransEngines.Google ]);

        var result = TranslationActivationGuard.GetBlockReason(config, language);

        Assert.NotEqual(
            TranslationActivationGuard.BlockReason.UnsupportedLanguage,
            result);
    }

    /// <summary>
    /// Ensures engines that require missing credentials block activation even
    /// when the language itself is otherwise valid.
    /// </summary>
    [Fact]
    public void GetBlockReason_UnconfiguredEngine_ReturnsEngineConfigurationIncomplete()
    {
        var config = new Config
        {
            ChosenTransEngine = (int)Echoglossian.TransEngines.ChatGPT,
            UnsupportedLanguage = false,
            ChatGptApiKey = string.Empty,
            ChatGPTBaseUrl = string.Empty,
        };

        var language = new LanguageInfo(
            "en",
            "English",
            "NotoSansJP-VF-1.ttf",
            string.Empty,
            [ (int)Echoglossian.TransEngines.ChatGPT ]);

        var result = TranslationActivationGuard.GetBlockReason(config, language);

        Assert.Equal(
            TranslationActivationGuard.BlockReason.EngineConfigurationIncomplete,
            result);
    }
}
