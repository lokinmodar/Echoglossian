// <copyright file="GubalPackageImporterTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Echoglossian.LocalizationPackages;
using Echoglossian.Cache;
using Echoglossian.NativeUI.AddonHandlers.Common;
using Echoglossian.NativeUI.Helpers;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises local Gubal import with tiny independent synthetic resources.</summary>
public sealed class GubalPackageImporterTests : IDisposable
{
    private const string Version = "2026.11.25.0000.0000";
    private const string Previous = "2026.10.25.0000.0000";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("EchoglossianGubal-");

    /// <summary>Checks both representations against the same local source row identities.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_MatchingGame_BindsCommandAndCategoryToLocalSource(bool release)
    {
        var source = CreateSource();
        var (package, accepted, skipped) = await GubalPackageImporter.ReadAsync(
            this.WriteInput(release), release, source, ReadOriginal, CancellationToken.None);
        Assert.Equal(3, accepted);
        Assert.Equal(0, skipped);
        Assert.Equal("pt-BR", package.TargetLanguage);
        Assert.Equal("en", package.SourceLanguage);
        Assert.Equal(Version, package.GameVersion);
        Assert.Equal("Sample", package.DisplayName);
        Assert.Collection(package.Fields,
            command =>
            {
                Assert.Equal("MainCommandText", command.Family);
                Assert.Equal(12u, command.ReferenceId);
                Assert.Equal("Menu", command.Name);
                Assert.Equal("Aç", command.Description);
                Assert.Equal(Echoglossian.ComputeMainCommandSourceContentHash(source.Rows[(command.Family, 12)]),
                    command.SourceHash);
            },
            category =>
            {
                Assert.Equal("MainCommandCategoryText", category.Family);
                Assert.Equal(1u, category.ReferenceId);
                Assert.Equal("Ação", category.Name);
                Assert.Null(category.Description);
                Assert.Equal(source.Rows[(category.Family, 1)].ComputeSourceContentHash(), category.SourceHash);
            });
    }

    /// <summary>Counts unsupported formatting and unknown row identities without discarding valid fields.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadAsync_UnusableField_ReportsSkippedCountAndKeepsCoveredRows(bool release)
    {
        var source = CreateSource();
        var path = this.WriteInput(release, categoryLabel: ReadOnlySeString.FromMacroString("<switchplatform(1)>"));
        var (package, accepted, skipped) = await GubalPackageImporter.ReadAsync(
            path, release, source, ReadOriginal, CancellationToken.None);
        Assert.Equal(2, accepted);
        Assert.Equal(1, skipped);
        Assert.Equal("MainCommandText", Assert.Single(package.Fields).Family);

        var withoutCategory = source with { Rows = source.Rows.Where(pair => pair.Key.Id == 12).ToDictionary() };
        var missing = await GubalPackageImporter.ReadAsync(
            path, release, withoutCategory, ReadOriginal, CancellationToken.None);
        Assert.Equal(1, missing.Skipped);
        Assert.Equal(package.Fields, missing.Package.Fields);
    }

