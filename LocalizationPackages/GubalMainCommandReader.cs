// <copyright file="GubalMainCommandReader.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#nullable enable annotations

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Echoglossian.LocalizationPackages;

/// <summary>
///     Reads bounded MainCommand fields. Installation separately checks
///     compatibility and binds each field to an original game row.
/// </summary>
public static class GubalMainCommandReader
{
    internal const string Page = "exd/maincommand_0_en.exd";
    internal const string Categories = "exd/maincommandcategory_0_en.exd";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false, MaxDepth = 12 };

    /// <summary>Opens a regular local file for the inspector and installer without following a linked ancestor.</summary>
    public static FileStream OpenLocalFile(string path)
    {
        Require(Path.IsPathFullyQualified(path));
        var full = Path.GetFullPath(path);
        Require(!full.StartsWith(@"\\", StringComparison.Ordinal) &&
            !full.AsSpan(2).Contains(':') && new DriveInfo(Path.GetPathRoot(full)!).DriveType != DriveType.Network);
        var file = new FileInfo(full);
        var ancestors = new Stack<DirectoryInfo>();
        for (var parent = file.Directory; parent != null; parent = parent.Parent)
        {
            ancestors.Push(parent);
        }

        // Inspect each ancestor before touching any descendant of a potential junction.
        while (ancestors.TryPop(out var parent))
        {
            Require(!parent.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }

        Require((file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Directory)) == 0);
        return file.OpenRead();
    }

    /// <summary>Reads the selected corpus/flat/MainCommand.json without following any paths from its contents.</summary>
    public static Dictionary<(uint Id, int Field), string> ReadCorpus(Stream input)
    {
        Require(input.CanSeek && input.Position == 0 && input.Length is > 0 and <= 1048576);
        using var document = JsonDocument.Parse(input, JsonOptions);
        return ReadCorpus(document.RootElement, false);
    }

    /// <summary>Reads one sheet after the caller has verified its game version.</summary>
    internal static Dictionary<(uint Id, int Field), string> ReadCorpus(JsonElement root, bool categories)
    {
        var sheet = categories ? "MainCommandCategory" : "MainCommand";
        Require(root.GetProperty("sheet").GetString() == sheet);
        var entries = root.GetProperty("entries");
        Require(entries.GetArrayLength() is > 0 and <= 512);
        var fields = new Dictionary<(uint, int), string>();
        foreach (var entry in entries.EnumerateArray())
        {
            var key = entry.GetProperty("gameKey").GetString() ?? string.Empty;
            var match = Regex.Match(key, categories
                ? @"\AMainCommandCategory#([1-7])\z"
                : @"\AMainCommand#([1-9][0-9]{0,9})\.[56]\z");
            Require(match.Success);
            Require(uint.TryParse(match.Groups[1].Value, out uint id));
            Require(Regex.IsMatch(entry.GetProperty("hash").GetString() ?? string.Empty, @"\A[A-F0-9]{16}\z"));
            var target = entry.GetProperty("target").GetString();
            Require(!string.IsNullOrWhiteSpace(target) && target.Length <= 4096 && !target.Any(char.IsControl));
            Require(fields.TryAdd((id, categories ? 5 : key[^1] - '0'), target!));
        }

        return fields;
    }

    /// <summary>Indexes a bounded, single-disk, comment-free release ZIP and reads only its MainCommand page.</summary>
    public static Dictionary<(uint Id, int Field), string> ReadRelease(Stream input)
    {
        var files = ReadReleaseFiles(input);
        Require(files.ContainsKey(Page));
        return ReadPage(files[Page], false, out _);
    }

    /// <summary>Bounds the central directory before indexing and only expands known data files.</summary>
    internal static Dictionary<string, byte[]> ReadReleaseFiles(Stream input)
    {
        Require(input.CanSeek && input.Length is >= 22 and <= 805306368);
        Span<byte> end = stackalloc byte[22];
        input.Position = input.Length - end.Length;
        input.ReadExactly(end);
        Require(end[..4].SequenceEqual("PK\x05\x06"u8) && BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) == 0 &&
            BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) == 0);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
        Require(count is > 0 and <= 16384 && count == BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) &&
            size <= 2097152 && (long)BinaryPrimitives.ReadUInt32LittleEndian(end[16..]) + size == input.Length - end.Length);

        input.Position = 0;
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        Require(archive.Entries.Count == count);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in archive.Entries)
        {
            var path = file.FullName;
            Require(path.Length is > 0 and <= 512 && names.Add(path) &&
                !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') &&
                !path.Any(char.IsControl) && !path.Split('/').Any(segment => segment is ".." or ".") &&
                ((file.ExternalAttributes >> 16) & 0xF000) is 0 or 0x8000 or 0x4000 &&
                (file.ExternalAttributes & 0x400) == 0);
            if (path is not (Page or Categories or "gubal-manifest.json" or "gubal-compatibility.json"))
            {
                continue;
            }

            int limit = path == "gubal-compatibility.json" ? 6291456 : 1048576;
            Require(((file.ExternalAttributes >> 16) & 0xF000) != 0x4000 &&
                (file.ExternalAttributes & 0x10) == 0 && file.Length > 0 &&
                file.Length <= limit && file.CompressedLength <= limit);
            var bytes = new byte[file.Length];
            using var stream = file.Open();
            stream.ReadExactly(bytes);
            Require(stream.ReadByte() == -1);
            files.Add(path, bytes);
        }

        return files;
    }

    /// <summary>Decodes EXDF v2. Only the plugin supplies a bounded SeString decoder for non-plain fields.</summary>
    internal static Dictionary<(uint Id, int Field), string> ReadPage(
        ReadOnlySpan<byte> data, bool categories, out int candidateCount, Func<byte[], string?>? decodeStructured = null)
    {
        candidateCount = 0;
        Require(data.Length >= 32 && data[..6].SequenceEqual("EXDF\0\x02"u8));
        int fixedBytes = categories ? 8 : 16;
        int index = BinaryPrimitives.ReadInt32BigEndian(data[8..]);
        Require(index is > 0 and <= 2048 && index % 8 == 0 && data.Length >= 32 + index &&
            BinaryPrimitives.ReadInt32BigEndian(data[12..]) == data.Length - 32 - index);
        var fields = new Dictionary<(uint, int), string>();
        int next = 32 + index;
        uint previous = 0;
        for (int pos = 32; pos < 32 + index; pos += 8)
        {
            uint id = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            Require((pos == 32 || id > previous) && BinaryPrimitives.ReadInt32BigEndian(data[(pos + 4)..]) == next);
            previous = id;
            var row = data[next..];
            Require(row.Length >= 6 + fixedBytes && BinaryPrimitives.ReadUInt16BigEndian(row[4..]) == 1);
            int length = BinaryPrimitives.ReadInt32BigEndian(row);
            Require(length >= fixedBytes && length <= row.Length - 6);
            next += 6 + length;
            var strings = row.Slice(6 + fixedBytes, length - fixedBytes);
            for (int i = 0; i < (categories ? 1 : 2); i++)
            {
                int offset = BinaryPrimitives.ReadInt32BigEndian(row[(6 + (4 * i))..]);
                Require(offset >= 0 && offset < strings.Length);
                var text = strings[offset..];
                int end = text.IndexOf((byte)0);
                Require(end is >= 0 and <= 4096);
                if (id == 0 || end == 0)
                {
                    continue;
                }

                candidateCount++;
                if (text[..end].ContainsAnyInRange((byte)0, (byte)31))
                {
                    if (decodeStructured?.Invoke(text[..end].ToArray()) is { } structured)
                    {
                        fields.Add((id, 5 + i), structured);
                    }

                    continue;
                }

                var target = StrictUtf8.GetString(text[..end]);
                Require(!string.IsNullOrWhiteSpace(target) && !target.Any(char.IsControl));
                // Plain EXD text containing angle brackets must never become executable macro syntax.
                if (decodeStructured == null || !target.AsSpan().ContainsAny('<', '>'))
                {
                    fields.Add((id, 5 + i), target);
                }
            }
        }

        Require(next == data.Length);
        return fields;
    }

    /// <summary>Rejects unexpected layouts before exposing any candidate fields.</summary>
    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidDataException();
        }
    }
}
