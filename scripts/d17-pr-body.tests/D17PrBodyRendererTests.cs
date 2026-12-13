// <copyright file="D17PrBodyRendererTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using FluentAssertions;
using Xunit;

namespace D17PrBody.Tests;

/// <summary>
/// Covers the supported official D17 PR body rendering rules.
/// </summary>
public sealed class D17PrBodyRendererTests
{
    /// <summary>
    /// Ensures the default rendered body stays within the documented safe subset.
    /// </summary>
    [Fact]
    public void Render_ShouldUseBoldLabelsRawUrlsAndFlatBullets()
    {
        D17PrBodyOptions options = new(
            Version: "v4.2601.0830.1200",
            SummaryLines: ["   restore hover text in `MainCommand`"],
            ValidationLines: ["release build completed"],
            EchoglossianPrUrl: "https://github.com/lokinmodar/Echoglossian/pull/310",
            ReleaseTagUrl: "https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.0830.1200",
            IssueUrls: ["https://github.com/lokinmodar/Echoglossian/issues/274"],
            AiDisclosureLevel: "Copilot",
            AiScopeLines: [],
            HumanVerificationLines: [],
            IncludeAssetDisclosure: false,
            AssetDisclosureLines: []);

        string rendered = D17PrBodyRenderer.Render(options);

        rendered.Should().Contain("**Summary**");
        rendered.Should().Contain("- update `stable/Echoglossian` to `v4.2601.0830.1200`");
        rendered.Should().Contain("- restore hover text in `MainCommand`");
        rendered.Should().Contain("- Echoglossian PR: https://github.com/lokinmodar/Echoglossian/pull/310");
        rendered.Should().Contain("- Issue: https://github.com/lokinmodar/Echoglossian/issues/274");
        rendered.Should().NotContain("[issue #274](");
        rendered.Should().NotContain("- [ ]");
        rendered.Should().Contain("`Copilot`");
        rendered.Should().NotContain("AI scope");
        rendered.Should().NotContain("Human verification");
    }

    /// <summary>
    /// Ensures disclosure sections render with deterministic fallback bullets.
    /// </summary>
    [Fact]
    public void Render_ShouldEmitUnfencedDisclosureSectionsWhenRequested()
    {
        D17PrBodyOptions options = new(
            Version: "v4.2601.0830.1200",
            SummaryLines: [],
            ValidationLines: [],
            EchoglossianPrUrl: "https://github.com/lokinmodar/Echoglossian/pull/310",
            ReleaseTagUrl: "https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.0830.1200",
            IssueUrls: [],
            AiDisclosureLevel: "Assist",
            AiScopeLines: ["bounded release-text drafting help"],
            HumanVerificationLines: ["reviewed the final generated text manually"],
            IncludeAssetDisclosure: true,
            AssetDisclosureLines: []);

        string rendered = D17PrBodyRenderer.Render(options);

        rendered.Should().Contain("**AI Usage Disclosure**");
        rendered.Should().Contain("`Assist`");
        rendered.Should().Contain("AI scope");
        rendered.Should().Contain("- bounded release-text drafting help");
        rendered.Should().Contain("Human verification");
        rendered.Should().Contain("- reviewed the final generated text manually");
        rendered.Should().Contain("**AI-Generated Assets Disclosure**");
        rendered.Should().Contain("- none");
        rendered.Should().NotContain("```");
    }

    /// <summary>
    /// Rejects unsupported GitHub-only syntax from user-provided bullet content.
    /// </summary>
    /// <param name="line">The item text that would produce unsupported Markdown.</param>
    [Theory]
    [InlineData("[x] hide this task marker")]
    [InlineData("- [ ] hide this task marker")]
    [InlineData("[issue #274](https://github.com/lokinmodar/Echoglossian/issues/274)")]
    [InlineData("![screenshot](image.png)")]
    [InlineData("[release][ref]")]
    [InlineData("| release | status |")]
    [InlineData("## Summary")]
    [InlineData("<details>more</details>")]
    [InlineData("open the PR <br> after testing")]
    [InlineData("```text")]
    public void Render_ShouldRejectUnsupportedMarkupInBulletText(string line)
    {
        D17PrBodyOptions options = new(
            Version: "v4.2601.0830.1200",
            SummaryLines: [line],
            ValidationLines: [],
            EchoglossianPrUrl: "https://github.com/lokinmodar/Echoglossian/pull/310",
            ReleaseTagUrl: "https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.0830.1200",
            IssueUrls: [],
            AiDisclosureLevel: null,
            AiScopeLines: [],
            HumanVerificationLines: [],
            IncludeAssetDisclosure: false,
            AssetDisclosureLines: []);

        Action act = () => D17PrBodyRenderer.Render(options);

        act.Should().Throw<ArgumentException>().WithParameterName(nameof(options.SummaryLines));
    }

    /// <summary>
    /// Ensures a link field cannot carry trailing prose or inject a new section.
    /// </summary>
    [Fact]
    public void Render_ShouldRequireRawUrlsAndSingleLineVersions()
    {
        D17PrBodyOptions options = new(
            Version: "v4.2601.0830.1200",
            SummaryLines: [],
            ValidationLines: [],
            EchoglossianPrUrl: "https://github.com/lokinmodar/Echoglossian/pull/310",
            ReleaseTagUrl: "https://github.com/lokinmodar/Echoglossian/releases/tag/v4.2601.0830.1200",
            IssueUrls: [],
            AiDisclosureLevel: null,
            AiScopeLines: [],
            HumanVerificationLines: [],
            IncludeAssetDisclosure: false,
            AssetDisclosureLines: []);

        Action invalidUrl = () => D17PrBodyRenderer.Render(options with
        {
            EchoglossianPrUrl = options.EchoglossianPrUrl + " extra text",
        });
        Action invalidVersion = () => D17PrBodyRenderer.Render(options with
        {
            Version = options.Version + "\n## More",
        });

        invalidUrl.Should().Throw<ArgumentException>().WithParameterName(nameof(options.EchoglossianPrUrl));
        invalidVersion.Should().Throw<ArgumentException>().WithParameterName(nameof(options.Version));
    }
}
