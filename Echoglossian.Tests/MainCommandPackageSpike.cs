// <copyright file="MainCommandPackageSpike.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Echoglossian.Tests;

/// <summary>
///     Experimental, test-only reader for a bounded English to Brazilian Portuguese
///     MainCommand sample. Never extracts files or exposes a partially validated result.
/// </summary>
internal static class MainCommandPackageSpike
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 4,
    };

    /// <summary>Checks the entire archive before returning matching rows and the stale count.</summary>
    internal static (Dictionary<uint, string> Matches, int Stale) Validate(
        Stream input,
        IReadOnlyDictionary<uint, string> currentHashes,
        CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        Require(input.CanSeek && input.Position == 0 && input.Length <= 65536);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        Require(archive.Entries.Count is >= 2 and <= 5);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var file in archive.Entries)
        {
            int kind = (file.ExternalAttributes >> 16) & 0xF000;
            Require(kind is 0 or 0x8000 && (file.ExternalAttributes & 0x410) == 0);
            Require(file.Length is > 0 and <= 262144 && files.TryAdd(file.FullName, file));
        }

        Require(files.Remove("manifest.json", out var metadata) && metadata.Length <= 4096);
        var bytes = new byte[metadata!.Length];
        using (var stream = metadata.Open())
        {
            stream.ReadExactly(bytes);
            Require(stream.ReadByte() == -1);
        }

        var manifest = JsonSerializer.Deserialize<Manifest>(bytes, Options) ?? throw new InvalidDataException();
        Require(manifest.SchemaVersion == 0 &&
            manifest.SourceLanguage == "en" && manifest.TargetLanguage == "pt-BR" &&
            Regex.IsMatch(manifest.PackageId, @"\A[a-z][a-z0-9-]{0,63}\z") &&
            Version.TryParse(manifest.PackageVersion, out var version) && version.ToString() == manifest.PackageVersion &&
            Regex.IsMatch(manifest.GameVersion, @"\A[0-9]{1,8}(\.[0-9]{1,8}){1,4}\z") &&
            manifest.GeneratedAtUtc.Kind == DateTimeKind.Utc &&
            ValidText(manifest.DisplayName) && ValidText(manifest.Author) && ValidText(manifest.License) &&
            manifest.Parts.Length == files.Count);

        var seen = new HashSet<uint>();
        var matches = new Dictionary<uint, string>();
        foreach (var part in manifest.Parts)
        {
            Require(part is not null && part.Count is > 0 and <= 256 &&
                seen.Count + part.Count <= 256 && Regex.IsMatch(part.File, @"\Acommands-[1-4]\.jsonl\z"));
            Require(files.Remove(part!.File, out var file));
            int before = seen.Count;
            foreach (var row in ReadRows(file!, cancellation))
            {
                Require(seen.Count - before < part.Count && row.Family == "MainCommandText" &&
                    row.StableKey != 0 && seen.Add(row.StableKey) &&
                    Regex.IsMatch(row.SourceHash, @"\A[0-9A-F]{64}\z") && ValidText(row.Target));
                if (currentHashes.TryGetValue(row.StableKey, out var hash) && hash == row.SourceHash)
                {
                    matches.Add(row.StableKey, row.Target);
                }
            }

            Require(seen.Count - before == part.Count);
        }

        return (matches, seen.Count - matches.Count);
    }

    /// <summary>Bounds each UTF-8 line before parsing and checks the actual expanded size.</summary>
    private static IEnumerable<Row> ReadRows(ZipArchiveEntry file, CancellationToken cancellation)
    {
        using var stream = new BufferedStream(file.Open());
        var line = new byte[4096];
        int used = 0;
        long total = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            int next = stream.ReadByte();
            if (next == -1)
            {
                Require(total == file.Length);
                if (used == 0)
                {
                    yield break;
                }
            }
            else
            {
                Require(++total <= file.Length);
                if (next != '\n')
                {
                    Require(used < line.Length);
                    line[used++] = (byte)next;
                    continue;
                }
            }

            yield return JsonSerializer.Deserialize<Row>(line.AsSpan(0, used), Options)
                ?? throw new InvalidDataException();
            if (next == -1)
            {
                yield break;
            }

            used = 0;
        }
    }

    /// <summary>Excludes empty text and control sequences outside ordinary line breaks.</summary>
    private static bool ValidText(string value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(c => char.IsControl(c) && c is not '\r' and not '\n');

    /// <summary>Rejects a failed invariant without disclosing text.</summary>
    private static void Require(bool valid)
    {
        if (!valid)
        {
            throw new InvalidDataException();
        }
    }

    /// <summary>Private fixture metadata, deliberately outside any released schema.</summary>
    private sealed record Manifest(
        int SchemaVersion, string PackageId, string PackageVersion, string DisplayName,
        string SourceLanguage, string TargetLanguage, string GameVersion,
        DateTime GeneratedAtUtc, string Author, string License, Part[] Parts);

    /// <summary>Inventory of flat files.</summary>
    private sealed record Part(string File, int Count);

    /// <summary>One synthetic translated name per canonical row.</summary>
    private sealed record Row(string Family, uint StableKey, string SourceHash, string Target);
}
