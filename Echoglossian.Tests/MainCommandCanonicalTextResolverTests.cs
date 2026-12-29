// <copyright file="MainCommandCanonicalTextResolverTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Cache;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.LocalizationPackages;
using Echoglossian.NativeUI.Helpers;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers canonical MainCommand text resolution used by the live
///     <c>_MainCommand</c> and <c>AddonContextMenuTitle</c> handlers.
/// </summary>
public class MainCommandCanonicalTextResolverTests : IDisposable
{
    private const int TestTranslationEngine = 91042;
    private const string TestTargetLanguage = "fa";
    private const string TestGameVersion = "resolver-test";

    /// <summary>
    ///     Initializes a new instance of the
    ///     <see cref="MainCommandCanonicalTextResolverTests" /> class.
    /// </summary>
    public MainCommandCanonicalTextResolverTests()
    {
        ReferenceTextCacheRegistry.MainCommandTexts.Clear();
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Clear();
    }

    /// <summary>Reuses stable category IDs, keeps swap originals and restores the local choice on deactivation.</summary>
    [Fact]
    public void PackageCategory_ActivationAndRemoval_LeavesLocalRowIntact()
    {
        var source = GubalPackageImporterTests.CreateSource() with { TargetLanguage = TestTargetLanguage };
        var original = source.Rows[(nameof(MainCommandCategoryText), 1)];
        var field = new PackageField(nameof(MainCommandCategoryText), 1, original.ComputeSourceContentHash(), "Pacote", null);
        var package = new InstalledPackage("test", "1", "Test", "en", TestTargetLanguage, source.GameVersion,
            [field, new PackageField(nameof(MainCommandText), 12, new string('0', 64), "Stale", null)]);
        var local = CreateCanonicalMainCommandCategoryTextRow(1, "Character", "Local");
        local.GameVersion = source.GameVersion;
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Update(local);
        var revision = ReferenceTextCacheRegistry.MainCommandCategoryTexts.Revision;
        var projection = new PackageProjection(package, source);
        Assert.Equal(1, projection.Stale);
        Assert.Null(projection.Find(nameof(MainCommandText), 12, CreateScope(), source.GameVersion));
        Assert.Null(projection.Find(field.Family, 1, CreateScope() with { TargetLanguageCode = "es" }, source.GameVersion));
        Assert.Null(projection.Find(field.Family, 1, CreateScope() with { SourceLanguageCode = "ja" }, source.GameVersion));
        ReferenceTextCacheRegistry.PublishPackage(projection);
        Assert.True(ReferenceTextCacheRegistry.MainCommandCategoryTexts.Revision > revision);
        var live = new SortedDictionary<int, string> { [3] = "Visible", [4] = "Duty" };
        Assert.True(MainCommandCanonicalTextResolver.TryResolveTranslatedCategoryIntMap(
            live, CreateScope(), source.GameVersion, out var translated));
        Assert.Equal("Pacote", translated[3]);
        Assert.Equal("Duty", translated[4]);
        Assert.True(MainCommandCanonicalTextResolver.TryResolveOriginalCategoryIntMap(
            translated, CreateScope(), source.GameVersion, out var originals));
        Assert.Equal("Character", originals[3]);
        ReferenceTextCacheRegistry.PublishPackage(null);
        Assert.True(MainCommandCanonicalTextResolver.TryResolveTranslatedCategoryIntMap(
            live, CreateScope(), source.GameVersion, out var restored));
        Assert.Equal("Local", restored[3]);
    }

    /// <summary>
    ///     Ensures live category labels resolve by stable payload-index RowId
    ///     mapping instead of matching the mutable visible text.
    /// </summary>
    [Fact]
    public void TryResolveTranslatedCategoryIntMap_UsesStableCategoryRowId()
    {
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Update(
            CreateCanonicalMainCommandCategoryTextRow(
                categoryId: 1,
                originalName: "Character",
                translatedName: "Personagem"));

        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "Live label does not participate in identity",
            [4] = "Duty",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveTranslatedCategoryIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var translatedValues);

