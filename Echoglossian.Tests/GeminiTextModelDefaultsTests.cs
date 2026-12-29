// <copyright file="GeminiTextModelDefaultsTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Translators.Gemini;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the built-in Gemini model catalog used when live model fetching
///     is disabled.
/// </summary>
public class GeminiTextModelDefaultsTests
{
    /// <summary>Honors an explicit selection regardless of the order of saved Gemini keys.</summary>
    [Theory]
    [InlineData("{}", "gemini-2.5-flash")]
    [InlineData("{'GeminiModel':' custom-model '}", "custom-model")]
    [InlineData("{'GeminiModelId':' gemini-2.5-pro '}", "gemini-2.5-pro")]
    [InlineData("{'GeminiModel':'old','GeminiModelId':'new'}", "new")]
    [InlineData("{'GeminiModelId':'new','GeminiModel':'old'}", "new")]
    [InlineData("{'GeminiModel':'old','GeminiModelId':'gemini-2.5-flash'}", "gemini-2.5-flash")]
    [InlineData("{'GeminiModel':'old','GeminiModelId':null}", "old")]
    [InlineData("{'GeminiModel':'old','GeminiModelId':'  '}", "old")]
    [InlineData("{'GeminiModel':null,'GeminiModelId':'  '}", "gemini-2.5-flash")]
    public void SavedModel_ResolvesBothKeysBeforeApplyingDefault(string json, string expected)
    {
        var config = JsonConvert.DeserializeObject<Config>(json)!;

        Assert.Equal(expected, config.GeminiModelId);
        Assert.Equal(expected, config.GeminiModel);
    }

    /// <summary>Saving a new selection updates both persisted names and leaves pending edits isolated.</summary>
    [Fact]
    public void SavedModel_PersistsSelectionUnderBothKeysInSnapshot()
    {
        var config = JsonConvert.DeserializeObject<Config>("{'GeminiModel':'legacy'}")!;
        config.GeminiModelId = "gemini-2.5-pro";
        var snapshot = config.CreatePersistenceSnapshot();
        config.GeminiModelId = "pending";

        var saved = JObject.FromObject(snapshot);

        Assert.Equal("gemini-2.5-pro", (string?)saved["GeminiModelId"]);
        Assert.Equal("gemini-2.5-pro", (string?)saved["GeminiModel"]);
        Assert.Equal("pending", config.GeminiModel);
    }

    /// <summary>
    ///     Ensures the bundled defaults reflect the current Google AI Studio /
    ///     Gemini API text model families instead of the retired
    ///     <c>gemini-pro</c> era identifiers.
    /// </summary>
    [Fact]
    public void PredefinedModels_UseCurrentGoogleAiStudioTextModels()
    {
        var modelIds = GeminiTextModelDefaults.PredefinedModels
            .Select(static model => model.Id)
            .ToArray();

        Assert.Contains("gemini-2.5-flash", modelIds);
        Assert.Contains("gemini-2.5-flash-lite", modelIds);
        Assert.Contains("gemini-2.5-pro", modelIds);
        Assert.DoesNotContain("gemini-pro", modelIds);
        Assert.DoesNotContain("gemini-1.5-pro", modelIds);
        Assert.DoesNotContain("gemini-1.5-flash", modelIds);
    }
}
