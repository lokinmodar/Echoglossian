// <copyright file="TranslationFailureTextClassifierTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Globalization;

using Echoglossian.Properties;
using Echoglossian.Translators;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Covers shared classification of translator outputs that represent
///     runtime failures rather than real translations.
/// </summary>
public class TranslationFailureTextClassifierTests
{
  private const string UpdateNotice =
      "You're using an older version of DeepL. To continue using the app, please update to the latest version.";

  /// <summary>Rejects both the provider response and old fields with a restored source ellipsis.</summary>
  [Fact]
  public void TryClassify_DeepLUpdateNotice_RejectsTransientFailureWithoutEchoingIt()
  {
    foreach (var value in new[] { UpdateNotice, $" \t{UpdateNotice}\n\nOther languages", $"...{UpdateNotice}\r\nOther languages" })
    {
      Assert.False(TranslationResultGuard.IsPersistableTranslation(value));
      Assert.True(TranslationFailureTextClassifier.TryClassify(value, out var failure));
      Assert.Equal(TranslationFailureKind.ProviderFailure, failure!.Kind);
      Assert.False(TranslationPersistenceGuard.IsPersistentFailureReason(failure.FailureReason));
      Assert.False(failure.ShouldNotifyOperator);
      Assert.Empty(failure.UserFacingMessage);
    }
  }

  /// <summary>Only a complete first line identifies the old-client response.</summary>
  [Fact]
  public void TryClassify_OrdinaryVersionText_KeepsDialogueAndQuotations()
  {
    foreach (var value in new[] { "You're using an older version of DeepL.", $"The sign reads: {UpdateNotice}", $"{UpdateNotice} Or stay here." })
    {
      Assert.True(TranslationResultGuard.IsPersistableTranslation(value));
      Assert.False(TranslationFailureTextClassifier.TryClassify(value, out _));
    }
  }

  /// <summary>Exercises neutral and partially translated locales that inherit the English error resources.</summary>
  [Theory]
  [InlineData("es")]
  [InlineData("pt")]
  [InlineData("ca-ES")]
  [InlineData("nl-NL")]
  public void TryClassify_ProviderErrors_RejectsInheritedPlaceholders(string locale)
  {
    var culture = CultureInfo.GetCultureInfo(locale);
    var unavailable = Resources.ResourceManager.GetString(nameof(Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey), culture);
    var prefix = Resources.ResourceManager.GetString(nameof(Resources.TranslationError), culture);
    Assert.True(TranslationFailureTextClassifier.IsKnownUnavailableTranslation(unavailable));
    Assert.True(TranslationResultGuard.ContainsSyntheticTranslationError($"[{prefix} HTTP 401]"));
    Assert.True(TranslationResultGuard.IsPersistableTranslation("El guía te espera."));
  }

  /// <summary>Checks that regional satellite messages cannot be displayed or persisted as translations.</summary>
  [Theory]
  [InlineData("da-DK")]
  [InlineData("de-DE")]
  [InlineData("el-GR")]
  [InlineData("es-ES")]
  [InlineData("eu-ES")]
  [InlineData("fr-FR")]
  [InlineData("it-IT")]
  [InlineData("pt-BR")]
  [InlineData("pt-PT")]
  [InlineData("ru-RU")]
  public void TryClassify_RegionalProviderErrors_RejectsLocalizedPlaceholders(string locale)
  {
    var culture = CultureInfo.GetCultureInfo(locale);
    var satellite = Resources.ResourceManager.GetResourceSet(culture, true, false);
    Assert.NotNull(satellite);
    var unavailable = satellite.GetString(nameof(Resources.DeepSeekTranslationUnavailablePleaseCheckYourAPIKey));
    var prefix = satellite.GetString(nameof(Resources.TranslationError));
    Assert.False(string.IsNullOrWhiteSpace(unavailable));
    Assert.False(string.IsNullOrWhiteSpace(prefix));

    Assert.False(TranslationResultGuard.IsPersistableTranslation(unavailable));
    Assert.True(TranslationFailureTextClassifier.TryClassify(unavailable, out var missingKey));
    Assert.Equal(TranslationFailureKind.EngineUnavailable, missingKey!.Kind);

    var error = $"[{prefix} HTTP 401]";
    Assert.False(TranslationResultGuard.IsPersistableTranslation(error));
    Assert.True(TranslationFailureTextClassifier.TryClassify(error, out var unauthorized));
    Assert.Equal(TranslationFailureKind.Authentication, unauthorized!.Kind);
  }

