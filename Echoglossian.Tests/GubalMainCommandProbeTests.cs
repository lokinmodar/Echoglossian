// <copyright file="GubalMainCommandProbeTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO.Compression;
using System.Text;

using Echoglossian.LocalizationPackages;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Compares two synthetic representations of the same MainCommand fields.</summary>
public sealed class GubalMainCommandProbeTests
{
    private const string Entry = """{"gameKey":"MainCommand#12.5","hash":"0123456789ABCDEF","target":"Menu"}""";

    /// <summary>Builds one EXDF v2 page with an eight-byte index and two UTF-8 fields.</summary>
    internal static byte[] Page => Convert.FromHexString(
        "4558444600020000000000080000002000000000000000000000000000000000" +
        "0000000C00000028" +
        "0000001A000100000000000000050000000000000000" +
        "4D656E750041C3A70000");

    /// <summary>Both the command-line inspector and the installer reject nonlocal or ambiguous inputs.</summary>
    [Theory]
    [InlineData("pack.zip")]
    [InlineData(@"\\invalid.invalid\packs\pack.zip")]
    [InlineData(@"\\?\C:\packs\pack.zip")]
    [InlineData(@"C:\packs\pack.zip:stream")]
    public void OpenLocalFile_UnsafePath_RejectsBeforeReading(string path)
    {
        Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.OpenLocalFile(path));
    }

    /// <summary>Checks matching identifiers and non-ASCII values from both sources.</summary>
    [Fact]
    public void Read_BothFormats_ProducesSameFields()
    {
        using var json = Corpus(Entry + "," + Entry.Replace(".5", ".6").Replace("Menu", "Aç"));
        using var zip = Release(Page);
        var fields = GubalMainCommandReader.ReadCorpus(json);
        Assert.Equal(2, fields.Count);
        Assert.Equal("Menu", fields[(12, 5)]);
        Assert.Equal("Aç", fields[(12, 6)]);
        Assert.Equal(fields, GubalMainCommandReader.ReadRelease(zip));
    }

    /// <summary>Structured bytes are never interpreted as a plain translated string.</summary>
    [Fact]
    public void ReadRelease_ControlPayload_SkipsOnlyAffectedField()
    {
        var page = Page;
        page[62] = 2;
        using var zip = Release(page);
        var fields = GubalMainCommandReader.ReadRelease(zip);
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
        Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.ReadRelease(zip));
    }

    /// <summary>Rejects both duplicate paths and paths outside the single allowed resource.</summary>
    [Fact]
    public void ReadRelease_AmbiguousPage_RejectsArchive()
    {
        using var duplicate = Release(Page, Page);
        using var absent = Release();
        Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.ReadRelease(duplicate));
        Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.ReadRelease(absent));
    }

    /// <summary>Even unrelated members cannot hide a path traversal or link in an otherwise valid archive.</summary>
    [Theory]
    [InlineData("../exd/other.tex", 0)]
    [InlineData("C:/exd/other.tex", 0)]
    [InlineData("/exd/other.tex", 0)]
    [InlineData(@"..\other.tex", 0)]
    [InlineData("exd/link.tex", 0x400)]
    [InlineData("exd/symlink.tex", unchecked((int)0xA1FF0000))]
    public void ReadRelease_UnsafeMember_RejectsWholeArchive(string path, int attributes)
    {
        using var input = Release(Page);
        using (var archive = new ZipArchive(input, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.CreateEntry(path).ExternalAttributes = attributes;
        }

        Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.ReadRelease(input));
    }

    /// <summary>Checks field uniqueness, supported columns and strict hash syntax.</summary>
    [Fact]
    public void ReadCorpus_InvalidIdentity_RejectsDocument()
    {
        foreach (var value in new[] { Entry + "," + Entry, Entry.Replace(".5", ".7"),
                     Entry.Replace("12.", "012."), Entry.Replace("ABCDEF", "Z"), Entry.Replace("Menu", " ") })
        {
            using var json = Corpus(value);
            Assert.Throws<InvalidDataException>(() => GubalMainCommandReader.ReadCorpus(json));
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
            archive.CreateEntry("ui/icon/example.tex");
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
