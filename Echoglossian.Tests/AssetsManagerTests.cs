// <copyright file="AssetsManagerTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO.Pipelines;
using System.Net;
using Echoglossian.LanguagesHandling;
using Xunit;

namespace Echoglossian.Tests;

public class AssetsManagerTests
{
  [Fact]
  public void RequiresDownloadedAssets_ReturnsFalse_ForBundledFont()
  {
    AssetsManager.AssetFiles =
    [
        "NotoSansCJKhk-Regular.otf",
        "NotoSansCJKjp-Regular.otf",
        "NotoSansCJKkr-Regular.otf",
        "NotoSansCJKsc-Regular.otf",
        "NotoSansCJKtc-Regular.otf",
        "NotoSansCanadianAboriginal-Regular.ttf",
        "NotoSansEthiopic-Medium.ttf",
        "NotoSansNKo-Regular.ttf",
        "NotoSansOlChiki-Regular.ttf",
        "NotoSansThaana-Medium.ttf",
        "NotoSerifTibetan-Regular.ttf",
    ];

    var languageInfo = new LanguageInfo(
        "en",
        "English",
        "NotoSans-Medium.ttf",
        string.Empty,
        []);

    Assert.False(AssetsManager.RequiresDownloadedAssets(languageInfo));
    Assert.Empty(AssetsManager.GetRequiredAssetFiles(languageInfo));
  }

  [Fact]
  public void RequiresDownloadedAssets_ReturnsTrue_ForExternalCjkFont()
  {
    AssetsManager.AssetFiles =
    [
        "NotoSansCJKhk-Regular.otf",
        "NotoSansCJKjp-Regular.otf",
        "NotoSansCJKkr-Regular.otf",
        "NotoSansCJKsc-Regular.otf",
        "NotoSansCJKtc-Regular.otf",
        "NotoSansCanadianAboriginal-Regular.ttf",
        "NotoSansEthiopic-Medium.ttf",
        "NotoSansNKo-Regular.ttf",
        "NotoSansOlChiki-Regular.ttf",
        "NotoSansThaana-Medium.ttf",
        "NotoSerifTibetan-Regular.ttf",
    ];

    var languageInfo = new LanguageInfo(
        "ja",
        "Japanese",
        "NotoSansCJKjp-Regular.otf",
        string.Empty,
        []);

    Assert.True(AssetsManager.RequiresDownloadedAssets(languageInfo));
    Assert.Equal(
        ["NotoSansCJKjp-Regular.otf"],
        AssetsManager.GetRequiredAssetFiles(languageInfo));
  }

  [Fact]
  public void AreRequiredAssetsPresent_ReturnsExpectedResult_ForCurrentLanguage()
  {
    var tempDirectory = Directory.CreateTempSubdirectory();

    try
    {
      AssetsManager.AssetFiles =
      [
          "NotoSansCJKhk-Regular.otf",
          "NotoSansCJKjp-Regular.otf",
          "NotoSansCJKkr-Regular.otf",
          "NotoSansCJKsc-Regular.otf",
          "NotoSansCJKtc-Regular.otf",
          "NotoSansCanadianAboriginal-Regular.ttf",
          "NotoSansEthiopic-Medium.ttf",
          "NotoSansNKo-Regular.ttf",
          "NotoSansOlChiki-Regular.ttf",
          "NotoSansThaana-Medium.ttf",
          "NotoSerifTibetan-Regular.ttf",
      ];
      AssetsManager.AssetsPath = tempDirectory.FullName;

      var languageInfo = new LanguageInfo(
          "ko",
          "Korean",
          "NotoSansCJKkr-Regular.otf",
          string.Empty,
          []);

      Assert.False(AssetsManager.AreRequiredAssetsPresent(languageInfo));

      File.WriteAllText(
          Path.Combine(tempDirectory.FullName, "NotoSansCJKkr-Regular.otf"),
          "placeholder");

      Assert.True(AssetsManager.AreRequiredAssetsPresent(languageInfo));
    }
    finally
    {
      tempDirectory.Delete(recursive: true);
    }
  }

  [Fact]
  public void RequiresDownloadedAssets_ReturnsTrue_ForExternalScriptFont()
  {
    AssetsManager.AssetFiles =
    [
        "NotoSansCJKhk-Regular.otf",
        "NotoSansCJKjp-Regular.otf",
        "NotoSansCJKkr-Regular.otf",
        "NotoSansCJKsc-Regular.otf",
        "NotoSansCJKtc-Regular.otf",
        "NotoSansCanadianAboriginal-Regular.ttf",
        "NotoSansEthiopic-Medium.ttf",
        "NotoSansNKo-Regular.ttf",
        "NotoSansOlChiki-Regular.ttf",
        "NotoSansThaana-Medium.ttf",
        "NotoSerifTibetan-Regular.ttf",
    ];

    var languageInfo = new LanguageInfo(
        "bo",
        "Tibetan",
        "NotoSerifTibetan-Regular.ttf",
        string.Empty,
        []);

    Assert.True(AssetsManager.RequiresDownloadedAssets(languageInfo));
    Assert.Equal(
        ["NotoSerifTibetan-Regular.ttf"],
        AssetsManager.GetRequiredAssetFiles(languageInfo));
    Assert.NotNull(AssetsManager.GetAssetDownloadUri("NotoSerifTibetan-Regular.ttf"));
  }

  /// <summary>Checks that only a completed transfer is visible to font consumers.</summary>
  /// <param name="interrupted">Whether reading the HTTP body fails after the first bytes.</param>
  /// <returns>A task that completes after the download has been checked.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task DownloadFileAsync_PublishesOnlyCompletedAssets(bool interrupted)
  {
    var directory = Directory.CreateTempSubdirectory();
    try
    {
      var destination = Path.Combine(directory.FullName, "NotoSansCJKjp-Regular.otf");
      byte[] payload = [1, 2, 3, 4];
      var body = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
      using var client = new HttpClient(new AssetResponseHandler(body.Reader.AsStream()));
      var download = AssetsManager.DownloadFileAsync(client, new Uri("https://example.invalid/font.otf"), destination);
      var timeout = TimeSpan.FromSeconds(5);

      bool visibleDuringTransfer;
      try
      {
        // The writer resumes once the HTTP reader has consumed the bytes.
        await body.Writer.WriteAsync(payload).AsTask().WaitAsync(timeout);
        visibleDuringTransfer = File.Exists(destination);
      }
      finally
      {
        await body.Writer.CompleteAsync(interrupted ? new IOException("Transfer interrupted.") : null);
      }

      if (interrupted)
      {
        await Assert.ThrowsAnyAsync<IOException>(() => download.WaitAsync(timeout));
        Assert.Empty(directory.GetFiles());
      }
      else
      {
        await download.WaitAsync(timeout);
        Assert.Equal(payload, File.ReadAllBytes(destination));
        Assert.Single(directory.GetFiles());
      }

      Assert.False(visibleDuringTransfer);
    }
    finally
    {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Returns a local response whose body can be paused by the test.</summary>
  /// <param name="body">The stream to return as the response body.</param>
  private sealed class AssetResponseHandler(Stream body) : HttpMessageHandler
  {
    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
      {
        Content = new StreamContent(body),
      });
    }
  }
}
