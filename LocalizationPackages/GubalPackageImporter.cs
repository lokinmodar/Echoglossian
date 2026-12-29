// <copyright file="GubalPackageImporter.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Text.ReadOnly;

namespace Echoglossian.LocalizationPackages;

/// <summary>Records a declared game revision that cannot be used on this installation.</summary>
internal sealed class PackageVersionException(string required, string installed) : Exception
{
    /// <summary>Gets the version declared by the selected package.</summary>
    internal string Required { get; } = required;

    /// <summary>Gets the version supplied by the local game repository.</summary>
    internal string Installed { get; } = installed;
}

/// <summary>Captures detached canonical sources before a worker validates the user's local files.</summary>
internal sealed record PackageSource(
    string GameVersion,
    string TargetLanguage,
    IReadOnlyDictionary<(string Family, uint Id), ReferenceTextCanonicalPayload> Rows)
{
    /// <summary>Gets detached originals for fields where ExtractText would lose game expressions.</summary>
    internal Dictionary<(uint Id, int Field), ReadOnlySeString> Structured { get; } = [];

    /// <summary>Uses the same source identity as the owning sheet's persistence helper.</summary>
    internal static string Hash(string family, ReferenceTextCanonicalPayload payload) =>
        family == nameof(MainCommandText)
            ? Echoglossian.ComputeMainCommandSourceContentHash(payload)
            : payload.ComputeSourceContentHash();

    /// <summary>Reports the required and installed versions without including untrusted text.</summary>
    internal void CheckVersion(string? required)
    {
        if (required == null || !Regex.IsMatch(required, @"\A[0-9]{4}\.[0-9]{2}\.[0-9]{2}\.[0-9]{4}\.[0-9]{4}\z"))
        {
            throw new InvalidDataException();
        }

        if (required != this.GameVersion)
        {
            throw new PackageVersionException(required, this.GameVersion);
        }
    }
}