    /// <summary>Retains category styling across import, restart, shape projection and adjacent plain-label normalization.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadAsync_StyledCategory_RetainsBytesWithoutPersistingMacroTextInGameWindow(bool release)
    {
        var source = CreateSource();
        var label = new SeStringBuilder().PushColorType(44).AppendBold("Ação").PopColorType().ToReadOnlySeString();
        var (package, _, _) = await GubalPackageImporter.ReadAsync(
            this.WriteInput(release, categoryLabel: label), release, source, ReadOriginal, CancellationToken.None);
        var store = new LocalizationPackageStore(this.directory.FullName);
        await store.InstallAsync(package, CancellationToken.None);
        var saved = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal(label.ToMacroString(), saved.Fields.Single(f => f.Family == "MainCommandCategoryText").Name);
        var scope = new TranslationReuseScope("en", "pt-BR", 0, false);
        var live = new DbFirstGameWindowPayload(new() { [3] = "Character", [4] = "Duty" }, [], new(StringComparer.Ordinal));
        try
        {
            ReferenceTextCacheRegistry.PublishPackage(new PackageProjection(saved, source));
            Assert.True(MainCommandCanonicalTextResolver.TryResolveTranslatedCategoryIntMap(
                live.AtkValues, scope, source.GameVersion, out var titles, out var formatted));
            Assert.Equal("Ação", titles[3]);
            Assert.NotNull(formatted);
            Assert.Equal(3, Assert.Single(formatted).Key);
            var payload = new DbFirstGameWindowPayload(titles, [], new(StringComparer.Ordinal)) { FormattedAtkValues = formatted };
            var normalized = NativeReplacementTextNormalizationHelper.NormalizePayload(
                payload.ProjectToShape(live), text => text.ToUpperInvariant());
            Assert.Equal("Ação", normalized.AtkValues[3]);
            Assert.Equal("DUTY", normalized.AtkValues[4]);
            Assert.Equal(label.Data.ToArray(), normalized.FormattedAtkValues![3].Data.ToArray());
            Assert.Equal((normalized with { FormattedAtkValues = null }).Serialize(), normalized.Serialize());
            Assert.DoesNotContain('<', normalized.Serialize());
        }
        finally
        {
            ReferenceTextCacheRegistry.PublishPackage(null);
        }
    }

