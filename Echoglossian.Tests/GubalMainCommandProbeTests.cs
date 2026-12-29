// <copyright file="GubalMainCommandProbeTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO.Compression;
using System.Text;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>Compares two synthetic representations of the same MainCommand fields.</summary>
public sealed class GubalMainCommandProbeTests
{
    private const string Entry = """{"gameKey":"MainCommand#12.5","hash":"0123456789ABCDEF","target":"Menu"}""";

    /// <summary>Builds one EXDF v2 page with an eight-byte index and two UTF-8 fields.</summary>
    private static byte[] Page => Convert.FromHexString(
        "4558444600020000000000080000002000000000000000000000000000000000" +
        "0000000C00000028" +
        "0000001A000100000000000000050000000000000000" +
        "4D656E750041C3A70000");

    /// <summary>Checks matching identifiers and non-ASCII values from both sources.</summary>
    [Fact]
    public void Read_BothFormats_ProducesSameFields()
    {
        using var json = Corpus(Entry + "," + Entry.Replace(".5", ".6").Replace("Menu", "Aç"));
        using var zip = Release(Page);
        var fields = GubalMainCommandProbe.ReadCorpus(json);
        Assert.Equal(2, fields.Count);
        Assert.Equal("Menu", fields[(12, 5)]);
        Assert.Equal("Aç", fields[(12, 6)]);
        Assert.Equal(fields, GubalMainCommandProbe.ReadRelease(zip));
    }

    /// <summary>Structured bytes are never interpreted as a plain translated string.</summary>
    [Fact]
    public void ReadRelease_ControlPayload_SkipsOnlyAffectedField()
    {
        var page = Page;
        page[62] = 2;
        using var zip = Release(page);
        var fields = GubalMainCommandProbe.ReadRelease(zip);
        Assert.Single(fields);
        Assert.Equal("Aç", fields[(12, 6)]);
    }

    /// <summary>Rejects invalid magic, index sizes, offsets, row lengths, subrows and string pointers.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(15)]
    [InlineData(39)]
    [InlineData(43)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(53)]
    public void ReadRelease_InvalidLayout_RejectsPage(int position)
    {
        var page = Page;
        page[position] = 255;
        using var zip = Release(page);
        Assert.Throws<InvalidDataException>(() => GubalMainCommandProbe.ReadRelease(zip));
    }

    /// <summary>Rejects both duplicate paths and paths outside the single allowed resource.</summary>
    [Fact]
    public void ReadRelease_AmbiguousPage_RejectsArchive()
    {
        using var duplicate = Release(Page, Page);
        using var absent = Release();
        Assert.Throws<InvalidDataException>(() => GubalMainCommandProbe.ReadRelease(duplicate));
        Assert.Throws<InvalidDataException>(() => GubalMainCommandProbe.ReadRelease(absent));
    }

    /// <summary>Checks field uniqueness, supported columns and strict hash syntax.</summary>
    [Fact]
    public void ReadCorpus_InvalidIdentity_RejectsDocument()
    {
        foreach (var value in new[] { Entry + "," + Entry, Entry.Replace(".5", ".7"),
                     Entry.Replace("12.", "012."), Entry.Replace("ABCDEF", "Z"), Entry.Replace("Menu", " ") })
        {
            using var json = Corpus(value);
            Assert.Throws<InvalidDataException>(() => GubalMainCommandProbe.ReadCorpus(json));
        }
    }

    /// <summary>Wraps a list of synthetic fields in a corpus document.</summary>
    private static MemoryStream Corpus(string entries) =>
        new(Encoding.UTF8.GetBytes($$"""{"sheet":"MainCommand","entries":[{{entries}}]}"""));

    /// <summary>Builds a ZIP with unrelated data and zero or more selected pages.</summary>
    private static MemoryStream Release(params byte[][] pages)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            archive.CreateEntry("../exd/maincommand_0_en.exd");
            foreach (var page in pages)
            {
                using var stream = archive.CreateEntry("exd/maincommand_0_en.exd").Open();
                stream.Write(page);
            }
        }

        buffer.Position = 0;
        return buffer;
    }
}
