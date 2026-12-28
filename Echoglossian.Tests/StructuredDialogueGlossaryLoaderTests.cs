// <copyright file="StructuredDialogueGlossaryLoaderTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text.Json;

using Echoglossian.Translators;
using Echoglossian.Translators.Helpers;
using FluentAssertions;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers the first-pass structured dialogue glossary loader.
/// </summary>
public class StructuredDialogueGlossaryLoaderTests
{
    /// <summary>
    ///     Ensures glossary files can be loaded asynchronously from disk.
    /// </summary>
    /// <returns>A task that completes when the file load finishes.</returns>
    [Fact]
    public async Task LoadFromFileAsync_ShouldLoadExistingGlossaryFile()
    {
        var filePath = Path.Combine(
            Path.GetTempPath(),
            $"{nameof(StructuredDialogueGlossaryLoaderTests)}-{Guid.NewGuid():N}.json");

        try
        {
            await File.WriteAllTextAsync(
                filePath,
                """
                [
                  {
                    "source_text": "スフェーン",
                    "target_text": "Sphene"
                  }
                ]
                """);

            var result = await StructuredDialogueGlossaryLoader.LoadFromFileAsync(
                filePath,
                CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            result.Entries.Should().ContainSingle();
            result.Entries[0].TargetText.Should().Be("Sphene");
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    /// <summary>
    ///     Ensures asynchronous file loading honors cancellation before doing
    ///     any disk work.
    /// </summary>
    /// <returns>A task that completes when cancellation is observed.</returns>
    [Fact]
    public async Task LoadFromFileAsync_WithCanceledToken_ThrowsOperationCanceledException()
    {
        var filePath = Path.Combine(
            Path.GetTempPath(),
            $"{nameof(StructuredDialogueGlossaryLoaderTests)}-{Guid.NewGuid():N}.json");
        using var cancellationTokenSource = new CancellationTokenSource();

        try
        {
            await File.WriteAllTextAsync(
                filePath,
                """
                [
                  {
                    "source_text": "Krile",
                    "target_text": "Krile"
                  }
                ]
                """);
            cancellationTokenSource.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(
                () => StructuredDialogueGlossaryLoader.LoadFromFileAsync(
                    filePath,
                    cancellationTokenSource.Token));
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    /// <summary>
    ///     Ensures the loader accepts a root JSON array of glossary rows.
    /// </summary>
    [Fact]
    public void LoadFromJson_ShouldAcceptArrayRoot()
    {
        var json =
            """
            [
              {
                "source_text": "スフェーン",
                "target_text": "Sphene",
                "comment": "Character name",
                "source_language": "ja-JP",
                "target_language": "en-US"
              }
            ]
            """;

        var result = StructuredDialogueGlossaryLoader.LoadFromJson(json);

        result.Succeeded.Should().BeTrue();
        result.Entries.Should().ContainSingle();
        result.Entries[0].SourceText.Should().Be("スフェーン");
        result.Entries[0].TargetText.Should().Be("Sphene");
        result.Entries[0].OutputMatch.Should().BeNull();
        result.SkippedEntryCount.Should().Be(0);
    }

    /// <summary>
    ///     Ensures optional output variants work with both row formats and
    ///     stay out of the structured request sent to LLM providers.
    /// </summary>
    [Fact]
    public void LoadFromJson_ShouldKeepOutputMatchLocal()
    {
        var result = StructuredDialogueGlossaryLoader.LoadFromJson(
            """
            [
              { "source_text": "Crystal", "target_text": "Aetheryte", "output_match": " aether crystal " },
              { "source": "Gate", "target": "Portal", "output_match": " " },
              { "target": "Invalid", "output_match": "variant" }
            ]
            """);

        result.Entries.Should().HaveCount(2);
        result.SkippedEntryCount.Should().Be(1);
        result.Entries[0].OutputMatch.Should().Be("aether crystal");
        result.Entries[1].OutputMatch.Should().BeNull();

        var request = StructuredDialogueTranslationRequestBuilder.Build(
            "Crystal",
            "English",
            "Portuguese",
            TranslationSurfaceGroup.Dialogue,
            glossary: result.Entries);
        var payload = StructuredDialogueOpenAiToolHelper.SerializeRequestPayload(request);
        using var actual = JsonDocument.Parse(payload);
        using var expected = JsonDocument.Parse(
            """
            [
              {"source_text":"Crystal","target_text":"Aetheryte","comment":null,"source_language":null,"target_language":null},
              {"source_text":"Gate","target_text":"Portal","comment":null,"source_language":null,"target_language":null}
            ]
            """);
        Assert.True(JsonElement.DeepEquals(
            expected.RootElement, actual.RootElement.GetProperty("glossary")));
    }

    /// <summary>
    ///     Ensures the loader accepts an object document with an entries array
    ///     and skips malformed rows instead of failing the whole document.
    /// </summary>
    [Fact]
    public void LoadFromJson_ShouldAcceptDocumentObjectAndSkipMalformedRows()
    {
        var json =
            """
            {
              "schema_version": "1.0",
              "entries": [
                {
                  "source": "アレクサンドリア",
                  "target": "Alexandria"
                },
                {
                  "source_text": "",
                  "target_text": "Invalid"
                }
              ]
            }
            """;

        var result = StructuredDialogueGlossaryLoader.LoadFromJson(json);

        result.Succeeded.Should().BeTrue();
        result.Entries.Should().ContainSingle();
        result.Entries[0].SourceText.Should().Be("アレクサンドリア");
        result.Entries[0].TargetText.Should().Be("Alexandria");
        result.SkippedEntryCount.Should().Be(1);
    }

    /// <summary>
    ///     Ensures invalid root JSON fails with a clear load result.
    /// </summary>
    [Fact]
    public void LoadFromJson_ShouldFailForInvalidRootShape()
    {
        var json =
            """
            {
              "schema_version": "1.0"
            }
            """;

        var result = StructuredDialogueGlossaryLoader.LoadFromJson(json);

        result.Succeeded.Should().BeFalse();
        result.Entries.Should().BeEmpty();
        result.FailureDetail.Should().NotBeNullOrWhiteSpace();
    }
}
