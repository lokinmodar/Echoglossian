// <copyright file="TooltipSemanticLineHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
///     Preserves Tooltip semantic line structure across provider translation
///     and persisted payload reuse.
/// </summary>
internal static partial class TooltipSemanticLineHelper
{
    /// <summary>
    ///     Flattens Tooltip text nodes into per-line translation entries so
    ///     semantic source line breaks survive provider translation.
    /// </summary>
    /// <param name="textNodes">The semantic Tooltip text nodes.</param>
    /// <returns>The per-line translation payload.</returns>
    public static SortedDictionary<string, string> FlattenTextNodesForTranslation(
        IReadOnlyDictionary<string, string> textNodes)
    {
        var flattenedTextNodes = new SortedDictionary<string, string>(
            StringComparer.Ordinal);
        foreach (var (textNodeKey, text) in textNodes)
        {
            var semanticLines = SplitSemanticLines(text);
            if (TryGetFateStatus(semanticLines, out var timer, out var progress))
            {
                semanticLines[1] = timer.Groups["label"].Value;
                semanticLines[2] = progress.Groups["label"].Value;
            }

            for (var index = 0; index < semanticLines.Length; index++)
            {
                flattenedTextNodes[BuildLineKey(textNodeKey, index)] =
                    semanticLines[index];
            }
        }

        return flattenedTextNodes;
    }

    /// <summary>
    ///     Rebuilds semantic Tooltip text nodes from one per-line translated
    ///     payload.
    /// </summary>
    /// <param name="originalTextNodes">
    ///     The original Tooltip text-node shape and semantic line counts.
    /// </param>
    /// <param name="translatedLineTextNodes">The per-line translated payload.</param>
    /// <param name="rebuiltTextNodes">Receives the rebuilt text nodes.</param>
    /// <returns>
    ///     <see langword="true" /> when every translated semantic line was
    ///     present; otherwise <see langword="false" />.
    /// </returns>
    public static bool TryRebuildTranslatedTextNodes(
        IReadOnlyDictionary<string, string> originalTextNodes,
        IReadOnlyDictionary<string, string> translatedLineTextNodes,
        out SortedDictionary<string, string> rebuiltTextNodes)
    {
        rebuiltTextNodes = new SortedDictionary<string, string>(
            StringComparer.Ordinal);
        foreach (var (textNodeKey, originalText) in originalTextNodes)
        {
            var originalLines = SplitSemanticLines(originalText);
            var translatedLines = new string[originalLines.Length];

            for (var index = 0; index < originalLines.Length; index++)
            {
                if (!translatedLineTextNodes.TryGetValue(
                        BuildLineKey(textNodeKey, index),
                        out var translatedLine) ||
                    string.IsNullOrWhiteSpace(translatedLine))
                {
                    rebuiltTextNodes = new SortedDictionary<string, string>(
                        StringComparer.Ordinal);
                    return false;
                }

                translatedLines[index] = NormalizeTranslatedLine(translatedLine);
            }

            if (TryGetFateStatus(originalLines, out var timer, out var progress))
            {
                translatedLines[1] = translatedLines[1].TrimEnd(' ', ':', '：') +
                    originalLines[1][timer.Groups["label"].Length..];
                translatedLines[2] = translatedLines[2].TrimEnd(' ', ':', '：') +
                    originalLines[2][progress.Groups["label"].Length..];
            }

            rebuiltTextNodes[textNodeKey] = string.Join('\n', translatedLines);
        }

        return true;
    }

    /// <summary>Builds a stable tooltip identity that keeps the title and status labels.</summary>
    /// <param name="text">The source or translated tooltip.</param>
    /// <returns>The tooltip text with stable FATE status values.</returns>
    internal static string CanonicalizeFateStatus(string text)
    {
        if (!text.Contains('\n') && !text.Contains('\r'))
        {
            return text;
        }

        var lines = SplitSemanticLines(text);
        if (!TryGetFateStatus(lines, out var timer, out var progress))
        {
            return text;
        }

        return ReplaceFateValues(lines, timer, progress, "0:00", "0%");
    }

    /// <summary>Reuses the resolved FATE tooltip when the live marker differs only in its status values.</summary>
    /// <param name="liveText">The current live text.</param>
    /// <param name="previousOriginal">The prior original text.</param>
    /// <param name="previousTranslation">The prior translated text.</param>
    /// <param name="original">The original label text with updated values.</param>
    /// <param name="translated">The translated label text with updated values.</param>
    /// <returns>True when the source or translated identity still matches the same FATE.</returns>
    internal static bool TryReuseFateStatus(
        string liveText, string previousOriginal, string previousTranslation,
        out string original, out string translated)
    {
        original = string.Empty;
        translated = string.Empty;
        if (!liveText.Contains('\n') && !liveText.Contains('\r'))
        {
            return false;
        }

        var lines = SplitSemanticLines(liveText);
        if (!TryGetFateStatus(lines, out var timer, out var progress))
        {
            return false;
        }

        var identity = ReplaceFateValues(lines, timer, progress, "0:00", "0%");
        return (identity == CanonicalizeFateStatus(previousOriginal) ||
                identity == CanonicalizeFateStatus(previousTranslation)) &&
               TryProjectFateStatus(liveText, previousOriginal, out original) &&
               TryProjectFateStatus(liveText, previousTranslation, out translated);
    }

