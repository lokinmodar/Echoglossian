// <copyright file="PluginCultureLocaleNormalizationTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Globalization;

using Echoglossian.Properties;
using Newtonsoft.Json;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises config migration and lookup against compiled resources.</summary>
public sealed class PluginCultureLocaleNormalizationTests
{
    /// <summary>Checks the real satellite and a missing key from the root.</summary>
    /// <param name="locale">The system display language.</param>
    /// <param name="title">The approved title in that language.</param>
    [Theory]
    [InlineData("pt-BR", "Configuração do Echoglossian")]
    [InlineData("pt-PT", "Configuração ecoglossiana")]
    [InlineData("fr-FR", "Configuration échoglossienne")]
    public void NewConfig_UsesApprovedSatelliteWithEnglishRootFallback(string locale, string title)
    {
        var previousCulture = Resources.Culture;
        var config = new Config();
        const string missingKey = nameof(Resources.QuestProbeHelpMessage);

        try
        {
            PluginCultureLocaleHelper.ApplyCulture(config.DefaultPluginCulture, () => locale);

            var culture = Assert.IsType<CultureInfo>(Resources.Culture);
            Assert.Equal(locale, culture.Name);
            var satellite = typeof(Resources).Assembly.GetSatelliteAssembly(culture);
            Assert.Equal(locale, satellite.GetName().CultureName);

            var resourceSet = Resources.ResourceManager.GetResourceSet(culture, true, false);
            Assert.NotNull(resourceSet);
            Assert.Equal(title, resourceSet.GetString(nameof(Resources.ConfigWindowTitle)));
            Assert.Equal(title, Resources.ConfigWindowTitle);
            Assert.Null(resourceSet.GetString(missingKey));

            var rootValue = Resources.ResourceManager.GetString(missingKey, CultureInfo.InvariantCulture);
            Assert.False(string.IsNullOrWhiteSpace(rootValue));
            Assert.Equal(rootValue, Resources.QuestProbeHelpMessage);
        }
        finally
        {
            Resources.Culture = previousCulture;
        }
    }

    /// <summary>Checks that explicit overrides take precedence and that only plugin resources change.</summary>
    /// <param name="configuredLocale">The explicit override.</param>
    /// <param name="resourceLocale">The resolved locale, with empty selecting the English root.</param>
    [Theory]
    [InlineData("fr", "fr-FR")]
    [InlineData("en-US", "")]
    [InlineData("not a locale!", "")]
    public void ApplyCulture_UsesOverrideWithoutChangingHostCultures(string configuredLocale, string resourceLocale)
    {
        var previousResources = Resources.Culture;
        var previousUi = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        var previousDefaultUi = CultureInfo.DefaultThreadCurrentUICulture;
        var previousDefault = CultureInfo.DefaultThreadCurrentCulture;

        try
        {
            var normalized = PluginCultureLocaleHelper.NormalizePersistedCultureName(configuredLocale);
            PluginCultureLocaleHelper.ApplyCulture(normalized, () => throw new InvalidOperationException());
            Assert.Equal(resourceLocale, Resources.Culture?.Name);
            if (resourceLocale.Length == 0)
            {
                Assert.Equal("Echoglossian Configuration", Resources.ConfigWindowTitle);
            }

            Assert.Same(previousUi, CultureInfo.CurrentUICulture);
            Assert.Same(previousCulture, CultureInfo.CurrentCulture);
            Assert.Same(previousDefaultUi, CultureInfo.DefaultThreadCurrentUICulture);
            Assert.Same(previousDefault, CultureInfo.DefaultThreadCurrentCulture);
        }
        finally
        {
            Resources.Culture = previousResources;
        }
    }

    /// <summary>Checks regional, neutral alias and unsupported automatic locales.</summary>
    /// <param name="input">The display language reported by the system.</param>
    /// <param name="expected">The expected resource locale.</param>
    [Theory]
    [InlineData("ca", "ca-ES")]
    [InlineData("da", "da-DK")]
    [InlineData("de", "de-DE")]
    [InlineData("el", "el-GR")]
    [InlineData("es", "es-ES")]
    [InlineData("eu", "eu-ES")]
    [InlineData("fr", "fr-FR")]
    [InlineData("it", "it-IT")]
    [InlineData("nl", "nl-NL")]
    [InlineData("pt", "pt-PT")]
    [InlineData("pt-br", "pt-BR")]
    [InlineData("ru", "ru-RU")]
    [InlineData("en-GB", "")]
    [InlineData("ja-JP", "")]
    [InlineData("pt-AO", "")]
    [InlineData(null, "")]
    public void ResolveCulture_UsesExactMatchThenDeliberateAliasThenEnglish(string? input, string expected)
    {
        Assert.Equal(expected, PluginCultureLocaleHelper.ResolveCulture(input).Name);
    }

    /// <summary>Checks configuration deserialization and stable, idempotent migration.</summary>
    /// <param name="locale">The persisted setting, or null for a missing key.</param>
    /// <param name="expected">The normalized configuration setting.</param>
    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("en", "auto")]
    [InlineData(" AUTO ", "auto")]
    [InlineData("en-US", "en-US")]
    [InlineData("fr", "fr-FR")]
    [InlineData("pt-br", "pt-BR")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("ja-JP", "ja-JP")]
    public void NormalizePersistedCultureName_MigratesLegacyDefaultAndKeepsOverrides(string? locale, string expected)
    {
        var json = locale is null
            ? "{\"Lang\": 7}"
            : JsonConvert.SerializeObject(new { DefaultPluginCulture = locale, Lang = 7 });
        var config = JsonConvert.DeserializeObject<Config>(json)!;
        config.DefaultPluginCulture = PluginCultureLocaleHelper.NormalizePersistedCultureName(config.DefaultPluginCulture);
        var reloaded = JsonConvert.DeserializeObject<Config>(JsonConvert.SerializeObject(config))!;

        Assert.Equal(expected, reloaded.DefaultPluginCulture);
        Assert.Equal(expected, PluginCultureLocaleHelper.NormalizePersistedCultureName(reloaded.DefaultPluginCulture));
        Assert.Equal(7, reloaded.Lang);
    }
}