  /// <summary>
  ///     Ensures exact localized unavailable messages are rejected as real
  ///     translations and classified as engine-unavailable failures.
  /// </summary>
  [Fact]
  public void TryClassify_UnavailableMessage_ReturnsEngineUnavailable()
  {
    var message = Resources.ChatGPTTranslationUnavailablePleaseCheckYourAPIKey;

    var classified = TranslationFailureTextClassifier.TryClassify(
        message,
        out var classification);

    Assert.True(classified);
    Assert.NotNull(classification);
    Assert.Equal(
        TranslationFailureKind.EngineUnavailable,
        classification!.Kind);
    Assert.False(classification.ShouldNotifyOperator);
    Assert.Equal(message, classification.UserFacingMessage);
  }

  /// <summary>
  ///     Ensures the custom OpenAI-compatible unavailable message is also
  ///     treated as an engine-unavailable failure instead of a real
  ///     translation.
  /// </summary>
  [Fact]
  public void TryClassify_OpenAiCompatibleUnavailableMessage_ReturnsEngineUnavailable()
  {
    var message =
        Resources.OpenAiCompatibleTranslationUnavailablePleaseCheckProviderConfiguration;

    var classified = TranslationFailureTextClassifier.TryClassify(
        message,
        out var classification);

    Assert.True(classified);
    Assert.NotNull(classification);
    Assert.Equal(
        TranslationFailureKind.EngineUnavailable,
        classification!.Kind);
    Assert.False(classification.ShouldNotifyOperator);
    Assert.Equal(message, classification.UserFacingMessage);
  }

  /// <summary>
  ///     Ensures quota-like synthetic provider errors are normalized into the
  ///     quota-or-rate-limit category.
  /// </summary>
  [Fact]
  public void TryClassify_QuotaPlaceholder_ReturnsQuotaFailure()
  {
    const string Message =
        "[Translation Error: OpenAI: insufficient_quota for current plan]";

    var classified = TranslationFailureTextClassifier.TryClassify(
        Message,
        out var classification);

    Assert.True(classified);
    Assert.NotNull(classification);
    Assert.Equal(
        TranslationFailureKind.QuotaOrRateLimit,
        classification!.Kind);
    Assert.True(classification.ShouldNotifyOperator);
    Assert.Contains("insufficient_quota", classification.UserFacingMessage);
  }

  /// <summary>
  ///     Ensures ordinary translated text is not misclassified as a runtime
  ///     failure.
  /// </summary>
  [Fact]
  public void TryClassify_NormalTranslatedText_ReturnsFalse()
  {
    var classified = TranslationFailureTextClassifier.TryClassify(
        "Texto traduzido normal",
        out var classification);

    Assert.False(classified);
    Assert.Null(classification);
  }

  /// <summary>Ensures the V2 no-translation marker is terminal and distinct from empty output.</summary>
  [Fact]
  public void TryClassify_GoogleV2NoTranslationMarker_ReturnsPersistentReason()
  {
    var classified = TranslationFailureTextClassifier.TryClassify(
        GoogleTranslator.V2NoTranslationMarker,
        out var classification);

    Assert.True(classified);
    Assert.Equal("google-v2-no-translation", classification!.FailureReason);
    Assert.True(TranslationPersistenceGuard.IsPersistentFailureReason(classification.FailureReason));
  }
}
