// <copyright file="GubalMainCommandProbe.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Echoglossian.Tests;

/// <summary>
///     Reads candidate fields from the observed Gubal formats for comparison only.
///     Neither format establishes the current Echoglossian source hash.
/// </summary>
public static class GubalMainCommandProbe
{
    private const string Page = "exd/maincommand_0_en.exd";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowDuplicateProperties = false, MaxDepth = 12 };

    /// <summary>Reads the selected corpus/flat/MainCommand.json without following any paths from its contents.</summary>
    public static Dictionary<(uint Id, int Field), string> ReadCorpus(Stream input)
    {
        Require(input.CanSeek && input.Position == 0 && input.Length is > 0 and <= 1048576);
        using var document = JsonDocument.Parse(input, JsonOptions);
        var root = document.RootElement;
        Require(root.GetProperty("sheet").GetString() == "MainCommand");
        var entries = root.GetProperty("entries");
        Require(entries.GetArrayLength() is > 0 and <= 512);
        var fields = new Dictionary<(uint, int), string>();
        foreach (var entry in entries.EnumerateArray())
        {
            var key = entry.GetProperty("gameKey").GetString() ?? string.Empty;
            Require(Regex.IsMatch(key, @"\AMainCommand#[1-9][0-9]{0,9}\.[56]\z"));
            Require(uint.TryParse(key.AsSpan(12, key.Length - 14), out uint id));
            Require(Regex.IsMatch(entry.GetProperty("hash").GetString() ?? string.Empty, @"\A[A-F0-9]{16}\z"));
            var target = entry.GetProperty("target").GetString();
            Require(!string.IsNullOrWhiteSpace(target) && target.Length <= 4096 && !target.Any(char.IsControl));
            Require(fields.TryAdd((id, key[^1] - '0'), target!));
        }

        return fields;
    }

    /// <summary>Indexes a bounded, single-disk, comment-free release ZIP and reads only its MainCommand page.</summary>
    public static Dictionary<(uint Id, int Field), string> ReadRelease(Stream input)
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
        var pages = archive.Entries.Where(e => e.FullName.Equals(Page, StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(pages.Length == 1);
        var page = pages[0];
        Require(page.FullName == Page && page.Length is >= 32 and <= 1048576 && page.CompressedLength <= 1048576 &&
            ((page.ExternalAttributes >> 16) & 0xF000) is 0 or 0x8000 && (page.ExternalAttributes & 0x410) == 0);
        var bytes = new byte[page.Length];
        using var stream = page.Open();
        stream.ReadExactly(bytes);
        Require(stream.ReadByte() == -1);
        return ReadPage(bytes);
    }

    /// <summary>Decodes the observed EXDF v2 layout, skipping empty fields and structured game strings.</summary>
    private static Dictionary<(uint Id, int Field), string> ReadPage(ReadOnlySpan<byte> data)
    {
        Require(data[..6].SequenceEqual("EXDF\0\x02"u8));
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
            Require(row.Length >= 22 && BinaryPrimitives.ReadUInt16BigEndian(row[4..]) == 1);
            int length = BinaryPrimitives.ReadInt32BigEndian(row);
            Require(length >= 16 && length <= row.Length - 6);
            next += 6 + length;
            var strings = row.Slice(22, length - 16);
            for (int i = 0; i < 2; i++)
            {
                int offset = BinaryPrimitives.ReadInt32BigEndian(row[(6 + (4 * i))..]);
                Require(offset >= 0 && offset < strings.Length);
                var text = strings[offset..];
                int end = text.IndexOf((byte)0);
                Require(end is >= 0 and <= 4096);
                if (id != 0 && end > 0 && !text[..end].ContainsAnyInRange((byte)0, (byte)31))
                {
                    var target = StrictUtf8.GetString(text[..end]);
                    Require(!string.IsNullOrWhiteSpace(target) && !target.Any(char.IsControl));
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
