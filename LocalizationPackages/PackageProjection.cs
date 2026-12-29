// <copyright file="PackageProjection.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Lumina.Text.ReadOnly;
using Builder = Lumina.Text.SeStringBuilder;

namespace Echoglossian.LocalizationPackages;

/// <summary>Combines checked fields for the existing ActionDetail overlay. No package data enters canonical storage.</summary>
internal sealed record PackageTooltip(ReadOnlySeString? Name, ReadOnlySeString? Description, string Title, string Body)
{
    /// <summary>Gets the immutable text and bytes shared by repeated draws of this command.</summary>
    internal RichOriginalTextPresentation? Presentation { get; } = Compose(Name, Description, Title, Body);

    /// <summary>Uses the same title and paragraph separator as the regular tooltip.</summary>
    private static RichOriginalTextPresentation? Compose(
        ReadOnlySeString? name, ReadOnlySeString? description, string title, string body)
    {
        if ((name == null && description == null) || string.IsNullOrWhiteSpace(title) ||
            title.AsSpan().ContainsAny('\0', '\u0002', '\u0003') || body.AsSpan().ContainsAny('\0', '\u0002', '\u0003'))
        {
            return null;
        }

        var builder = Builder.SharedPool.Get();
        try
        {
            builder.Append(name ?? ReadOnlySeString.FromText(title));
            if (!string.IsNullOrWhiteSpace(body))
            {
                builder.AppendNewLine().AppendNewLine().Append(description ?? ReadOnlySeString.FromText(body));
            }

            var text = string.IsNullOrWhiteSpace(body) ? title : $"{title}\n\n{body}";
            return RichOriginalTextPresentation.ForPackage(text, builder.GetViewAsSpan());
        }
        finally
        {
            Builder.SharedPool.Return(builder);
        }
    }
}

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
                (command || field.Description == null))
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
        private PackageTooltip? lastPresentation;

        /// <summary>Builds a detached command tooltip from package fields and any reusable local gaps.</summary>
        internal bool TryResolveCommand(TranslationReuseScope scope, string? gameVersion, out ReferenceTextCanonicalPayload payload)
        {
            var name = this.Name?.Resolve();
            var description = this.Description?.Resolve();
            // A temporarily unavailable evaluator leaves only that field uncovered.
            // Never display or submit the stored macro notation as ordinary text.
            var packageName = this.Name == null ? this.Field.Name : name?.Text;
            var packageDescription = this.Description == null ? this.Field.Description : description?.Text;
            var local = packageName == null || packageDescription == null
                ? ReferenceTextCacheRegistry.MainCommandTexts.TryFindCanonicalMatch(
                    this.Field.ReferenceId, scope, gameVersion, this.Field.SourceHash)
                : null;
            payload = this.Original.WithTranslations(
                packageName ?? local?.TranslatedName,
                packageDescription ?? local?.TranslatedDescription);
            if (name?.Original is { Length: > 0 } originalName)
            {
                payload.Name = originalName;
            }

            if (description?.Original is { Length: > 0 } originalDescription)
            {
                payload.Description = originalDescription;
            }

            var title = string.IsNullOrWhiteSpace(payload.TranslatedName) ? payload.Name : payload.TranslatedName;
            var body = string.IsNullOrWhiteSpace(payload.TranslatedDescription) ? payload.Description ?? string.Empty : payload.TranslatedDescription;
            var presentation = Volatile.Read(ref this.lastPresentation);
            if (presentation == null || presentation.Title != title || presentation.Body != body ||
                !Nullable.Equals(presentation.Name, name?.Native) || !Nullable.Equals(presentation.Description, description?.Native))
            {
                presentation = new PackageTooltip(name?.Native, description?.Native, title, body);
                Volatile.Write(ref this.lastPresentation, presentation);
            }

            payload.PackageTooltip = presentation;
            return !string.IsNullOrWhiteSpace(payload.TranslatedName) || !string.IsNullOrWhiteSpace(payload.TranslatedDescription);
        }
    }
}
