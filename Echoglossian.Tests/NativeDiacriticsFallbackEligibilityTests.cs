// <copyright file="NativeDiacriticsFallbackEligibilityTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers language metadata for the optional native replacement
///     diacritics-removal fallback.
/// </summary>
public class NativeDiacriticsFallbackEligibilityTests
{
    /// <summary>
    ///     Ensures the current curated language ids are modeled in language
    ///     metadata instead of hardcoded UI conditionals.
    /// </summary>
    [Fact]
    public void CuratedLanguages_EnableNativeReplacementDiacriticsFallbackMetadata()
    {
        var languages = Echoglossian.CreateLanguagesDictionary();
        var eligibleLanguageIds = new[]
        {
            24,
            25,
            44,
            60,
            61,
            80,
            83,
            87,
            91,
            104,
            105,
            109,
            110,
        };

        foreach (var languageId in eligibleLanguageIds)
        {
            Assert.True(
                languages[languageId].SupportsNativeReplacementDiacriticsFallback,
                $"Language id {languageId} should expose the native diacritics fallback.");
        }
    }

    /// <summary>Checks that saved settings only strip marks in eligible languages.</summary>
    /// <param name="languageId">The language for the native replacement.</param>
    /// <param name="text">The incoming translation.</param>
    /// <param name="expected">The expected native replacement.</param>
    [Theory]
    [InlineData(43, "प्रश्न", "प्रश्न")]
    [InlineData(103, "เก่ง", "เก่ง")]
    [InlineData(35, "ქართული", "ქართული")]
    [InlineData(80, "Łódź", "Lodz")]
    public void ApplyNativeReplacementDiacriticsFallback_UsesTargetLanguageEligibility(
        int languageId,
        string text,
        string expected)
    {
        var language = Echoglossian.CreateLanguagesDictionary()[languageId];
        Assert.Equal(expected, Echoglossian.ApplyNativeReplacementDiacriticsFallback(text, [], language));
    }

    /// <summary>
    ///     Ensures candidate accented languages are not implicitly opted in by
    ///     heuristics before deliberate validation.
    /// </summary>
    [Fact]
    public void CandidateAccentedLanguages_RemainIneligibleUntilCurated()
    {
        var languages = Echoglossian.CreateLanguagesDictionary();
        var candidateLanguageIds = new[]
        {
            6, // Azerbaijani
            12, // Bosnian
            29, // Esperanto
            46, // Igbo
            68, // Maltese
            113, // Welsh
            117, // Yoruba
            125, // Azerbaijani (Latin)
        };

        foreach (var languageId in candidateLanguageIds)
        {
            Assert.False(
                languages[languageId].SupportsNativeReplacementDiacriticsFallback,
                $"Language id {languageId} should remain opt-in only after validation.");
        }
    }
}