/// <summary>Validates the two local Gubal representations without extracting or opening package-defined paths.</summary>
internal static class GubalPackageImporter
{
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false, MaxDepth = 16 };

    /// <summary>Checks one ZIP or checkout against a captured source before submitting any storage changes.</summary>
    internal static async Task<InstalledPackage> ReadAsync(
        string path,
        bool release,
        PackageSource source,
        Func<string, CancellationToken, Task<byte[]?>> readOriginal,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = release ? ReadZip(path) : ReadFolder(path);
        using var metadata = JsonDocument.Parse(files[release ? "gubal-manifest.json" : "pack.json"], Options);
        var manifest = metadata.RootElement;
        var name = ReadLabel(manifest, "name");
        var language = ReadLabel(manifest, "language");
        Require(Regex.IsMatch(language, @"\A[a-z]{2,3}(?:-[A-Za-z]{2,8})?\z") &&
            RuntimeLanguageHelper.LanguagesMatch(language, source.TargetLanguage));

        string version;
        if (release)
        {
            source.CheckVersion(manifest.GetProperty("gameVersion").GetString());
            version = ReadLabel(manifest, "translationVersion");
            Require(Regex.IsMatch(version, @"\A[0-9]{1,8}(?:\.[0-9]{1,8}){1,5}\z"));
            await CheckOriginalsAsync(files, readOriginal, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            using var coverage = JsonDocument.Parse(files["coverage.json"], Options);
            source.CheckVersion(coverage.RootElement.GetProperty("gameVersion").GetString());
            // A checkout has no release version. Only the selected sheets determine its revision.
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            digest.AppendData(files["MainCommand.json"]);
            digest.AppendData(files["MainCommandCategory.json"]);
            version = Convert.ToHexString(digest.GetHashAndReset());
        }

        var fields = new List<PackageField>();
        foreach (var categories in new[] { false, true })
        {
            cancellationToken.ThrowIfCancellationRequested();
            string family = categories ? nameof(MainCommandCategoryText) : nameof(MainCommandText);
            var candidates = release
                ? GubalMainCommandReader.ReadPage(
                    files[categories ? GubalMainCommandReader.Categories : GubalMainCommandReader.Page],
                    categories, PackageSeString.Decode)
                : ReadSheet(files[categories ? "MainCommandCategory.json" : "MainCommand.json"], source, categories);
            foreach (var id in candidates.Keys.Select(key => key.Id).Distinct())
            {
                if (!source.Rows.TryGetValue((family, id), out var original))
                {
                    continue;
                }

                var title = ReadTarget(5, original.Name);
                var description = ReadTarget(6, original.Description);
                if (title != null || description != null)
                {
                    fields.Add(new PackageField(family, id, PackageSource.Hash(family, original), title, description));
                }

                string? ReadTarget(int column, string? text)
                {
                    var candidate = candidates.GetValueOrDefault((id, column));
                    if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(candidate))
                    {
                        return null;
                    }

                    var structured = categories ? default : source.Structured.GetValueOrDefault((id, column));
                    return PackageSeString.TryBind(candidate, structured, out _) ? candidate : null;
                }
            }
        }

        Require(fields.Count > 0);
        var idText = $"gubal:{source.TargetLanguage}:{name}";
        return new InstalledPackage(idText, version, name, "en", source.TargetLanguage, source.GameVersion, fields.AsReadOnly());
    }

    /// <summary>Checks each sheet's own version as a checkout may contain mixed revisions.</summary>
    private static Dictionary<(uint Id, int Field), string> ReadSheet(byte[] bytes, PackageSource source, bool categories)
    {
        using var document = JsonDocument.Parse(bytes, Options);
        source.CheckVersion(document.RootElement.GetProperty("gameVersion").GetString());
        return GubalMainCommandReader.ReadCorpus(document.RootElement, categories);
    }

    /// <summary>Compares the release's declared original EXH and EXD files with local Lumina data.</summary>
    private static async Task CheckOriginalsAsync(
        Dictionary<string, byte[]> files,
        Func<string, CancellationToken, Task<byte[]?>> readOriginal,
        CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(files["gubal-compatibility.json"], Options);
        Require(document.RootElement.GetProperty("version").GetInt32() == 1);
        var sources = document.RootElement.GetProperty("sources");
        foreach (var file in new[]
                 {
                     "exd/maincommand.exh", GubalMainCommandReader.Page,
                     "exd/maincommandcategory.exh", GubalMainCommandReader.Categories,
                 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = await readOriginal(file, cancellationToken).ConfigureAwait(false);
            Require(original is { Length: > 0 } && string.Equals(
                Convert.ToHexString(SHA256.HashData(original)),
                sources.GetProperty(file).GetString(), StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Bounds package metadata and excludes control characters.</summary>
    private static string ReadLabel(JsonElement element, string property)
    {
        string label = element.GetProperty(property).GetString()?.Trim() ?? string.Empty;
        Require(label.Length is > 0 and <= 128 && !label.Any(char.IsControl));
        return label;
    }

    /// <summary>Opens the user-selected ZIP for bounded random access only.</summary>
    private static Dictionary<string, byte[]> ReadZip(string path)
    {
        using var file = OpenLocalFile(path);
        return GubalMainCommandReader.ReadReleaseFiles(file);
    }

    /// <summary>Reads just the four known data files from a checkout.</summary>
    private static Dictionary<string, byte[]> ReadFolder(string root)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var relative in new[] { "pack.json", "coverage.json", "corpus/flat/MainCommand.json", "corpus/flat/MainCommandCategory.json" })
        {
            using var stream = OpenLocalFile(Path.Combine(root, relative));
            var limit = relative == "coverage.json" ? 8388608 : 1048576;
            Require(stream.Length > 0 && stream.Length <= limit);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            files.Add(Path.GetFileName(relative), bytes);
        }

        return files;
    }

    /// <summary>Rejects device, network, alternate stream and reparse paths before opening any input.</summary>
    private static FileStream OpenLocalFile(string path)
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

    /// <summary>Rejects an invalid document without publishing untrusted strings.</summary>
    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new InvalidDataException();
        }
    }
}