    /// <summary>Applies the current game-owned timer and progress to a stored tooltip.</summary>
    /// <param name="liveText">The live tooltip text supplying the current values.</param>
    /// <param name="storedText">The stored tooltip text supplying the labels.</param>
    /// <param name="projectedText">The stored presentation with the live values.</param>
    /// <returns>True when the stored text supports the live tooltip shape.</returns>
    internal static bool TryProjectFateStatus(string liveText, string storedText, out string projectedText)
    {
        projectedText = storedText;
        if ((!liveText.Contains('\n') && !liveText.Contains('\r')) ||
            !TryGetFateStatus(SplitSemanticLines(liveText), out var liveTimer, out var liveProgress))
        {
            return true;
        }

        var lines = SplitSemanticLines(storedText);
        if (!TryGetFateStatus(lines, out var storedTimer, out var storedProgress))
        {
            return false;
        }

        projectedText = ReplaceFateValues(
            lines, storedTimer, storedProgress, liveTimer.Groups["value"].Value, liveProgress.Groups["value"].Value);
        return true;
    }

    /// <summary>Replaces only the two recognized game-owned status values.</summary>
    /// <param name="lines">The parsed presentation lines.</param>
    /// <param name="timer">The timer match.</param>
    /// <param name="progress">The progress match.</param>
    /// <param name="timerValue">The replacement timer value.</param>
    /// <param name="progressValue">The replacement objective progress.</param>
    /// <returns>The projected presentation.</returns>
    private static string ReplaceFateValues(
        string[] lines, Match timer, Match progress, string timerValue, string progressValue)
    {
        lines[1] = lines[1][..timer.Groups["value"].Index] + timerValue;
        lines[2] = lines[2][..progress.Groups["value"].Index] + progressValue;
        return string.Join('\n', lines);
    }

    /// <summary>Recognizes a title followed by the FATE timer and progress lines.</summary>
    /// <param name="lines">The normalized semantic lines from one tooltip.</param>
    /// <param name="timer">The timer label and value match.</param>
    /// <param name="progress">The progress label and value match.</param>
    /// <returns>True when both game-owned status values can be isolated.</returns>
    private static bool TryGetFateStatus(string[] lines, out Match timer, out Match progress)
    {
        timer = Match.Empty;
        progress = Match.Empty;
        return lines.Length == 3 &&
               !string.IsNullOrWhiteSpace(lines[0]) &&
               (timer = FateTimerLine().Match(lines[1])).Success &&
               (progress = FateProgressLine().Match(lines[2])).Success;
    }

    /// <summary>Matches the native countdown at the end of a FATE status line.</summary>
    /// <returns>The reusable countdown expression.</returns>
    [GeneratedRegex(@"^(?<label>.+?)[:：]\s*(?<value>[0-9]+:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex FateTimerLine();

    /// <summary>Matches the native percentage at the end of a FATE status line.</summary>
    /// <returns>The reusable progress expression.</returns>
    [GeneratedRegex(@"^(?<label>.+?)[:：]\s*(?<value>[0-9]{1,3}\s*[%％])$", RegexOptions.CultureInvariant)]
    private static partial Regex FateProgressLine();

    /// <summary>
    ///     Determines whether one resolved Tooltip payload still preserves the
    ///     semantic source line structure needed for native apply.
    /// </summary>
    /// <param name="originalTextNodes">The original Tooltip payload.</param>
    /// <param name="translatedTextNodes">The resolved translated payload.</param>
    /// <returns>
    ///     <see langword="true" /> when line structure is compatible; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public static bool HasCompatibleSemanticLineStructure(
        IReadOnlyDictionary<string, string> originalTextNodes,
        IReadOnlyDictionary<string, string> translatedTextNodes)
    {
        foreach (var (textNodeKey, originalText) in originalTextNodes)
        {
            if (!translatedTextNodes.TryGetValue(textNodeKey, out var translatedText) ||
                !HasCompatibleSemanticLineStructure(originalText, translatedText))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Determines whether one translated Tooltip text preserves the same
    ///     semantic line count as its original source.
    /// </summary>
    /// <param name="originalText">The semantic original text.</param>
    /// <param name="translatedText">The translated text candidate.</param>
    /// <returns>
    ///     <see langword="true" /> when the translated text keeps the semantic
    ///     line count required by the source text; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public static bool HasCompatibleSemanticLineStructure(
        string? originalText,
        string? translatedText)
    {
        if (string.IsNullOrWhiteSpace(translatedText))
        {
            return false;
        }

        var originalLines = SplitSemanticLines(originalText);
        if (originalLines.Length <= 1)
        {
            return true;
        }

        var translatedLines = SplitSemanticLines(translatedText);
        return translatedLines.Length == originalLines.Length &&
               translatedLines.All(line => !string.IsNullOrWhiteSpace(line));
    }

    /// <summary>
    ///     Splits one semantic Tooltip text into its persisted logical lines.
    /// </summary>
    /// <param name="text">The semantic Tooltip text.</param>
    /// <returns>The logical lines.</returns>
    private static string[] SplitSemanticLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [string.Empty];
        }

        return text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.None);
    }

    /// <summary>
    ///     Builds one stable per-line translation key for a Tooltip text node.
    /// </summary>
    /// <param name="textNodeKey">The semantic text-node key.</param>
    /// <param name="lineIndex">The zero-based semantic line index.</param>
    /// <returns>The per-line key.</returns>
    private static string BuildLineKey(string textNodeKey, int lineIndex)
    {
        return $"{textNodeKey}#{lineIndex}";
    }

    /// <summary>
    ///     Normalizes one translated semantic line before it is rebuilt into a
    ///     Tooltip text node.
    /// </summary>
    /// <param name="translatedLine">The translated semantic line.</param>
    /// <returns>The normalized line.</returns>
    private static string NormalizeTranslatedLine(string translatedLine)
    {
        return translatedLine
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim('\n');
    }
}
