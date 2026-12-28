// <copyright file="MainCommandPackageSpikeTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Echoglossian.NativeUI.Helpers;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Echoglossian.Tests;

/// <summary>Exercises only the private package experiment, with synthetic data.</summary>
public sealed class MainCommandPackageSpikeTests(ITestOutputHelper output)
{
    private const string FileName = "commands-1.jsonl";
    private const string Header = """
        {"schemaVersion":0,"packageId":"sample","packageVersion":"1.0","displayName":"Sample","sourceLanguage":"en","targetLanguage":"pt-BR","gameVersion":"7.3","generatedAtUtc":"2026-01-01T00:00:00Z","author":"Test","license":"Test","parts":[{"file":"commands-1.jsonl","count":1}]}
        """;

    /// <summary>Preserves multiline targets and drops just the stale row across two parts.</summary>
    [Fact]
    public void Validate_MixedHashes_ReturnsOnlyMatchingRows()
    {
        using var zip = Archive(
            (FileName, Row(1, "Ação\nMenu") + "\r\n"),
            ("commands-2.jsonl", Row(2)),
            ("manifest.json", TwoParts()));
        var hashes = new Dictionary<uint, string> { [1] = Hash(1), [2] = Hash(2, 99) };
        var result = MainCommandPackageSpike.Validate(zip, hashes);
        Assert.Equal(new KeyValuePair<uint, string>(1, "Ação\nMenu"), Assert.Single(result.Matches));
        Assert.Equal(1, result.Stale);
        Assert.False(result.Matches.ContainsKey(3));
    }

    /// <summary>Even stale duplicates with different hashes cannot be resolved by file order.</summary>
    [Fact]
    public void Validate_DuplicateAcrossParts_RejectsArchive()
    {
        using var zip = Archive(("manifest.json", TwoParts()), (FileName, Row(1)),
            ("commands-2.jsonl", Row(1).Replace(Hash(1), Hash(1, 99))));
        Reject(zip);
    }

    /// <summary>Substitutes both the inventory and actual path to exercise path validation.</summary>
    [Theory]
    [InlineData("../commands-1.jsonl")]
    [InlineData(@"..\commands-1.jsonl")]
    [InlineData("/commands-1.jsonl")]
    [InlineData("C:/commands-1.jsonl")]
    [InlineData("evil.dll")]
    [InlineData("commands-1.jsonl:script")]
    public void Validate_UnsafePart_RejectsArchive(string path)
    {
        using var zip = Archive(("manifest.json", Header.Replace(FileName, path.Replace("\\", "\\\\"))), (path, Row(1)));
        Reject(zip);
    }

