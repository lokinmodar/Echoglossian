// <copyright file="LocalizationPackageStoreTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Collections;

using Echoglossian.LocalizationPackages;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Exercises package ownership and rollback with a disposable SQLite file per test.</summary>
public sealed class LocalizationPackageStoreTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("EchoglossianPackages-");

    /// <summary>Opening an unconfigured plugin and removing an absent package do not create files.</summary>
    [Fact]
    public async Task LoadAsync_EmptyDirectory_LeavesStorageUntouched()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        Assert.Empty(await store.LoadAsync(CancellationToken.None));
        await store.RemoveAsync("missing", CancellationToken.None);
        Assert.Empty(this.directory.GetFiles());
    }

    /// <summary>Reopening preserves metadata and distinct families sharing a row ID, including partial fields.</summary>
    [Fact]
    public async Task InstallAsync_Reopen_PreservesFieldsInSeparateFile()
    {
        var path = Path.Combine(this.directory.FullName, "config;local");
        var store = new LocalizationPackageStore(path);
        var package = Sample();
        await store.InstallAsync(package, CancellationToken.None);

        Assert.Equal(Path.Combine(path, "LocalizationPackages.sqlite"), Assert.Single(Directory.GetFiles(path)));
        var reopened = new LocalizationPackageStore(path);
        var result = Assert.Single(await reopened.LoadAsync(CancellationToken.None));
        result.Should().BeEquivalentTo(package);
    }

    /// <summary>Retrying an installed revision cannot mutate its metadata or translations.</summary>
    [Fact]
    public async Task InstallAsync_SameIdAndVersion_KeepsFirstImport()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var original = Sample();
        await store.InstallAsync(original, CancellationToken.None);
        var retry = await store.InstallAsync(original with { DisplayName = "Changed", Fields = [] }, CancellationToken.None);
        Assert.Single(retry).Should().BeEquivalentTo(original);

        var result = Assert.Single(await store.LoadAsync(CancellationToken.None));
        result.Should().BeEquivalentTo(original);
    }

    /// <summary>Only the selected ID is replaced, including removal of fields no longer covered.</summary>
    [Fact]
    public async Task InstallAsync_NewVersion_ReplacesOnlyOwnedFields()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var original = Sample();
        var other = original with { Id = "other" };
        var replacement = original with
        {
            Version = "2.0",
            GameVersion = "7.4",
            Fields = [original.Fields[0] with { Name = "Atualizado" }],
        };
        await store.InstallAsync(original, CancellationToken.None);
        await store.InstallAsync(other, CancellationToken.None);
        var snapshot = await store.InstallAsync(replacement, CancellationToken.None);
        snapshot.Should().BeEquivalentTo(new[] { replacement, other });

        var result = await store.LoadAsync(CancellationToken.None);
        result.Should().BeEquivalentTo(new[] { replacement, other });
    }

    /// <summary>A read failure must roll back the requested change before publishing a new installation list.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Commit_UnreadableSibling_RollsBackRemovalAndReplacement(bool remove)
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var original = Sample();
        await store.InstallAsync(original, CancellationToken.None);
        await store.InstallAsync(original with { Id = "other" }, CancellationToken.None);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(this.directory.FullName, "LocalizationPackages.sqlite"),
            Pooling = false,
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE PackageFields SET ReferenceId = -1 WHERE PackageId = 'other' AND Family = 'MainCommandCategory'";
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        await Assert.ThrowsAsync<OverflowException>(() => remove
            ? store.RemoveAsync(original.Id, CancellationToken.None)
            : store.InstallAsync(original with { Version = "2.0", Fields = [] }, CancellationToken.None));
        command.CommandText = "DELETE FROM PackageFields WHERE PackageId = 'other' AND ReferenceId = -1";
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        var saved = await store.LoadAsync(CancellationToken.None);
        saved.Single(p => p.Id == original.Id).Should().BeEquivalentTo(original);
    }

    /// <summary>A conflicting row in a later revision rolls back its header, deletion and prior inserts.</summary>
    [Fact]
    public async Task InstallAsync_DuplicateReference_RollsBackReplacement()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var original = Sample();
        await store.InstallAsync(original, CancellationToken.None);
        var first = original.Fields[0] with { Name = "Alterado" };
        var invalid = original with
        {
            Version = "2.0",
            Fields = [first, first with { SourceHash = new string('D', 64) }],
        };

        var failure = await Assert.ThrowsAsync<SqliteException>(() =>
            store.InstallAsync(invalid, CancellationToken.None));
        Assert.Equal(19, failure.SqliteErrorCode);
        var result = Assert.Single(await store.LoadAsync(CancellationToken.None));
        result.Should().BeEquivalentTo(original);
    }

    /// <summary>Cancellation while writing a replacement preserves the previous revision after reopen.</summary>
    [Fact]
    public async Task InstallAsync_CancellationDuringInsert_RollsBackReplacement()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var original = Sample();
        await store.InstallAsync(original, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var replacement = original with
        {
            Version = "2.0",
            Fields = new CancellingFields(original.Fields, cancellation),
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.InstallAsync(replacement, cancellation.Token));
        var reopened = new LocalizationPackageStore(this.directory.FullName);
        var result = Assert.Single(await reopened.LoadAsync(CancellationToken.None));
        result.Should().BeEquivalentTo(original);
    }

    /// <summary>Cancelled reads and deletions cannot publish an empty result or remove data.</summary>
    [Fact]
    public async Task RemoveAsync_PreCancelled_PreservesInstallation()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var package = Sample();
        await store.InstallAsync(package, CancellationToken.None);
        var cancelled = new CancellationToken(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.LoadAsync(cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RemoveAsync(package.Id, cancelled));
        var result = Assert.Single(await store.LoadAsync(CancellationToken.None));
        result.Should().BeEquivalentTo(package);
    }

    /// <summary>Deletion cascades only to owned rows and permits reinstallation with the same identities.</summary>
    [Fact]
    public async Task RemoveAsync_SharedReferences_DeletesOnlyOwnedRows()
    {
        var store = new LocalizationPackageStore(this.directory.FullName);
        var first = Sample();
        var second = first with { Id = "other" };
        await store.InstallAsync(first, CancellationToken.None);
        await store.InstallAsync(second, CancellationToken.None);

        await store.RemoveAsync("' OR 1=1 --", CancellationToken.None);
        (await store.LoadAsync(CancellationToken.None)).Should().HaveCount(2);
        var removed = await store.RemoveAsync(first.Id, CancellationToken.None);
        Assert.Single(removed).Should().BeEquivalentTo(second);
        await store.RemoveAsync(first.Id, CancellationToken.None);
        var remaining = Assert.Single(await store.LoadAsync(CancellationToken.None));
        remaining.Should().BeEquivalentTo(second);

        await store.InstallAsync(first, CancellationToken.None);
        (await store.LoadAsync(CancellationToken.None)).Should().BeEquivalentTo(new[] { first, second });
    }

    /// <inheritdoc />
    public void Dispose() => this.directory.Delete(recursive: true);

    /// <summary>Creates a package containing only synthetic data.</summary>
    /// <returns>A complete field, a name-only field and a description-only field.</returns>
    private static InstalledPackage Sample() => new(
        "sample", "1.0", "Coleção d'Exemplo", "en", "pt-BR", "7.3",
        [
            new PackageField("MainCommand", 1, new string('A', 64), "Ação", "Linha 1\nLinha 2"),
            new PackageField("MainCommandCategory", 1, new string('B', 64), "Menu", null),
            new PackageField("MainCommand", uint.MaxValue, new string('C', 64), null, "Descrição"),
        ]);

    /// <summary>Requests cancellation deterministically after the first insert, without timing assumptions.</summary>
    private sealed class CancellingFields(
        IReadOnlyList<PackageField> fields, CancellationTokenSource cancellation) : IReadOnlyList<PackageField>
    {
        /// <inheritdoc />
        public int Count => fields.Count;

        /// <inheritdoc />
        public PackageField this[int index] => fields[index];

        /// <inheritdoc />
        public IEnumerator<PackageField> GetEnumerator()
        {
            foreach (var field in fields)
            {
                yield return field;
                cancellation.Cancel();
            }
        }

        /// <inheritdoc />
        IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
    }
}
