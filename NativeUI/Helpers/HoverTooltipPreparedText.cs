// <copyright file="HoverTooltipPreparedText.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
/// Stores the wrapped text and line snapshot reused while a hover-tooltip
/// registration remains unchanged.
/// </summary>
internal sealed class HoverTooltipPreparedText
{
    private const int TooltipWrapLimit = 80;

    private HoverTooltipPreparedText(string wrappedText, string[] lines)
    {
        this.WrappedText = wrappedText;
        this.Lines = lines;
    }

    /// <summary>
    /// Gets the fully wrapped text used by the ordinary left-aligned path.
    /// </summary>
    internal string WrappedText { get; }

    /// <summary>
    /// Gets the pre-split lines used by the right-aligned path.
    /// </summary>
    internal string[] Lines { get; }

    /// <summary>
    /// Prepares one tooltip text block without hyphenating words.
    /// </summary>
    /// <param name="text">The source tooltip text.</param>
    /// <returns>The reusable wrapped-text snapshot.</returns>
    internal static HoverTooltipPreparedText Create(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new HoverTooltipPreparedText(string.Empty, []);
        }

        var normalizedText = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var paragraphs = normalizedText.Split('\n');
        var builder = new System.Text.StringBuilder();

        for (var paragraphIndex = 0; paragraphIndex < paragraphs.Length; paragraphIndex++)
        {
            if (paragraphIndex > 0)
            {
                builder.Append('\n');
            }

            var paragraph = paragraphs[paragraphIndex].Trim();
            if (paragraph.Length == 0)
            {
                continue;
            }

            var words = paragraph.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries);
            var line = new System.Text.StringBuilder();

            foreach (var word in words)
            {
                if (line.Length == 0)
                {
                    line.Append(word);
                    continue;
                }

                if (line.Length + 1 + word.Length > TooltipWrapLimit)
                {
                    builder.AppendLine(line.ToString());
                    line.Clear();
                    line.Append(word);
                    continue;
                }

                line.Append(' ').Append(word);
            }

            if (line.Length > 0)
            {
                builder.Append(line);
            }
        }

        var wrappedText = builder
            .ToString()
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        return new HoverTooltipPreparedText(
            wrappedText,
            wrappedText.Length == 0 ? [] : wrappedText.Split('\n'));
    }
}