    /// <summary>Forbids Unix symlinks and Windows reparse points even with valid names.</summary>
    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))]
    [InlineData(0x400)]
    public void Validate_Link_RejectsArchive(int attributes)
    {
        using var zip = Archive(("manifest.json", Header), (FileName, Row(1)));
        using (var update = new ZipArchive(zip, ZipArchiveMode.Update, true))
        {
            update.GetEntry(FileName)!.ExternalAttributes = attributes;
        }

        zip.Position = 0;
        Reject(zip);
    }

    /// <summary>Rejects ambiguous inventory, invalid metadata and inconsistent counts.</summary>
    [Theory]
    [InlineData(":0,", ":1,")]
    [InlineData("sample", "../sample")]
    [InlineData("1.0", "latest")]
    [InlineData("7.3", "invalid")]
    [InlineData("pt-BR", "en")]
    [InlineData("00Z", "00")]
    [InlineData("Test", " ")]
    [InlineData(":1}", ":2}")]
    [InlineData(":1}", ":257}")]
    [InlineData(":1}", ":0}")]
    public void Validate_InvalidManifest_RejectsArchive(string from, string to)
    {
        using var zip = Archive(("manifest.json", Header.Replace(from, to)), (FileName, Row(1)));
        Reject(zip);
    }

    /// <summary>Malformed JSON, duplicate members, missing fields and invalid UTF-8 fail closed.</summary>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("missing")]
    [InlineData("type")]
    [InlineData("depth")]
    [InlineData("surrogate")]
    [InlineData("unknown")]
    [InlineData("blank")]
    public void Validate_InvalidJson_RejectsRecord(string scenario)
    {
        var row = scenario switch
        {
            "duplicate" => Row(1).Replace("{", """{"target":"other","""),
            "missing" => Row(1).Replace("\"stableKey\":1,", ""),
            "type" => Row(1).Replace(":1,", ":\"1\","),
            "depth" => "[[[[[{}]]]]]",
            "surrogate" => Row(1, "BAD").Replace("BAD", @"\uD800"),
            "unknown" => Row(1).Replace("target", "other"),
            _ => "\n" + Row(1),
        };
        using var zip = Archive(("manifest.json", Header), (FileName, row));
        Assert.Throws<JsonException>(() => MainCommandPackageSpike.Validate(zip, new Dictionary<uint, string>()));
    }

    /// <summary>Rejects unknown manifest members and invalid encoded bytes without replacement.</summary>
    [Fact]
    public void Validate_InvalidMetadataOrEncoding_RejectsArchive()
    {
        using var unknown = Archive(("manifest.json", Header.Replace("schemaVersion", "unknown")), (FileName, Row(1)));
        Assert.Throws<JsonException>(() => MainCommandPackageSpike.Validate(unknown, new Dictionary<uint, string>()));
        using var zip = Archive(("manifest.json", Header), (FileName, Row(1)));
        using (var update = new ZipArchive(zip, ZipArchiveMode.Update, true))
        {
            using var stream = update.GetEntry(FileName)!.Open();
            stream.Position = Row(1).IndexOf("Menu", StringComparison.Ordinal);
            stream.WriteByte(0xff);
        }

        zip.Position = 0;
        Assert.Throws<JsonException>(() => MainCommandPackageSpike.Validate(zip, new Dictionary<uint, string>()));
    }
    /// <summary>Rejects unknown families, malformed hashes, empty translations and zero keys.</summary>
    [Fact]
    public void Validate_InvalidFields_RejectsRecord()
    {
        foreach (var row in new[] { Row(0), Row(1, " "), Row(1).Replace(Hash(1), new string('Z', 64)),
                     Row(1).Replace(Hash(1), "ABC"), Row(1).Replace("MainCommandText", "Quest"), Row(1) + "\n" + Row(2) })
        {
            using var zip = Archive(("manifest.json", Header), (FileName, row));
            Reject(zip);
        }
    }

    /// <summary>Requires a unique manifest and exact inventory with no undeclared content.</summary>
    [Fact]
    public void Validate_UnexpectedFiles_RejectsArchive()
    {
        using var missing = Archive((FileName, Row(1)), ("other.json", Header));
        using var duplicate = Archive(("manifest.json", Header), ("manifest.json", Header), (FileName, Row(1)));
        using var extra = Archive(("manifest.json", Header), (FileName, Row(1)), ("run.sql", "SELECT 1"));
        Reject(missing);
        Reject(duplicate);
        Reject(extra);
    }

    /// <summary>Checks line, expanded and compressed budgets and interruption.</summary>
    [Fact]
    public void Validate_BoundsAndCancellation_StopReading()
    {
        using var exact = Archive(("manifest.json", Header), (FileName, Row(1).PadRight(4096)));
        Assert.Equal(1, MainCommandPackageSpike.Validate(exact, new Dictionary<uint, string>()).Stale);
        using var over = Archive(("manifest.json", Header), (FileName, Row(1).PadRight(4097)));
        using var expanded = Archive(("manifest.json", Header), (FileName, Row(1).PadRight(262145)));
        using var large = Archive(("manifest.json", Header), (FileName, Row(1)));
        large.SetLength(65536);
        Assert.Equal(1, MainCommandPackageSpike.Validate(large, new Dictionary<uint, string>()).Stale);
        large.Position = 0;
        large.SetLength(65537);
        Reject(over);
        Reject(expanded);
        Reject(large);
        exact.Position = 0;
        Assert.Throws<OperationCanceledException>(() =>
            MainCommandPackageSpike.Validate(exact, new Dictionary<uint, string>(), new CancellationToken(true)));
    }

    /// <summary>Checks the entry limit across parts, independently of compressed size.</summary>
    [Fact]
    public void Validate_TotalEntries_EnforcesCombinedLimit()
    {
        var rows = string.Join('\n', Enumerable.Range(1, 255).Select(i => Row((uint)i)));
        var header = TwoParts().Replace("1.jsonl\",\"count\":1", "1.jsonl\",\"count\":255");
        using var exact = Archive(("manifest.json", header), (FileName, rows), ("commands-2.jsonl", Row(256)));
        Assert.Equal(256, MainCommandPackageSpike.Validate(exact, new Dictionary<uint, string>()).Stale);
        using var excess = Archive(("manifest.json", header.Replace("2.jsonl\",\"count\":1", "2.jsonl\",\"count\":2")),
            (FileName, rows), ("commands-2.jsonl", Row(256) + "\n" + Row(257)));
        Reject(excess);
    }

    /// <summary>Measures a synthetic 99-row import and indexed lookup without touching plugin storage.</summary>
    [Fact]
    public void Validate_SyntheticCorpus_RoundTripsThroughTemporarySqlite()
    {
        var ids = Enumerable.Range(1, 99).Select(i => (uint)i).ToArray();
        var hashes = ids.ToDictionary(id => id, id => Hash(id));
        var lines = string.Join('\n', ids.Select(id => Row(id, $"Comando {id}")));
        using var zip = Archive(("manifest.json", Header.Replace(":1}", ":99}")), (FileName, lines));
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE sample (id INTEGER PRIMARY KEY, hash TEXT, target TEXT)";
        command.ExecuteNonQuery();
        var timer = Stopwatch.StartNew();
        var result = MainCommandPackageSpike.Validate(zip, hashes);
        Assert.Equal(99, result.Matches.Count);
        Assert.Equal(0, result.Stale);
        var validation = timer.Elapsed;
        using (var transaction = connection.BeginTransaction())
        {
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO sample VALUES ($id, $hash, $target)";
            command.Parameters.Add("$id", SqliteType.Integer);
            command.Parameters.Add("$hash", SqliteType.Text);
            command.Parameters.Add("$target", SqliteType.Text);
            foreach (var (id, target) in result.Matches)
            {
                command.Parameters[0].Value = (long)id;
                command.Parameters[1].Value = hashes[id];
                command.Parameters[2].Value = target;
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        var import = timer.Elapsed;
        command.Transaction = null;
        command.Parameters.Clear();
        command.CommandText = "SELECT page_count * page_size FROM pragma_page_count(), pragma_page_size()";
        var bytes = command.ExecuteScalar();
        command.CommandText = "SELECT target FROM sample WHERE id = $id AND hash = $hash";
        command.Parameters.AddWithValue("$id", 50);
        command.Parameters.AddWithValue("$hash", hashes[50]);
        Assert.Equal("Comando 50", command.ExecuteScalar());
        timer.Restart();
        for (int i = 0; i < 1000; i++)
        {
            command.ExecuteScalar();
        }

        timer.Stop();
        output.WriteLine($"ZIP {zip.Length} B, validate {validation.TotalMilliseconds} ms, including insert {import.TotalMilliseconds} ms, SQLite {bytes} B, lookup {timer.Elapsed.TotalMicroseconds / 1000} us");
        command.Parameters[1].Value = Hash(50, 99);
        Assert.Null(command.ExecuteScalar());
        command.Parameters[1].Value = hashes[50];
        command.Parameters[0].Value = 100;
        Assert.Null(command.ExecuteScalar());
    }

    /// <summary>Checks rejection without relying on exception text.</summary>
    private static void Reject(Stream zip) =>
        Assert.Throws<InvalidDataException>(() => MainCommandPackageSpike.Validate(zip, new Dictionary<uint, string>()));

    /// <summary>Reuses the existing metadata-sensitive MainCommand fixture.</summary>
    private static string Hash(uint id, uint icon = 1) =>
        MainCommandTextPersistenceTests.ComputeMainCommandSourceContentHash(
            new ReferenceTextCanonicalPayload { ReferenceId = id, IconId = icon, Name = $"Command {id}" });

    /// <summary>Creates an entry with an escaped target.</summary>
    private static string Row(uint id, string target = "Menu") =>
        JsonSerializer.Serialize(new { family = "MainCommandText", stableKey = id, sourceHash = Hash(id), target });

    /// <summary>Declares two parts of one row each.</summary>
    private static string TwoParts() =>
        Header.Replace("]}", """,{"file":"commands-2.jsonl","count":1}]}""");

    /// <summary>Creates a local archive without filesystem or network access.</summary>
    private static MemoryStream Archive(params (string Name, string Text)[] files)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var (name, text) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        buffer.Position = 0;
        return buffer;
    }
}