        Assert.True(resolved);
        Assert.Equal("Personagem", translatedValues[3]);
        Assert.Equal("Duty", translatedValues[4]);
    }

    /// <summary>
    ///     Ensures native restoration recovers the canonical category source
    ///     by RowId even when the visible translation changed independently.
    /// </summary>
    [Fact]
    public void TryResolveOriginalCategoryIntMap_RestoresByStableCategoryRowId()
    {
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Update(
            CreateCanonicalMainCommandCategoryTextRow(
                categoryId: 7,
                originalName: "System",
                translatedName: "Sistema"));

        var sourceValues = new SortedDictionary<int, string>
        {
            [9] = "Texto nativo alterado",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveOriginalCategoryIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var originalValues);

        Assert.True(resolved);
        Assert.Equal("System", originalValues[9]);
    }

    /// <summary>
    ///     Ensures only the seven native category payload positions are
    ///     classified as canonical sheet-owned content.
    /// </summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public void IsCanonicalCategoryPayload_RequiresKnownPayloadIndex(
        int payloadIndex,
        bool expected)
    {
        var values = new SortedDictionary<int, string>
        {
            [payloadIndex] = "Visible label",
        };

        Assert.Equal(
            expected,
            MainCommandCanonicalTextResolver.IsCanonicalCategoryPayload(
                values));
    }

    /// <summary>
    ///     Ensures category lookup cannot cross source, target, engine, or
    ///     game-version identity boundaries.
    /// </summary>
    [Theory]
    [InlineData("de", TestTargetLanguage, TestTranslationEngine, TestGameVersion)]
    [InlineData("en", "ja", TestTranslationEngine, TestGameVersion)]
    [InlineData("en", TestTargetLanguage, 91043, TestGameVersion)]
    [InlineData("en", TestTargetLanguage, TestTranslationEngine, "other-version")]
    public void TryResolveTranslatedCategoryIntMap_RejectsDifferentIdentity(
        string sourceLanguage,
        string targetLanguage,
        int translationEngine,
        string gameVersion)
    {
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Update(
            CreateCanonicalMainCommandCategoryTextRow(
                categoryId: 1,
                originalName: "Character",
                translatedName: "Personagem"));
        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "Character",
        };
        var scope = new TranslationReuseScope(
            sourceLanguage,
            targetLanguage,
            translationEngine,
            true);

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveTranslatedCategoryIntMap(
                sourceValues,
                scope,
                gameVersion,
                out var translatedValues);

        Assert.False(resolved);
        Assert.Equal("Character", translatedValues[3]);
    }

    /// <summary>
    ///     Ensures the canonical category pair remains compatible with native,
    ///     overlay-only, and swap presentation semantics.
    /// </summary>
    [Theory]
    [InlineData(
        JournalTranslationDisplayMode.NativeUiTranslation,
        true,
        false)]
    [InlineData(
        JournalTranslationDisplayMode.TooltipTranslation,
        false,
        true)]
    [InlineData(
        JournalTranslationDisplayMode.NativeUiTranslationWithOriginalTooltips,
        true,
        true)]
    public void CanonicalCategoryPair_PreservesDisplayModeContract(
        JournalTranslationDisplayMode displayMode,
        bool writesNativeTranslation,
        bool usesHoverTooltips)
    {
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Update(
            CreateCanonicalMainCommandCategoryTextRow(
                categoryId: 1,
                originalName: "Character",
                translatedName: "Personagem"));
        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "Character",
        };

        Assert.True(MainCommandCanonicalTextResolver
            .TryResolveOriginalCategoryIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var originalValues));
        Assert.True(MainCommandCanonicalTextResolver
            .TryResolveTranslatedCategoryIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var translatedValues));
        Assert.Equal("Character", originalValues[3]);
        Assert.Equal("Personagem", translatedValues[3]);
        Assert.Equal(
            writesNativeTranslation,
            TranslationDisplayModeHelper.WritesNativeTranslation(displayMode));
        Assert.Equal(
            usesHoverTooltips,
            TranslationDisplayModeHelper.UsesHoverTooltips(displayMode));
    }

    /// <summary>
    ///     Ensures integer-keyed payload maps can reuse canonical MainCommand
    ///     translations without requiring an exact persisted GameWindow row.
    /// </summary>
    [Fact]
    public void TryResolveTranslatedIntMap_UsesCanonicalMainCommandText()
    {
        ReferenceTextCacheRegistry.MainCommandTexts.Update(
            CreateCanonicalMainCommandTextRow(
                referenceId: 7001001,
                originalName: "Character",
                translatedName: "شخصیت"));

        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "Character",
            [4] = "Actions & Traits",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveTranslatedIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var translatedValues);

        Assert.True(resolved);
        Assert.Equal("شخصیت", translatedValues[3]);
        Assert.Equal("Actions & Traits", translatedValues[4]);
    }

    /// <summary>
    ///     Ensures integer-keyed payload maps can recover canonical originals
    ///     from visible translated MainCommand labels.
    /// </summary>
    [Fact]
    public void TryResolveOriginalIntMap_UsesCanonicalMainCommandText()
    {
        ReferenceTextCacheRegistry.MainCommandTexts.Update(
            CreateCanonicalMainCommandTextRow(
                referenceId: 7001002,
                originalName: "Journal",
                translatedName: "گزارش"));

        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "گزارش",
            [4] = "Timers",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveOriginalIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var originalValues);

        Assert.True(resolved);
        Assert.Equal("Journal", originalValues[3]);
        Assert.Equal("Timers", originalValues[4]);
    }

    /// <summary>
    ///     Ensures text-node payload maps can reuse canonical MainCommand
    ///     translations for title-only surfaces such as
    ///     <c>AddonContextMenuTitle</c>.
    /// </summary>
    [Fact]
    public void TryResolveTranslatedTextMap_UsesCanonicalMainCommandText()
    {
        ReferenceTextCacheRegistry.MainCommandTexts.Update(
            CreateCanonicalMainCommandTextRow(
                referenceId: 7001003,
                originalName: "Actions & Traits",
                translatedName: "اقدامات و ویژگی\u200cها"));

        var sourceValues = new SortedDictionary<string, string>(
            StringComparer.Ordinal)
        {
            ["17:0"] = "Actions & Traits",
            ["18:0"] = "Unmapped Title",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveTranslatedTextMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var translatedValues);

        Assert.True(resolved);
        Assert.Equal("اقدامات و ویژگی\u200cها", translatedValues["17:0"]);
        Assert.Equal("Unmapped Title", translatedValues["18:0"]);
    }

    /// <summary>
    ///     Ensures canonical resolution reports failure when the cache cannot
    ///     improve any visible MainCommand label.
    /// </summary>
    [Fact]
    public void TryResolveTranslatedIntMap_ReturnsFalse_WhenNothingChanges()
    {
        var sourceValues = new SortedDictionary<int, string>
        {
            [3] = "No Cached Match",
        };

        var resolved = MainCommandCanonicalTextResolver
            .TryResolveTranslatedIntMap(
                sourceValues,
                CreateScope(),
                TestGameVersion,
                out var translatedValues);

        Assert.False(resolved);
        Assert.Equal("No Cached Match", translatedValues[3]);
    }

    /// <summary>
    ///     Creates one canonical MainCommand row using the runtime's
    ///     metadata-sensitive hash semantics.
    /// </summary>
    /// <param name="referenceId">The stable MainCommand row identifier.</param>
    /// <param name="originalName">The original visible name.</param>
    /// <param name="translatedName">The translated visible name.</param>
    /// <returns>The canonical MainCommand row.</returns>
    private static MainCommandText CreateCanonicalMainCommandTextRow(
        uint referenceId,
        string originalName,
        string translatedName)
    {
        var originalPayload = new ReferenceTextCanonicalPayload
        {
            ReferenceId = referenceId,
            IconId = referenceId,
            CategoryId = 1,
            MainCommandCategoryId = 2,
            Unknown0 = 3,
            SortId = referenceId,
            Name = originalName,
        };
        var translatedPayload = new ReferenceTextCanonicalPayload
        {
            ReferenceId = referenceId,
            IconId = referenceId,
            CategoryId = 1,
            MainCommandCategoryId = 2,
            Unknown0 = 3,
            SortId = referenceId,
            Name = originalName,
            TranslatedName = translatedName,
        };

        var row = ReferenceTextPersistenceHelper.CreateCanonicalRow<MainCommandText>(
            originalLang: "en",
            translationLang: TestTargetLanguage,
            translationEngine: TestTranslationEngine,
            gameVersion: TestGameVersion,
            originalPayload,
            translatedPayload);
        row.IconId = originalPayload.IconId;
        row.CategoryId = originalPayload.CategoryId;
        row.MainCommandCategoryId = originalPayload.MainCommandCategoryId;
        row.Unknown0 = originalPayload.Unknown0;
        row.SortId = originalPayload.SortId;
        row.SortOrder = originalPayload.SortOrder;
        row.SourceContentHash = ComputeMainCommandSourceContentHash(
            originalPayload);
        return row;
    }

    /// <summary>
    ///     Creates one canonical MainCommandCategory row for the test scope.
    /// </summary>
    /// <param name="categoryId">
    ///     The stable MainCommandCategory row identifier.
    /// </param>
    /// <param name="originalName">The canonical source label.</param>
    /// <param name="translatedName">The translated label.</param>
    /// <returns>The canonical category row.</returns>
    private static MainCommandCategoryText CreateCanonicalMainCommandCategoryTextRow(
        uint categoryId,
        string originalName,
        string translatedName)
    {
        var originalPayload = new ReferenceTextCanonicalPayload
        {
            ReferenceKind = "MainCommandCategorySheet",
            ReferenceId = categoryId,
            Name = originalName,
        };
        var translatedPayload = new ReferenceTextCanonicalPayload
        {
            ReferenceKind = "MainCommandCategorySheet",
            ReferenceId = categoryId,
            Name = originalName,
            TranslatedName = translatedName,
        };

        return ReferenceTextPersistenceHelper
            .CreateCanonicalRow<MainCommandCategoryText>(
                originalLang: "en",
                translationLang: TestTargetLanguage,
                translationEngine: TestTranslationEngine,
                gameVersion: TestGameVersion,
                originalPayload,
                translatedPayload);
    }

    /// <summary>
    ///     Creates the source-aware canonical lookup scope used by this test.
    /// </summary>
    /// <returns>The test translation reuse scope.</returns>
    private static TranslationReuseScope CreateScope()
    {
        return new TranslationReuseScope(
            "en",
            TestTargetLanguage,
            TestTranslationEngine,
            true);
    }

    /// <summary>
    ///     Computes the metadata-sensitive MainCommand source hash used by the
    ///     canonical cache.
    /// </summary>
    /// <param name="payload">The canonical source payload.</param>
    /// <returns>The stable source hash.</returns>
    private static string ComputeMainCommandSourceContentHash(
        ReferenceTextCanonicalPayload payload)
    {
        var builder = new StringBuilder();
        builder.Append(payload.SchemaVersion)
            .Append('|')
            .Append(payload.ReferenceId)
            .Append('|')
            .Append(payload.IconId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.CategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.MainCommandCategoryId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Unknown0?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.SortId?.ToString() ?? string.Empty)
            .Append('|')
            .Append(payload.Name)
            .Append('|')
            .Append(payload.Description ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        ReferenceTextCacheRegistry.PublishPackage(null);
        ReferenceTextCacheRegistry.MainCommandTexts.Clear();
        ReferenceTextCacheRegistry.MainCommandCategoryTexts.Clear();
    }
}
