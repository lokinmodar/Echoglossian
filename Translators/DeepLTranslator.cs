// <copyright file="DeepLTranslator.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using DeepL;

namespace Echoglossian.Translators;

/// <summary>
///     Provides translation services using the DeepL API or Free API based on the
///     configuration.
/// </summary>
public class DeepLTranslator : ITranslator
{
  private const string FreeEndpoint = "https://www2.deepl.com/jsonrpc";
  private readonly Translator? deeplClient;

  private readonly HttpClient? httpClient;

  // Keyless workers share this instance. Only the first update notice should emit a warning.
  private int keylessUpdateRequired;

  private readonly bool isUsingAPIKey;
  private readonly IPluginLog pluginLog;

  private readonly Random? rndId;
  private readonly TimeProvider clock;

  // Concurrent translation workers share one keyless deadline. Only its reads and updates take the lock.
  private readonly Lock cooldownLock = new();
  private DateTimeOffset freeRetryAt;

  /// <summary>Creates the configured DeepL translation client.</summary>
  public DeepLTranslator(
      IPluginLog pluginLog,
      bool isUsingAPIKey,
      string translatorKey)
      : this(pluginLog, isUsingAPIKey, translatorKey, null)
  {
  }

  /// <summary>Creates the configured client with an optional caller-owned transport.</summary>
  internal DeepLTranslator(
      IPluginLog pluginLog,
      bool isUsingAPIKey,
      string translatorKey,
      HttpClient? transport,
      TimeProvider? clock = null)
  {
    this.clock = clock ?? TimeProvider.System;
    this.pluginLog = pluginLog;
    this.isUsingAPIKey = isUsingAPIKey;
    if (isUsingAPIKey)
    {
      if (!string.IsNullOrWhiteSpace(translatorKey))
      {
        var options = transport == null ? null : new TranslatorOptions
        {
          ClientFactory = () => new HttpClientAndDisposeFlag { HttpClient = transport, DisposeClient = false },
        };
        this.deeplClient = new Translator(translatorKey, options);
      }

      return;
    }

    this.rndId = new Random(Guid.NewGuid().GetHashCode());
    this.httpClient = transport ?? new HttpClient(new HttpClientHandler
    {
      AutomaticDecompression = DecompressionMethods.GZip |
                                 DecompressionMethods.Deflate |
                                 DecompressionMethods.Brotli,
    });

    // Setting HTTP headers to mimic a request from the DeepL iOS App
    this.httpClient.DefaultRequestHeaders.Add("Accept", "*/*");
    this.httpClient.DefaultRequestHeaders.Add("x-app-os-name", "iOS");
    this.httpClient.DefaultRequestHeaders.Add("x-app-os-version", "16.3.0");
    this.httpClient.DefaultRequestHeaders.Add(
        "Accept-Language",
        "en-US,en;q=0.9");
    this.httpClient.DefaultRequestHeaders.Add(
        "Accept-Encoding",
        "gzip, deflate, br");
    this.httpClient.DefaultRequestHeaders.Add("x-app-device", "iPhone13,2");
    this.httpClient.DefaultRequestHeaders.Add(
        "User-Agent",
        "DeepL-iOS/2.9.1 iOS 16.3.0 (iPhone13,2)");
    this.httpClient.DefaultRequestHeaders.Add("x-app-build", "510265");
    this.httpClient.DefaultRequestHeaders.Add("x-app-version", "2.9.1");
    this.httpClient.DefaultRequestHeaders.Add("Connection", "keep-alive");
  }

  /// <summary>
  ///     Asynchronously translates the given text from source language to target
  ///     language using the DeepL API or Free API based on the configuration.
  /// </summary>
  /// <param name="text"></param>
  /// <param name="sourceLanguage"></param>
  /// <param name="targetLanguage"></param>
  /// <returns></returns>
  Task<string?> ITranslator.TranslateAsync(string text, string sourceLanguage, string targetLanguage)
  {
    return this.isUsingAPIKey
        ? this.TranslateAsync(text, sourceLanguage, targetLanguage)
        : this.FreeTranslateAsync(text, sourceLanguage, targetLanguage);
  }

  /// <summary>
  ///     Synchronously translates the given text from source language to target
  ///     language using the DeepL API or Free API based on the configuration.
  /// </summary>
  /// <param name="text"></param>
  /// <param name="sourceLanguage"></param>
  /// <param name="targetLanguage"></param>
  /// <returns></returns>
  string? ITranslator.Translate(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    if (this.isUsingAPIKey)
    {
      return this.Translate(text, sourceLanguage, targetLanguage);
    }

    return this.FreeTranslateAsync(text, sourceLanguage, targetLanguage)
        .Result;
  }

