// <copyright file="LocalizationPackageStore.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.Persistence;

using Microsoft.Data.Sqlite;

namespace Echoglossian.LocalizationPackages;

/// <summary>Contains the validated translations for one canonical source row.</summary>
/// <param name="Family">The owning sheet family.</param>
/// <param name="ReferenceId">The stable sheet row identifier.</param>
/// <param name="SourceHash">The canonical source content hash.</param>
/// <param name="Name">The translated name, when covered.</param>
/// <param name="Description">The translated description, when covered.</param>
internal sealed record PackageField(
    string Family, uint ReferenceId, string SourceHash, string? Name, string? Description);

/// <summary>Represents one installed package independently of its activation state.</summary>
/// <param name="Id">The stable package identifier.</param>
/// <param name="Version">The installed revision.</param>
/// <param name="DisplayName">The package title.</param>
/// <param name="SourceLanguage">The language of the source rows.</param>
/// <param name="TargetLanguage">The language of the translations.</param>
/// <param name="GameVersion">The source game version at import.</param>
/// <param name="Fields">The package-owned sheet rows.</param>
internal sealed record InstalledPackage(
    string Id, string Version, string DisplayName, string SourceLanguage,
    string TargetLanguage, string GameVersion, IReadOnlyList<PackageField> Fields);

/// <summary>Stores validated packages in a dedicated SQLite database on the import worker.</summary>
/// <param name="directory">The plugin configuration directory.</param>
internal sealed class LocalizationPackageStore(string directory)
{
    private readonly string path = Path.Combine(Path.GetFullPath(directory), "LocalizationPackages.sqlite");

