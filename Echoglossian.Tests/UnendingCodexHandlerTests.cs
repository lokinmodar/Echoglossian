// <copyright file="UnendingCodexHandlerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections.Generic;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.Translators;
using Xunit;
using Entry = Echoglossian.NativeUI.AddonHandlers.Common.UnendingCodexHandler.Entry;
using Selection = Echoglossian.NativeUI.AddonHandlers.Common.UnendingCodexHandler.Selection;

namespace Echoglossian.Tests;

/// <summary>Checks whole-entry selection independently of native layout.</summary>
public sealed class UnendingCodexHandlerTests
{
    /// <summary>Accepts a complete game newline and rejects a truncated macro before matching.</summary>
    [Fact]
    public void ReadSource_OnlyDecodesCompleteSeStringPayloads()
    {
        Assert.Equal("A\nB", UnendingCodexHandler.ReadSource([65, 2, 16, 1, 3, 66], "fallback").ReplaceLineEndings("\n"));
        Assert.Empty(UnendingCodexHandler.ReadSource([65, 2, 16], "fallback"));
        Assert.Equal("A", UnendingCodexHandler.ReadSource([65], "A"));
    }

    /// <summary>Rejects partial redraws and reuses the same identity when reopening a page.</summary>
    [Fact]
    public void SelectEntry_RequiresCurrentPairAcrossSwitchAndReopen()
    {
        var entries = new Dictionary<string, Entry> { ["A\nA"] = new(2, 4, "First"), ["B"] = new(6, 7, "Second") };
        var nodes = new Dictionary<string, string> { ["1:0"] = "First", ["2:0"] = "A\r\nA" };
        var first = Assert.IsType<Selection>(UnendingCodexHandler.SelectEntry(entries, nodes));
        Assert.Equal(new Entry(2, 4, "First"), first.Entry);
        nodes["1:0"] = "Second";
        Assert.Null(UnendingCodexHandler.SelectEntry(entries, nodes));
        nodes["2:0"] = "B";
        var second = Assert.IsType<Selection>(UnendingCodexHandler.SelectEntry(entries, nodes));
        Assert.Equal(new Entry(6, 7, "Second"), second.Entry);
        Assert.False(second.Matches(new(new(), new(), new() { ["1:0"] = "First", ["2:0"] = "A\r\nA" })));
        nodes.Clear();
        Assert.Null(UnendingCodexHandler.SelectEntry(entries, nodes));
        nodes["99:2"] = "A\nA";
        nodes["12:1"] = "First";
        var reopened = Assert.IsType<Selection>(UnendingCodexHandler.SelectEntry(entries, nodes));
        Assert.Equal(first.BuildSource().Serialize(), reopened.BuildSource().Serialize());
        Assert.Equal(("12:1", "99:2"), (reopened.TitleKey, reopened.BodyKey));
    }

    /// <summary>Never admits an ambiguous list label, duplicate body, or unmatched entry.</summary>
    [Theory]
    [InlineData("First")]
    [InlineData("A")]
    [InlineData("B")]
    public void SelectEntry_RejectsAmbiguousNodes(string duplicate)
    {
        var entries = new Dictionary<string, Entry> { ["A"] = new(2, 4, "First"), ["B"] = new(6, 7, "Second") };
        var nodes = new Dictionary<string, string> { ["1:0"] = "First", ["2:0"] = "A", ["3:0"] = duplicate };
        Assert.Null(UnendingCodexHandler.SelectEntry(entries, nodes));
    }

    /// <summary>Only publishes a complete entry, preserving blank paragraphs and current node keys.</summary>
    [Fact]
    public void Project_RejectsMissingOrEmptyParagraphsAndKeepsLineBreaks()
    {
        var selected = new Selection(new(20, 22, "Title"), "8:0", "8:1", "One\r\n\r\nTwo");
        var source = selected.BuildSource();
        Assert.Equal(3, source.TextNodes.Count);
        Assert.Equal("Title", source.TextNodes["s20"]);
        Assert.Equal("One", source.TextNodes["s22:000"]);
        Assert.Equal("Two", source.TextNodes["s22:002"]);
        var translated = new DbFirstGameWindowPayload(new(), new(), new() { ["s20"] = "Título", ["s22:000"] = "Um" });
        Assert.True(selected.Project(translated).IsEmpty);
        translated.TextNodes["s22:002"] = " ";
        Assert.True(selected.Project(translated).IsEmpty);
        translated.TextNodes["s22:002"] = "Dois";
        var page = selected.Project(translated);
        Assert.Equal("Título", page.TextNodes["8:0"]);
        Assert.Equal("Um\n\nDois", page.TextNodes["8:1"]);
        translated.TextNodes.Remove("s20");
        Assert.True(selected.Project(translated).IsEmpty);
    }

    /// <summary>Preserves both row identity and actual source content in the lookup.</summary>
    [Fact]
    public void BuildSource_DistinguishesSameLabelsAndRevisedText()
    {
        var first = new Selection(new(2, 4, "Name"), "1:0", "2:0", "Original");
        var another = first with { Entry = new Entry(6, 7, "Name") };
        var revised = first with { Body = "Revised" };
        Assert.NotEqual(first.BuildSource().Serialize(), another.BuildSource().Serialize());
        Assert.NotEqual(first.BuildSource().Serialize(), revised.BuildSource().Serialize());
    }

    /// <summary>Exercises real GameWindow batching with a deterministic local provider.</summary>
    [Fact]
    public async Task TranslatePayloadAsync_LongEntryKeepsParagraphsAcrossBatches()
    {
        var lines = Enumerable.Range(1, 5).Select(index => $"Part {index} " + new string('a', 900));
        var body = string.Join("\n\n", lines);
        var entry = new Selection(new(2, 4, "Book"), "1:0", "2:0", body);
        var source = entry.BuildSource();
        var provider = new CodexTranslator();
        var service = new TranslationService(text => text, provider);
        var translated = await GenericAddonHandlerHelper.TranslatePayloadAsync(
            source.AtkValues,
            source.StringArrayValues,
            source.TextNodes,
            source.AtkValues,
            source.StringArrayValues,
            source.TextNodes,
            new SourceClientLanguage("en", "en"),
            "pt-BR",
            service);

        Assert.True(translated.HasValue);
        Assert.Equal(2, provider.Requests.Count);
        Assert.All(provider.Requests, request => Assert.InRange(request.Length, 1, 4000));
        var page = entry.Project(translated.Value);
        Assert.Equal("Livro", page.TextNodes["1:0"]);
        Assert.Equal(body.Replace("Part", "Parte"), page.TextNodes["2:0"]);
    }

    /// <summary>Records provider batches without network access.</summary>
    private sealed class CodexTranslator : ITranslator
    {
        /// <summary>Gets the batches sent by the shared GameWindow pipeline.</summary>
        internal List<string> Requests { get; } = [];

        /// <inheritdoc/>
        public string Translate(string text, string sourceLanguage, string targetLanguage)
        {
            this.Requests.Add(text);
            return text.Replace("Book", "Livro").Replace("Part", "Parte");
        }

        /// <inheritdoc/>
        public Task<string?> TranslateAsync(string text, string sourceLanguage, string targetLanguage)
        {
            return Task.FromResult<string?>(this.Translate(text, sourceLanguage, targetLanguage));
        }
    }
}
