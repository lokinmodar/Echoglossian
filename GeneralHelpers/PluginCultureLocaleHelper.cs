// <copyright file="PluginCultureLocaleHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Globalization;
using System.Runtime.InteropServices;

using global::Echoglossian.Properties;

namespace Echoglossian;

/// <summary>Resolves and applies the display language for plugin-owned resources.</summary>
internal static partial class PluginCultureLocaleHelper
{
  /// <summary>Persisted value that follows the Windows display language.</summary>
  internal const string Automatic = "auto";

  private static readonly HashSet<string> SupportedLocales =
      new(StringComparer.OrdinalIgnoreCase)
      {
        "ca-ES", "da-DK", "de-DE", "el-GR", "es-ES", "eu-ES",
        "fr-FR", "it-IT", "nl-NL", "pt-BR", "pt-PT", "ru-RU",
      };

  private static readonly IReadOnlyDictionary<string, string> LocaleAliases =
      new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
      {
        ["ca"] = "ca-ES",
        ["da"] = "da-DK",
        ["de"] = "de-DE",
        ["el"] = "el-GR",
        ["es"] = "es-ES",
        ["eu"] = "eu-ES",
        ["fr"] = "fr-FR",
        ["it"] = "it-IT",
        ["nl"] = "nl-NL",
        ["pt"] = "pt-PT",
        ["ru"] = "ru-RU",
      };

  /// <summary>Enumerates the English root, shipped satellites and their neutral fallbacks for cached resource lookups.</summary>
  internal static IEnumerable<CultureInfo> EnumerateResourceCultures()
  {
    yield return CultureInfo.InvariantCulture;
    foreach (var locale in SupportedLocales)
    {
      yield return CultureInfo.GetCultureInfo(locale);
    }

    foreach (var alias in LocaleAliases.Keys)
    {
      yield return CultureInfo.GetCultureInfo(alias);
    }
  }

  /// <summary>Applies the effective display language to plugin resources.</summary>
  /// <param name="persistedCultureName">The normalized configuration value.</param>
  /// <param name="getSystemUiLocale">Reads the display language in automatic mode.</param>
  internal static void ApplyCulture(string persistedCultureName, Func<string?> getSystemUiLocale)
  {
    var locale = persistedCultureName == Automatic ? getSystemUiLocale() : persistedCultureName;
    Resources.Culture = ResolveCulture(locale);
  }

  /// <summary>Resolves a supported locale, a deliberate alias, or the English root.</summary>
  /// <param name="locale">A Windows display language or explicit override.</param>
  /// <returns>The resource culture with invariant culture selecting the English root.</returns>
  internal static CultureInfo ResolveCulture(string? locale)
  {
    if (locale is null)
    {
      return CultureInfo.InvariantCulture;
    }

    var normalizedLocale = NormalizeLocale(locale);
    return SupportedLocales.Contains(normalizedLocale)
        ? CultureInfo.GetCultureInfo(normalizedLocale)
        : CultureInfo.InvariantCulture;
  }

  /// <summary>Migrates the shipped English default to automatic and normalizes explicit overrides.</summary>
  /// <param name="cultureName">The persisted culture name.</param>
  /// <returns>The canonical configuration value.</returns>
  internal static string NormalizePersistedCultureName(string? cultureName)
  {
    var value = cultureName?.Trim();
    if (string.IsNullOrEmpty(value) ||
        string.Equals(value, "en", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, Automatic, StringComparison.OrdinalIgnoreCase))
    {
      return Automatic;
    }

    return NormalizeLocale(value);
  }

  /// <summary>Reads the first preferred Windows UI language for the current user.</summary>
  /// <returns>The display language name, or <see langword="null"/> if unavailable.</returns>
  internal static unsafe string? GetWindowsDisplayLanguage()
  {
    const uint muiLanguageName = 0x8;
    uint bufferLength = 0;
    if (!OperatingSystem.IsWindows() ||
        GetUserPreferredUILanguages(muiLanguageName, out _, null, ref bufferLength) == 0 ||
        bufferLength == 0)
    {
      return null;
    }

    var languages = new char[bufferLength];
    fixed (char* buffer = languages)
    {
      if (GetUserPreferredUILanguages(muiLanguageName, out _, buffer, ref bufferLength) == 0)
      {
        return null;
      }
    }

    var firstTerminator = Array.IndexOf(languages, '\0');
    return firstTerminator > 0 ? new string(languages, 0, firstTerminator) : null;
  }

  /// <summary>Requests the Windows user UI language list as null-separated locale names.</summary>
  /// <param name="flags">The Windows language list format flags.</param>
  /// <param name="languageCount">The number of names available.</param>
  /// <param name="buffer">The destination buffer, or null to query its size.</param>
  /// <param name="bufferLength">The destination size in UTF-16 code units.</param>
  /// <returns>A nonzero Win32 BOOL on success.</returns>
  [LibraryImport("kernel32.dll")]
  private static unsafe partial int GetUserPreferredUILanguages(
      uint flags, out uint languageCount, char* buffer, ref uint bufferLength);

  /// <summary>Prefers the published locale name and then tries deliberate aliases.</summary>
  /// <param name="locale">The locale name to canonicalize.</param>
  /// <returns>The canonical locale or the original value.</returns>
  private static string NormalizeLocale(string locale)
  {
    if (SupportedLocales.TryGetValue(locale, out var exactLocale))
    {
      return exactLocale;
    }

    return LocaleAliases.GetValueOrDefault(locale, locale);
  }
}