    /// <summary>Reads all installed revisions and their fields in one consistent snapshot.</summary>
    /// <param name="cancellationToken">Cancels loading before publication.</param>
    /// <returns>The complete package list, empty before the first import.</returns>
    internal async Task<IReadOnlyList<InstalledPackage>> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(this.path))
        {
            return [];
        }

        using var connection = this.CreateConnection();
        await OpenAsync(connection, cancellationToken).ConfigureAwait(false);
        return await ReadSnapshotAsync(connection, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Materializes the complete UI snapshot before a pending write is allowed to commit.</summary>
    private static async Task<IReadOnlyList<InstalledPackage>> ReadSnapshotAsync(
        SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT p.Id, p.Version, p.DisplayName, p.SourceLanguage, p.TargetLanguage, p.GameVersion,
                   f.Family, f.ReferenceId, f.SourceHash, f.Name, f.Description
            FROM Packages AS p LEFT JOIN PackageFields AS f ON p.Id = f.PackageId
            ORDER BY p.Id, f.Family, f.ReferenceId
            """;
        using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var packages = new List<InstalledPackage>();
        List<PackageField>? fields = null;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetString(0);
            if (fields is null || packages[^1].Id != id)
            {
                fields = [];
                packages.Add(new InstalledPackage(
                    id, reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), reader.GetString(5), fields.AsReadOnly()));
            }

            if (!reader.IsDBNull(6))
            {
                fields.Add(new PackageField(
                    reader.GetString(6), checked((uint)reader.GetInt64(7)), reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    reader.IsDBNull(10) ? null : reader.GetString(10)));
            }
        }

        return packages.AsReadOnly();
    }

    /// <summary>Installs a new revision atomically, leaving an identical ID and version untouched.</summary>
    /// <param name="package">The validated package to install.</param>
    /// <param name="cancellationToken">Cancels the installation before commit.</param>
    /// <returns>The exact new snapshot, or the existing snapshot after an idempotent retry.</returns>
    internal async Task<IReadOnlyList<InstalledPackage>> InstallAsync(InstalledPackage package, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
        using var connection = this.CreateConnection();
        await OpenAsync(connection, cancellationToken).ConfigureAwait(false);
        using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var header = connection.CreateCommand();
        header.Transaction = transaction;
        header.CommandText = """
            DELETE FROM Packages WHERE Id = $id AND Version <> $version;
            INSERT INTO Packages (Id, Version, DisplayName, SourceLanguage, TargetLanguage, GameVersion)
            VALUES ($id, $version, $title, $source, $target, $game)
            ON CONFLICT (Id) DO NOTHING;
            """;
        header.Parameters.AddWithValue("$id", package.Id);
        header.Parameters.AddWithValue("$version", package.Version);
        header.Parameters.AddWithValue("$title", package.DisplayName);
        header.Parameters.AddWithValue("$source", package.SourceLanguage);
        header.Parameters.AddWithValue("$target", package.TargetLanguage);
        header.Parameters.AddWithValue("$game", package.GameVersion);
        if (await header.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return await ReadSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO PackageFields (PackageId, Family, ReferenceId, SourceHash, Name, Description)
            VALUES ($id, $family, $reference, $hash, $name, $description)
            """;
        insert.Parameters.AddWithValue("$id", package.Id);
        var family = insert.Parameters.Add("$family", SqliteType.Text);
        var reference = insert.Parameters.Add("$reference", SqliteType.Integer);
        var hash = insert.Parameters.Add("$hash", SqliteType.Text);
        var name = insert.Parameters.Add("$name", SqliteType.Text);
        var description = insert.Parameters.Add("$description", SqliteType.Text);
        foreach (var field in package.Fields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            family.Value = field.Family;
            reference.Value = (long)field.ReferenceId;
            hash.Value = field.SourceHash;
            name.Value = (object?)field.Name ?? DBNull.Value;
            description.Value = (object?)field.Description ?? DBNull.Value;
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return await CommitSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes only the specified package and its fields.</summary>
    /// <param name="id">The package identifier to remove.</param>
    /// <param name="cancellationToken">Cancels removal before commit.</param>
    /// <returns>The complete snapshot of the remaining packages.</returns>
    internal async Task<IReadOnlyList<InstalledPackage>> RemoveAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!File.Exists(this.path))
        {
            return [];
        }

        using var connection = this.CreateConnection();
        await OpenAsync(connection, cancellationToken).ConfigureAwait(false);
        using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM Packages WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return await CommitSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Never starts a fallible or cancellable reload after a successful commit.</summary>
    private static async Task<IReadOnlyList<InstalledPackage>> CommitSnapshotAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var packages = await ReadSnapshotAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return packages;
    }

    /// <summary>Creates a short-lived connection with package ownership enforced by SQLite.</summary>
    /// <returns>An unopened connection to the package file.</returns>
    private SqliteConnection CreateConnection() => new(new SqliteConnectionStringBuilder
    {
        DataSource = this.path,
        ForeignKeys = true,
        Pooling = false,
        DefaultTimeout = PersistenceCoordinatorOptions.Default.SqliteDefaultTimeoutSeconds,
    }.ToString());

    /// <summary>Opens the package database and initializes any missing tables.</summary>
    /// <param name="connection">The caller-owned connection.</param>
    /// <param name="cancellationToken">Cancels opening or initialization.</param>
    /// <returns>A task completed when the connection is ready.</returns>
    private static async Task OpenAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Packages (
                Id TEXT NOT NULL PRIMARY KEY, Version TEXT NOT NULL, DisplayName TEXT NOT NULL,
                SourceLanguage TEXT NOT NULL, TargetLanguage TEXT NOT NULL, GameVersion TEXT NOT NULL
            ) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS PackageFields (
                PackageId TEXT NOT NULL REFERENCES Packages(Id) ON DELETE CASCADE,
                Family TEXT NOT NULL, ReferenceId INTEGER NOT NULL, SourceHash TEXT NOT NULL,
                Name TEXT, Description TEXT,
                PRIMARY KEY (PackageId, Family, ReferenceId)
            ) WITHOUT ROWID;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
