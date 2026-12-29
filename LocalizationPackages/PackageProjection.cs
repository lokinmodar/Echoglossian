// <copyright file="PackageProjection.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.LocalizationPackages;

/// <summary>Keeps native payloads out of the canonical database, providers and overlay strings.</summary>
internal sealed record PackageTooltip(
    Lumina.Text.ReadOnly.ReadOnlySeString? Name,
    Lumina.Text.ReadOnly.ReadOnlySeString? Description);

/// <summary>Owns the current package's verified rows inside the reference-text cache registry.</summary>
internal sealed class PackageProjection
{
    private readonly Dictionary<(string Family, uint Id), Row> rows = [];

    /// <summary>Validates saved fields again against the current canonical game source.</summary>
    internal PackageProjection(InstalledPackage package, PackageSource source)
    {
        source.CheckVersion(package.GameVersion);
        this.Package = package;
        if (package.SourceLanguage != "en" ||
            !RuntimeLanguageHelper.LanguagesMatch(package.TargetLanguage, source.TargetLanguage))
        {
            throw new InvalidDataException();
        }

        foreach (var field in package.Fields)
        {
            var key = (field.Family, field.ReferenceId);
            var command = field.Family == nameof(MainCommandText);
            if (source.Rows.TryGetValue(key, out var original) &&
                field.SourceHash == PackageSource.Hash(field.Family, original) &&
                PackageSeString.TryBind(field.Name, command ? source.Structured.GetValueOrDefault((field.ReferenceId, 5)) : default, out var name) &&
                PackageSeString.TryBind(field.Description, command ? source.Structured.GetValueOrDefault((field.ReferenceId, 6)) : default, out var description) &&
                (command || (name == null && field.Description == null)))
            {
                this.rows.Add(key, new Row(field, original, name, description));
            }
        }
    }

    /// <summary>Gets the installed revision associated with this projection.</summary>
    internal InstalledPackage Package { get; }

    /// <summary>Gets the number of rows with missing or changed sources.</summary>
    internal int Stale => this.Package.Fields.Count - this.rows.Count;

    /// <summary>Returns a match only for the same sheet, languages, game and optional original content.</summary>
    internal Row? Find(
        string family,
        uint id,
        TranslationReuseScope scope,
        string? gameVersion,
        string? sourceHash = null)
    {
        return gameVersion == this.Package.GameVersion &&
               RuntimeLanguageHelper.LanguagesMatch(scope.SourceLanguageCode, this.Package.SourceLanguage) &&
               RuntimeLanguageHelper.LanguagesMatch(scope.TargetLanguageCode, this.Package.TargetLanguage) &&
               this.rows.TryGetValue((family, id), out var row) &&
               (sourceHash == null || sourceHash == row.Field.SourceHash)
            ? row
            : null;
    }

    /// <summary>Combines only the fields needed for presentation. The local row remains untouched.</summary>
    internal sealed record Row(
        PackageField Field, ReferenceTextCanonicalPayload Original, PackageSeString? Name, PackageSeString? Description)
    {
        /// <summary>Builds a detached command tooltip from package fields and any reusable local gaps.</summary>
        internal bool TryResolveCommand(TranslationReuseScope scope, string? gameVersion, out ReferenceTextCanonicalPayload payload)
        {
            var name = this.Name?.Resolve();
            var description = this.Description?.Resolve();
            if ((this.Name != null && name == null) || (this.Description != null && description == null))
            {
                payload = new ReferenceTextCanonicalPayload();
                return false;
            }

            var local = ReferenceTextCacheRegistry.MainCommandTexts.TryFindCanonicalMatch(
                this.Field.ReferenceId, scope, gameVersion, this.Field.SourceHash);
            payload = this.Original.WithTranslations(
                name?.Text ?? this.Field.Name ?? local?.TranslatedName,
                description?.Text ?? this.Field.Description ?? local?.TranslatedDescription);
            if (name?.Original is { Length: > 0 } originalName)
            {
                payload.Name = originalName;
            }

            if (description?.Original is { Length: > 0 } originalDescription)
            {
                payload.Description = originalDescription;
            }

            payload.PackageTooltip = new PackageTooltip(name?.Native, description?.Native);
            return !string.IsNullOrWhiteSpace(payload.TranslatedName) &&
                (string.IsNullOrWhiteSpace(payload.Description) || !string.IsNullOrWhiteSpace(payload.TranslatedDescription));
        }
    }
}