    /// <summary>All version disagreements supply both versions before any resource verification or install.</summary>
    [Theory]
    [InlineData("gubal-manifest.json")]
    [InlineData("coverage.json")]
    [InlineData("MainCommand.json")]
    [InlineData("MainCommandCategory.json")]
    public async Task ReadAsync_MismatchedVersion_ReportsRequiredAndInstalled(string mismatch)
    {
        bool release = mismatch == "gubal-manifest.json";
        var error = await Assert.ThrowsAsync<PackageVersionException>(() =>
            GubalPackageImporter.ReadAsync(this.WriteInput(release, mismatch), release, CreateSource(),
                (_, _) => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Equal(Previous, error.Required);
        Assert.Equal(Version, error.Installed);
    }

    /// <summary>Matching version text cannot bypass file-integrity or target-language checks.</summary>
    [Fact]
    public async Task ReadAsync_ForeignSourceOrTarget_RejectsRelease()
    {
        var file = this.WriteInput(true);
        await Assert.ThrowsAsync<InvalidDataException>(() => GubalPackageImporter.ReadAsync(
            file, true, CreateSource(), (_, _) => Task.FromResult<byte[]?>([0]), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => GubalPackageImporter.ReadAsync(
            file, true, CreateSource() with { TargetLanguage = "es" }, ReadOriginal, CancellationToken.None));
    }

    /// <summary>Injected expressions remain uncovered, while a modified checkout gets a new revision.</summary>
    [Fact]
    public async Task ReadAsync_ChangedCheckout_SkipsMacrosAndUpdatesRevision()
    {
        var folder = this.WriteInput(false);
        var (first, _, _) = await GubalPackageImporter.ReadAsync(folder, false, CreateSource(), ReadOriginal, CancellationToken.None);
        var file = Path.Combine(folder, "corpus", "flat", "MainCommand.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("Menu", "<switchplatform(1)>"));
        var (second, accepted, skipped) = await GubalPackageImporter.ReadAsync(folder, false, CreateSource(), ReadOriginal, CancellationToken.None);
        Assert.Equal(2, accepted);
        Assert.Equal(1, skipped);
        Assert.Equal(first.Id, second.Id);
        Assert.NotEqual(first.Version, second.Version);
        Assert.Null(second.Fields[0].Name);
        Assert.Equal("Aç", second.Fields[0].Description);
    }

    /// <summary>Runs installation, an explicit activation, failed replacement, restart and removal on one isolated store.</summary>
    [Fact]
    public async Task PackageRuntime_MismatchPreservesActiveRevisionAndRestartRequiresNoArchive()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var config = new Config { UseCustomLocalizationPackage = true };
        var source = CreateSource();
        string target = source.TargetLanguage;
        try
        {
            await using (var runtime = new LocalizationPackageRuntime(store, _ => source, ReadOriginal))
            {
                string release = this.WriteInput(true);
                runtime.Install(release, true, target);
                runtime.Remove(new InstalledPackage("ignored", "1", "Other", "en", target, Version, []));
                Assert.False(runtime.Tick(config, target));
                await runtime.PendingWork;
                Assert.True(runtime.Tick(config, target));
                runtime.Refresh(config, target);
                Assert.Equal((3, 0), runtime.LastValidation);
                Assert.Null(ReferenceTextCacheRegistry.ActivePackage);
                var installed = Assert.Single(runtime.Installed);
                runtime.Select(installed, target);
                Assert.True(runtime.Tick(config, target));
                var active = ReferenceTextCacheRegistry.ActivePackage;
                Assert.Same(installed, active?.Package);
                File.Delete(release);
                runtime.Install(this.WriteInput(false, "coverage.json"), false, target);
                Assert.False(runtime.Tick(config, target));
                await runtime.PendingWork;
                Assert.False(runtime.Tick(config, target));
                Assert.Equal(Previous, runtime.VersionMismatch?.Required);
                Assert.Equal(Version, runtime.VersionMismatch?.Installed);
                Assert.Null(runtime.LastValidation);
                Assert.Same(active, ReferenceTextCacheRegistry.ActivePackage);
                runtime.DismissVersionMismatch();
                Assert.Null(runtime.VersionMismatch);
                Assert.Equal(installed.Version, Assert.Single(await store.LoadAsync(CancellationToken.None)).Version);
            }

            ReferenceTextCacheRegistry.PublishPackage(null);
            var snapshot = config.CreatePersistenceSnapshot();
            config.SelectLocalizationPackage(target, null);
            var saved = Newtonsoft.Json.JsonConvert.DeserializeObject<Config>(
                Newtonsoft.Json.JsonConvert.SerializeObject(snapshot))!;
            await using var restarted = new LocalizationPackageRuntime(store, _ => source, ReadOriginal);
            await restarted.LoadAsync(CancellationToken.None);
            restarted.Refresh(saved, target);
            var restored = Assert.Single(restarted.Installed);
            Assert.Same(restored, ReferenceTextCacheRegistry.ActivePackage?.Package);
            restarted.Refresh(saved, "de");
            Assert.Null(ReferenceTextCacheRegistry.ActivePackage);
            restarted.Refresh(saved, target);
            Assert.Same(restored, ReferenceTextCacheRegistry.ActivePackage?.Package);
            restarted.Remove(restored);
            Assert.False(restarted.Tick(saved, target));
            await restarted.PendingWork;
            Assert.True(restarted.Tick(saved, target));
            restarted.Refresh(saved, target);
            Assert.Null(ReferenceTextCacheRegistry.ActivePackage);
            Assert.Empty(saved.ActiveLocalizationPackages);
            Assert.Empty(await store.LoadAsync(CancellationToken.None));
        }
        finally
        {
            ReferenceTextCacheRegistry.PublishPackage(null);
        }
    }

    /// <summary>Reports a patch mismatch once, even if unrelated UI settings refresh repeatedly.</summary>
    [Fact]
    public async Task PackageRuntime_GameUpdated_ReportsSavedVersionOnceAndLeavesInstallationIntact()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var source = CreateSource();
        var (package, _, _) = await GubalPackageImporter.ReadAsync(
            this.WriteInput(false), false, source, ReadOriginal, CancellationToken.None);
        await store.InstallAsync(package, CancellationToken.None);
        var config = new Config { UseCustomLocalizationPackage = true };
        config.SelectLocalizationPackage(source.TargetLanguage, package.Id);
        await using var runtime = new LocalizationPackageRuntime(store, _ => source with { GameVersion = Previous }, ReadOriginal);
        await runtime.LoadAsync(CancellationToken.None);
        runtime.Refresh(config, source.TargetLanguage);
        Assert.Null(ReferenceTextCacheRegistry.ActivePackage);
        Assert.Equal(Version, runtime.VersionMismatch?.Required);
        Assert.Equal(Previous, runtime.VersionMismatch?.Installed);
        runtime.DismissVersionMismatch();
        runtime.Refresh(config, source.TargetLanguage);
        Assert.Null(runtime.VersionMismatch);
        Assert.Single(runtime.Installed);
    }

    /// <summary>Deletes only this test's generated data.</summary>
    public void Dispose() => this.directory.Delete(recursive: true);

    /// <summary>Creates detached runtime identities for two sheets.</summary>
    internal static PackageSource CreateSource() => new(Version, "pt-BR",
        new Dictionary<(string, uint), ReferenceTextCanonicalPayload>
        {
            [("MainCommandText", 12)] = new() { ReferenceId = 12, Name = "Open", Description = "Open the menu", IconId = 4 },
            [("MainCommandCategoryText", 1)] = new() { ReferenceId = 1, Name = "Character", ReferenceKind = "MainCommandCategory" },
        });

    /// <summary>Simulates the fixed set of original game resources without opening game files.</summary>
    private static Task<byte[]?> ReadOriginal(string path, CancellationToken token) =>
        Task.FromResult<byte[]?>(Encoding.UTF8.GetBytes(path));

    /// <summary>Builds a synthetic release or checkout with an optional mismatched version.</summary>
    private string WriteInput(bool release, string mismatch = "", ReadOnlySeString? categoryLabel = null)
    {
        var folder = this.directory.FullName;
        var category = categoryLabel ?? ReadOnlySeString.FromText("Ação");
        if (release)
        {
            string file = Path.Combine(folder, "sample.zip");
            using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
            var sources = new[] { "exd/maincommand.exh", "exd/maincommand_0_en.exd", "exd/maincommandcategory.exh", "exd/maincommandcategory_0_en.exd" }
                .ToDictionary(key => key, key => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
            WriteEntry(zip, "gubal-manifest.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                name = "Sample", language = "pt-BR", translationVersion = "2026.12.24.0048",
                gameVersion = mismatch.Length == 0 ? Version : Previous,
            }));
            WriteEntry(zip, "gubal-compatibility.json", JsonSerializer.SerializeToUtf8Bytes(new { version = 1, sources }));
            WriteEntry(zip, "exd/maincommand_0_en.exd", GubalMainCommandProbeTests.Page);
            var page = Convert.FromHexString(
                "4558444600020000000000080000001600000000000000000000000000000000" +
                "00000001000000280000001000010000000000000000");
            Array.Resize(ref page, page.Length + category.Data.Length + 2);
            BinaryPrimitives.WriteInt32BigEndian(page.AsSpan(12), page.Length - 40);
            BinaryPrimitives.WriteInt32BigEndian(page.AsSpan(40), page.Length - 46);
            category.Data.Span.CopyTo(page.AsSpan(54));
            WriteEntry(zip, "exd/maincommandcategory_0_en.exd", page);
            return file;
        }

        var flat = Directory.CreateDirectory(Path.Combine(folder, "corpus", "flat")).FullName;
        File.WriteAllText(Path.Combine(folder, "pack.json"), """{"name":"Sample","language":"pt-BR"}""");
        File.WriteAllText(Path.Combine(folder, "coverage.json"),
            JsonSerializer.Serialize(new { gameVersion = mismatch == "coverage.json" ? Previous : Version }));
        foreach (var sheet in new[] { "MainCommand", "MainCommandCategory" })
        {
            string file = sheet + ".json";
            var entries = sheet == "MainCommand"
                ? new[] { ("MainCommand#12.5", "Menu"), ("MainCommand#12.6", "Aç") }
                : [("MainCommandCategory#1", category.ToMacroString())];
            File.WriteAllText(Path.Combine(flat, file), JsonSerializer.Serialize(new
            {
                sheet,
                gameVersion = file == mismatch ? Previous : Version,
                entries = entries.Select(pair => new { gameKey = pair.Item1, hash = "0123456789ABCDEF", target = pair.Item2 }),
            }));
        }

        return folder;
    }

    /// <summary>Writes one synthetic local ZIP member.</summary>
    private static void WriteEntry(ZipArchive zip, string path, byte[] data)
    {
        using var entry = zip.CreateEntry(path).Open();
        entry.Write(data);
    }
}