  /// <summary>
  ///     Synchronously translates the given text from source language to target
  ///     language using the DeepL API.
  /// </summary>
  /// <param name="text"></param>
  /// <param name="sourceLanguage"></param>
  /// <param name="targetLanguage"></param>
  /// <returns></returns>
  private string? Translate(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    try
    {
      var translation = this.deeplClient?.TranslateTextAsync(
          text,
          FormatSourceLanguageCode(sourceLanguage),
          FormatTargetLanguageCode(targetLanguage)).Result;
      return translation?.Text;
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Error(
          this.pluginLog,
          $"DeepL SDK translation failed ({exception.GetBaseException().GetType().Name}).");
      return null;
    }
  }

  /// <summary>
  ///     Asynchronously translates the given text from source language to target
  ///     language using the DeepL API.
  /// </summary>
  /// <param name="text"></param>
  /// <param name="sourceLanguage"></param>
  /// <param name="targetLanguage"></param>
  /// <returns></returns>
  /// <exception cref="InvalidOperationException">Invalid Operation Exception.</exception>
  private async Task<string?> TranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    try
    {
      if (this.deeplClient == null)
      {
        throw new InvalidOperationException(
            "DeepL client is not initialized.");
      }

      var translation = await this.deeplClient.TranslateTextAsync(
          text,
          FormatSourceLanguageCode(sourceLanguage),
          FormatTargetLanguageCode(targetLanguage)).ConfigureAwait(false);
      return translation.Text;
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Error(
          this.pluginLog,
          $"DeepL SDK translation failed ({exception.GetType().Name}).");
      return null;
    }
  }

  /// <summary>
  ///     Counts the number of 'i' characters in the translated text.
  /// </summary>
  /// <param name="translateText"></param>
  /// <returns></returns>
  private int GetICount(string translateText)
  {
    return translateText.Count(c => c == 'i');
  }

  /// <summary>
  ///     Generates a timestamp based on the current time and the count of 'i'
  ///     characters in the text.
  /// </summary>
  /// <param name="iCount"></param>
  /// <returns></returns>
  private long GetTimestamp(int iCount)
  {
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    if (iCount == 0)
    {
      return timestamp;
    }

    iCount++;
    return timestamp - (timestamp % iCount) + iCount;
  }

  /// <summary>
  ///     Translates a string using the Free DeepL API.
  /// </summary>
  /// <param name="text">The text to translate.</param>
  /// <param name="sourceLanguage">The source language of the text.</param>
  /// <param name="targetLanguage">The target language for the translation.</param>
  /// <returns>
  ///     A <see cref="Task{TResult}" /> representing the result of the
  ///     asynchronous operation.
  /// </returns>
  private async Task<string?> FreeTranslateAsync(
      string text,
      string sourceLanguage,
      string targetLanguage)
  {
    if (Volatile.Read(ref this.keylessUpdateRequired) != 0)
    {
      return null;
    }

    lock (this.cooldownLock)
    {
      if (this.clock.GetUtcNow() < this.freeRetryAt)
      {
        return null;
      }
    }

    try
    {
      var timestamp = this.GetTimestamp(this.GetICount(text));
      var id = this.rndId?.Next(11111111, 99999999) ??
               throw new InvalidOperationException(
                   "Random number generator not initialized.");

      var requestBody = new
      {
        jsonrpc = "2.0",
        method = "LMT_handle_texts",
        @params = new
        {
          splitting = "newlines",
          lang = new
          {
            target_lang =
                      FormatFreeTargetLanguageCode(targetLanguage),
            source_lang_user_selected =
                      FormatSourceLanguageCode(sourceLanguage),
          },
          commonJobParams = new
          {
            wasSpoken = false,
            transcribe_as = string.Empty,
          },
          texts = new[]
              {
                        new
                        {
                            text,
                            request_alternatives = 3,
                        },
              },
          timestamp,
        },
        id,
      };

      var requestBodyText = JsonConvert.SerializeObject(requestBody);

      // Adding spaces to the JSON string based on the ID to adhere to DeepL's request formatting rules
      if ((id + 5) % 29 == 0 || (id + 3) % 13 == 0)
      {
        requestBodyText = requestBodyText.Replace(
            "\"method\":\"",
            "\"method\" : \"");
      }
      else
      {
        requestBodyText = requestBodyText.Replace(
            "\"method\":\"",
            "\"method\": \"");
      }

      if (this.httpClient == null)
      {
        throw new InvalidOperationException(
            "DeepL HttpClient is not initialized.");
      }

      using var response = await this.httpClient.PostAsync(
          FreeEndpoint,
          new StringContent(
              requestBodyText,
              Encoding.UTF8,
              "application/json")).ConfigureAwait(false);

      if (response.StatusCode == HttpStatusCode.TooManyRequests)
      {
        var now = this.clock.GetUtcNow();
        var retry = response.Headers.RetryAfter;
        var retryAt = retry?.Date ?? now + (retry?.Delta ?? TimeSpan.Zero);
        if (retryAt <= now)
        {
          retryAt = now.AddMinutes(1);
        }

        lock (this.cooldownLock)
        {
          // A late response from another in-flight request must not shorten the pause.
          if (retryAt > this.freeRetryAt)
          {
            this.freeRetryAt = retryAt;
          }
        }

        PluginRuntimeLog.Warning(this.pluginLog, $"DeepL keyless HTTP 429. Requests paused until at least {retryAt:O}.");
        return null;
      }

      if (response.IsSuccessStatusCode)
      {
        var jsonString = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        var deepLResponse =
            JsonConvert.DeserializeObject<DeepLResponse>(jsonString);
        if (deepLResponse?.Result?.Texts != null &&
            deepLResponse.Result.Texts.Length > 0)
        {
          var finalTranslatedText =
              deepLResponse.Result.Texts[0].Text;
          if (TranslationFailureTextClassifier.IsDeepLUpdateNotice(finalTranslatedText))
          {
            if (Interlocked.Exchange(ref this.keylessUpdateRequired, 1) == 0)
            {
              PluginRuntimeLog.Warning(
                  this.pluginLog,
                  "DeepL requires a client update. Keyless requests disabled for this instance.");
            }

            return null;
          }

          return finalTranslatedText;
        }

        PluginRuntimeLog.Warning(
            this.pluginLog,
            "DeepLTranslator FreeTranslateAsync: No translation result found.");
        return null;
      }

      PluginRuntimeLog.Warning(
          this.pluginLog,
          $"DeepL keyless translation failed (HTTP {(int)response.StatusCode}).");
      return null;
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Error(
          this.pluginLog,
          $"DeepL keyless translation failed ({exception.GetType().Name}).");
      return null;
    }
  }

  /// <summary>
  ///     Formats the source language for the DeepL API.
  /// </summary>
  /// <param name="source">Source language.</param>
  /// <returns>Returns the formatted source language.</returns>
  internal static string FormatSourceLanguageCode(string source)
  {
    var code = RuntimeLanguageHelper.NormalizeLanguage(source);
    return code switch
    {
      "zh-CN" or "zh-TW" => "ZH",
      _ => code.ToUpperInvariant(),
    };
  }

  /// <summary>
  ///     Formats the target language for the DeepL API.
  /// </summary>
  /// <param name="source">Target language.</param>
  /// <returns>Returns the formatted target language.</returns>
  internal static string FormatTargetLanguageCode(string source)
  {
    switch (source)
    {
      case "en":
        return "EN-US";
      case "no":
        return "NB";
      case "pt":
        return "PT-BR";
      case "zh-CN":
        return "ZH";
      case "pt-PT":
        return "PT-PT";
      case "it":
        return "IT";
      default:
        return source.ToUpper();
    }
  }

  /// <summary>
  ///     Formats the target language for the Free DeepL API.
  /// </summary>
  /// <param name="source">Target language.</param>
  /// <returns>Returns the formatted target language.</returns>
  internal static string FormatFreeTargetLanguageCode(string source)
  {
    switch (source)
    {
      case "en":
        return "EN-US";
      case "no":
        return "NB";
      case "pt":
        return "PT-BR";
      case "zh-CN":
        return "ZH";
      case "pt-PT":
        return "PT-PT";
      case "it":
        return "IT";
      default:
        return source.ToUpper();
    }
  }
}

/// <summary>
///     Represents the response from the DeepL translation service.
/// </summary>
public class DeepLResponse
{
  public string? Id { get; set; }

  public string? Jsonrpc { get; set; }

  public DeepLResult? Result { get; set; }
}

/// <summary>
///     Represents the result of a DeepL translation operation.
/// </summary>
public class DeepLResult
{
  public DeepLTextResult[]? Texts { get; set; }

  public string? Lang { get; set; }
}

/// <summary>
///     Represents a text result from the DeepL translation service.
/// </summary>
public class DeepLTextResult
{
  public string? Text { get; set; }
}
