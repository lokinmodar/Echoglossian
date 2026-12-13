// <copyright file="D17PrBodyRenderer.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Text;
using System.Text.RegularExpressions;

namespace D17PrBody;

/// <summary>
/// Renders and validates the repo-approved official D17 PR body format.
/// </summary>
public static partial class D17PrBodyRenderer
{
    private static readonly HashSet<string> AllowedDisclosureLevels = new(StringComparer.Ordinal)
    {
        "Assist",
        "Pair",
        "Copilot",
        "Auto",
    };

    /// <summary>
    /// Validates structured input and renders the final Markdown body.
    /// </summary>
    /// <param name="options">The structured PR body options.</param>
    /// <returns>The rendered Markdown body.</returns>
    public static string Render(D17PrBodyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Version is null || !ReleaseVersionPattern().IsMatch(options.Version))
        {
            throw new ArgumentException("Use a numeric release version, such as v4.2601.0830.1200.", nameof(options.Version));
        }

        ValidateUrl(options.EchoglossianPrUrl, nameof(options.EchoglossianPrUrl));
        ValidateUrl(options.ReleaseTagUrl, nameof(options.ReleaseTagUrl));

        foreach (string issueUrl in options.IssueUrls)
        {
            ValidateUrl(issueUrl, nameof(options.IssueUrls));
        }

        ValidateLines(options.SummaryLines, nameof(options.SummaryLines));
        ValidateLines(options.ValidationLines, nameof(options.ValidationLines));
        ValidateLines(options.AiScopeLines, nameof(options.AiScopeLines));
        ValidateLines(options.HumanVerificationLines, nameof(options.HumanVerificationLines));
        ValidateLines(options.AssetDisclosureLines, nameof(options.AssetDisclosureLines));

        if (options.AiDisclosureLevel is not null &&
            !AllowedDisclosureLevels.Contains(options.AiDisclosureLevel))
        {
            throw new ArgumentException(
                $"Unsupported AI disclosure level '{options.AiDisclosureLevel}'.",
                nameof(options.AiDisclosureLevel));
        }

        var builder = new StringBuilder();
        AppendSectionLabel(builder, "Summary");
        AppendBullet(builder, $"update `stable/Echoglossian` to `{options.Version}`");
        foreach (string summaryLine in options.SummaryLines)
        {
            AppendBullet(builder, summaryLine);
        }

        if (options.ValidationLines.Count > 0)
        {
            builder.AppendLine();
            AppendSectionLabel(builder, "Validation");
            foreach (string validationLine in options.ValidationLines)
            {
                AppendBullet(builder, validationLine);
            }
        }

        builder.AppendLine();
        AppendSectionLabel(builder, "Source Links");
        AppendBullet(builder, $"Echoglossian PR: {options.EchoglossianPrUrl}");
        AppendBullet(builder, $"Release tag: {options.ReleaseTagUrl}");
        foreach (string issueUrl in options.IssueUrls)
        {
            AppendBullet(builder, $"Issue: {issueUrl}");
        }

        if (options.AiDisclosureLevel is not null)
        {
            builder.AppendLine();
            AppendSectionLabel(builder, "AI Usage Disclosure");
            builder.Append('`').Append(options.AiDisclosureLevel).AppendLine("`");
            AppendOptionalBulletGroup(builder, "AI scope", options.AiScopeLines);
            AppendOptionalBulletGroup(builder, "Human verification", options.HumanVerificationLines);
        }

        if (options.IncludeAssetDisclosure || options.AssetDisclosureLines.Count > 0)
        {
            builder.AppendLine();
            AppendSectionLabel(builder, "AI-Generated Assets Disclosure");
            AppendBullets(
                builder,
                options.AssetDisclosureLines,
                "none");
        }

        return builder.ToString().TrimEnd();
    }

    private static void AppendSectionLabel(StringBuilder builder, string label)
    {
        builder.Append("**").Append(label).AppendLine("**").AppendLine();
    }

    private static void AppendBullet(StringBuilder builder, string line)
    {
        builder.Append("- ").AppendLine(line.Trim());
    }

    /// <summary>
    /// Renders a disclosure group only when the maintainer supplied its text.
    /// </summary>
    /// <param name="builder">The body being rendered.</param>
    /// <param name="label">The disclosure group label.</param>
    /// <param name="lines">The maintainer's disclosure details.</param>
    private static void AppendOptionalBulletGroup(StringBuilder builder, string label, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        builder.AppendLine().AppendLine(label).AppendLine();
        foreach (string line in lines)
        {
            AppendBullet(builder, line);
        }
    }

    private static void AppendBullets(
        StringBuilder builder,
        IReadOnlyList<string> lines,
        string fallbackLine)
    {
        if (lines.Count == 0)
        {
            AppendBullet(builder, fallbackLine);
            return;
        }

        foreach (string line in lines)
        {
            AppendBullet(builder, line);
        }
    }

    private static void ValidateLines(IReadOnlyList<string> lines, string parameterName)
    {
        foreach (string line in lines)
        {
            ValidateLine(line, parameterName);
        }
    }

    private static void ValidateLine(string line, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            throw new ArgumentException("Lines must not be empty.", parameterName);
        }

        if (line.Any(char.IsControl) || line.Contains('\u2028') || line.Contains('\u2029'))
        {
            throw new ArgumentException("Lines must be single-line values.", parameterName);
        }

        string plainText = InlineCodePattern().Replace(line, "code");
        if (DisallowedBlockPattern().IsMatch(plainText))
        {
            throw new ArgumentException(
                "Use plain bullet text without task markers, list markers, headings, quotes, or table rows.",
                parameterName);
        }

        if (DisallowedLinkPattern().IsMatch(plainText))
        {
            throw new ArgumentException(
                "Masked Markdown links are not allowed. Use raw URLs instead.",
                parameterName);
        }

        if (plainText.IndexOfAny(['<', '>', '`']) >= 0 || plainText.Contains("||", StringComparison.Ordinal) ||
            plainText.Contains("@everyone", StringComparison.Ordinal) || plainText.Contains("@here", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Use plain text or paired inline code without HTML, spoilers, or Discord mentions.",
                parameterName);
        }
    }

    private static void ValidateUrl(string url, string parameterName)
    {
        ValidateLine(url, parameterName);
        if (url.Any(char.IsWhiteSpace) || url.IndexOfAny(['[', ']', '(', ')', '\\']) >= 0 ||
            !Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Use a raw absolute HTTPS URL.", parameterName);
        }
    }

    [GeneratedRegex(@"\Av?[0-9]+(?:\.[0-9]+){2,3}\z")]
    private static partial Regex ReleaseVersionPattern();

    [GeneratedRegex(@"(?<!`)`[^`]+`(?!`)")]
    private static partial Regex InlineCodePattern();

    [GeneratedRegex(@"\A\s*(?:[-+*][ ]|[0-9]+[.)][ ]|\[[ xX]\](?:\s|\z)|#{1,6}(?:\s|\z)|[>|]|~{3,}|:?-{3,})")]
    private static partial Regex DisallowedBlockPattern();

    [GeneratedRegex(@"!?\[[^\]]*\]\s*[\[(]|\A\s*\[[^\]]+\]:")]
    private static partial Regex DisallowedLinkPattern();
}
