// <copyright file="TargetLanguageRuntimeStateTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.LanguagesHandling;

using Xunit;

using PluginEntry = Echoglossian.Echoglossian;

namespace Echoglossian.Tests;

/// <summary>
/// Covers synchronization of runtime target-language state derived from the
/// persisted configuration language.
/// </summary>
public sealed class TargetLanguageRuntimeStateTests
{
    /// <summary>
    /// Ensures synchronization repairs stale runtime mirrors and presentation flags.
    /// </summary>
    /// <param name="languageId">The persisted target language.</param>
    /// <param name="overlayOnly">Whether the selected language requires an overlay.</param>
    [Theory]
    [InlineData(2, true)]
    [InlineData(37, false)]
    public void Synchronize_LanguageConfiguration_RepairsStaleLegacyMirrors(int languageId, bool overlayOnly)
    {
        var previousLanguageInt = PluginEntry.LanguageInt;
        var previousSelectedLanguage = PluginEntry.SelectedLanguage;
        var previousLanguages = PluginEntry.LangDict;

        try
        {
            var languages = PluginEntry.CreateLanguagesDictionary();
            var configuration = new Config { Lang = languageId, OverlayOnlyLanguage = !overlayOnly };
            PluginEntry.LanguageInt = 28;
            PluginEntry.SelectedLanguage = languages[28];

            var selected = TargetLanguageRuntimeState.Synchronize(
                configuration,
                languages);

            Assert.Same(languages[languageId], selected);
            Assert.Equal(languageId, PluginEntry.LanguageInt);
            Assert.Same(languages[languageId], PluginEntry.SelectedLanguage);
            Assert.Same(languages, PluginEntry.LangDict);
            Assert.Equal(overlayOnly, configuration.OverlayOnlyLanguage);
            Assert.False(configuration.UnsupportedLanguage);
        }
        finally
        {
            PluginEntry.LanguageInt = previousLanguageInt;
            PluginEntry.SelectedLanguage = previousSelectedLanguage;
            PluginEntry.LangDict = previousLanguages;
        }
    }

    /// <summary>
    /// Ensures an unknown language identifier fails before mutating any legacy
    /// runtime mirrors.
    /// </summary>
    [Fact]
    public void Synchronize_UnknownLanguage_DoesNotPartiallyMutateLegacyMirrors()
    {
        var previousLanguageInt = PluginEntry.LanguageInt;
        var previousSelectedLanguage = PluginEntry.SelectedLanguage;
        var previousLanguages = PluginEntry.LangDict;

        try
        {
            var languages = PluginEntry.CreateLanguagesDictionary();
            var configuration = new Config { Lang = 999 };
            PluginEntry.LanguageInt = 28;
            PluginEntry.SelectedLanguage = languages[28];
            PluginEntry.LangDict = languages;

            Assert.Throws<KeyNotFoundException>(() =>
                TargetLanguageRuntimeState.Synchronize(
                    configuration,
                    languages));

            Assert.Equal(28, PluginEntry.LanguageInt);
            Assert.Same(languages[28], PluginEntry.SelectedLanguage);
            Assert.Same(languages, PluginEntry.LangDict);
            Assert.False(configuration.OverlayOnlyLanguage);
            Assert.False(configuration.UnsupportedLanguage);
        }
        finally
        {
            PluginEntry.LanguageInt = previousLanguageInt;
            PluginEntry.SelectedLanguage = previousSelectedLanguage;
            PluginEntry.LangDict = previousLanguages;
        }
    }
}
