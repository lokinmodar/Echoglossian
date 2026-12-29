// <copyright file="ModelDropdownUITests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.PluginUI.Components;
using Echoglossian.Properties;
using Echoglossian.Translators.OpenAI;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies the saved model remains visible across live and static list changes.</summary>
[Collection(CapabilityRuntimeCollection.Name)]
public sealed class ModelDropdownUITests
{
    /// <summary>A missing ID never highlights the first list item, even when it is marked as default.</summary>
    [Theory]
    [InlineData(false, "gpt-6.2-sol", -1, "gpt-6.2-sol")]
    [InlineData(true, "  gpt-6.2-sol  ", -1, "gpt-6.2-sol")]
    [InlineData(false, "  Local/Model:Q4 ", 1, "Tuned")]
    [InlineData(false, "local/model:q4", -1, "local/model:q4")]
    [InlineData(false, "   ", -1, "")]
    [InlineData(true, "", -1, "")]
    public void ResolveSelection_UsesOnlyMatchingModelOrSavedId(
        bool empty, string saved, int expectedIndex, string expectedLabel)
    {
        LlmTextModel[] models = empty
            ? []
            : [
                new("first", "Default", true, false, false, false, IsDefault: true),
                new("Local/Model:Q4", "Tuned", true, false, false, false),
            ];

        var selection = ModelDropdownUI.ResolveSelection(models, saved);

        Assert.Equal(expectedIndex, selection.Index);
        Assert.Equal(expectedLabel, selection.Label);
    }

    /// <summary>A restored model uses its localized default tag only after discovery finds the exact ID.</summary>
    [Fact]
    public void ResolveSelection_RestoredDefaultDisplaysLocalizedLabel()
    {
        const string saved = "saved-id";
        LlmTextModel model = new(saved, "Restored", true, false, false, false, IsDefault: true);

        Assert.Equal((-1, saved), ModelDropdownUI.ResolveSelection([], saved));
        Assert.Equal((0, "Restored" + Resources.DefaultTag), ModelDropdownUI.ResolveSelection([model], saved));
    }
}
