// <copyright file="PackageSeString.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Lumina.Text.Expressions;
using Lumina.Text.Parse;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace Echoglossian.LocalizationPackages;

/// <summary>
/// Binds a formatted translation to its Lumina source. Only literal styling and
/// the original command's own expressions may reach the native presentation.
/// </summary>
internal sealed class PackageSeString
{
    private const int MaxStructuredBytes = 1024;
    private const int MaxOperations = 48;
    private long nextEvaluation;
    private Display? display;

    /// <summary>Retains the checked payloads, never pointers into the input archive or game.</summary>
    private PackageSeString(ReadOnlySeString original, ReadOnlySeString target, bool dynamic)
    {
        this.Original = original;
        this.Target = target;
        this.RequiresEvaluation = dynamic;
        if (!dynamic)
        {
            this.display = new Display(original, target);
        }
    }

    /// <summary>Gets the original expressions for live matching and swap presentation.</summary>
    internal ReadOnlySeString Original { get; }

    /// <summary>Gets the validated target, including its native formatting.</summary>
    internal ReadOnlySeString Target { get; }

    /// <summary>Gets whether the current game context must resolve a dynamic expression.</summary>
    internal bool RequiresEvaluation { get; }

    /// <summary>Resolves game context only on the Framework. Repaints share one evaluation, including failures.</summary>
    internal Display? Resolve()
    {
        if (!this.RequiresEvaluation)
        {
            return this.display;
        }

        if (Echoglossian.FrameworkInterface?.IsInFrameworkUpdateThread != true ||
            Echoglossian.SeStringEvaluator is not { } evaluator)
        {
            return null;
        }

        var now = Environment.TickCount64;
        if (now < this.nextEvaluation)
        {
            return this.display;
        }

        this.nextEvaluation = now + 1000;
        this.display = null;
        try
        {
            var source = evaluator.Evaluate(this.Original, language: ClientLanguage.English);
            var target = evaluator.Evaluate(this.Target, language: ClientLanguage.English);
            if (Matches(default, source, 0, out _) && Matches(default, target, 0, out _) &&
                !string.IsNullOrWhiteSpace(target.ExtractText()))
            {
                this.display = new Display(source, target);
            }
        }
        catch (Exception)
        {
            // A missing platform or global parameter must never expose raw notation.
        }

        return this.display;
    }

    /// <summary>Converts EXD bytes losslessly to the same notation used by the JSON corpus.</summary>
    internal static string? Decode(byte[] bytes)
    {
        // Bound nested strings, binary and parameter expressions before Lumina walks them.
        if (bytes.Length > MaxStructuredBytes || !bytes.Contains((byte)2) ||
            bytes.Count(b => b == 2 || b is >= 0xE0 and <= 0xEB) > MaxOperations)
        {
            return null;
        }

        var value = new ReadOnlySeString(bytes);
        if (!IsWellFormed(value, 0))
        {
            return null;
        }

        var notation = value.ToMacroString();
        return TryParse(notation, out var parsed) && parsed.Data.Span.SequenceEqual(bytes) ? notation : null;
    }

    /// <summary>Checks both fresh imports and stored fields before they can be published.</summary>
    internal static bool TryBind(string? text, ReadOnlySeString original, out PackageSeString? formatted)
    {
        formatted = null;
        if (text == null)
        {
            return true;
        }

        if (text.Length > 4096 || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
        {
            return false;
        }

        if (!text.AsSpan().ContainsAny('<', '>'))
        {
            return original.Data.IsEmpty;
        }

        if (!TryParse(text, out var target) || !target.Data.Span.Contains((byte)2) ||
            !Matches(original, target, 0, out var dynamic) || (!dynamic && string.IsNullOrWhiteSpace(target.ExtractText())))
        {
            return false;
        }

        formatted = new PackageSeString(original, target, dynamic);
        return true;
    }

    /// <summary>Limits parser recursion, rejects malformed markup and requires a lossless representation.</summary>
    private static bool TryParse(string text, out ReadOnlySeString result)
    {
        result = default;
        if (text.Length > MaxStructuredBytes || text.Count(c => c is '<' or '[' or '(') > MaxOperations)
        {
            return false;
        }

        try
        {
            result = ReadOnlySeString.FromMacroString(text);
            return result.Data.Length <= MaxStructuredBytes && IsWellFormed(result, 0) &&
                !result.Data.Span.Contains((byte)0) && result.ToMacroString() == text;
        }
        catch (MacroStringParseException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks each expression, including strings in conditional branches. The shipped
    /// Lumina ReadOnlySeStringSpan.Validate returns false even after every payload passed.
    /// </summary>
    private static bool IsWellFormed(ReadOnlySeString value, int depth)
    {
        if (depth > 4)
        {
            return false;
        }

        foreach (var payload in value)
        {
            if (payload.Type == ReadOnlySePayloadType.Text)
            {
                var text = payload.Body.Span;
                if (!System.Text.Unicode.Utf8.IsValid(text) || text.ContainsAnyInRange((byte)0, (byte)31))
                {
                    return false;
                }
            }
            else if (payload.Type == ReadOnlySePayloadType.Macro)
            {
                foreach (var argument in payload)
                {
                    if (argument.TryGetString(out var nested) ? !IsWellFormed(nested, depth + 1) : !argument.Validate())
                    {
                        return false;
                    }
                }
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Requires the same dynamic operations in order, including each nested branch.</summary>
    private static bool Matches(ReadOnlySeString source, ReadOnlySeString target, int depth, out bool dynamic)
    {
        dynamic = false;
        if (depth > 4)
        {
            return false;
        }

        using var expected = source.Where(p => p.Type == ReadOnlySePayloadType.Macro &&
            IsDynamic(p.MacroCode)).GetEnumerator();
        var styles = new Stack<MacroCode>();
        foreach (var payload in target)
        {
            if (payload.Type == ReadOnlySePayloadType.Text)
            {
                continue;
            }

            if (payload.Type != ReadOnlySePayloadType.Macro)
            {
                return false;
            }

            if (IsDynamic(payload.MacroCode))
            {
                dynamic = true;
                if (!expected.MoveNext() || !MatchesExpression(expected.Current, payload, depth))
                {
                    return false;
                }
            }
            else if (!AcceptStyle(payload, styles))
            {
                return false;
            }
        }

        return styles.Count == 0 && !expected.MoveNext();
    }

    /// <summary>Lists the runtime expressions verified in the English command sheet.</summary>
    private static bool IsDynamic(MacroCode code) => code is MacroCode.If or MacroCode.Switch
        or MacroCode.SwitchPlatform or MacroCode.Lower or MacroCode.SetResetTime;

    /// <summary>Allows translated string arguments only. Selectors, comparisons and constants must match byte for byte.</summary>
    private static bool MatchesExpression(ReadOnlySePayload source, ReadOnlySePayload target, int depth)
    {
        if (source.MacroCode != target.MacroCode || source.ExpressionCount != target.ExpressionCount)
        {
            return false;
        }

        var expected = source.GetEnumerator();
        foreach (var argument in target)
        {
            if (!expected.MoveNext())
            {
                return false;
            }

            var original = expected.Current;
            if (original.TryGetString(out var nested))
            {
                if (!argument.TryGetString(out var translated) || !Matches(nested, translated, depth + 1, out _))
                {
                    return false;
                }
            }
            else if (!original.Body.Span.SequenceEqual(argument.Body.Span))
            {
                return false;
            }
        }

        return !expected.MoveNext();
    }

    /// <summary>Allows bounded display-only values and balanced styles. Links, sound, sheet reads and unknown opcodes fail closed.</summary>
    private static bool AcceptStyle(ReadOnlySePayload payload, Stack<MacroCode> styles)
    {
        var code = payload.MacroCode;
        if (code is MacroCode.NewLine or MacroCode.SoftHyphen or MacroCode.NonBreakingSpace or MacroCode.Hyphen)
        {
            return payload.ExpressionCount == 0;
        }

        if (payload.ExpressionCount != 1 || !payload.TryGetExpression(out var argument))
        {
            return false;
        }

        var number = argument.TryGetUInt(out var value);
        bool close;
        switch (code)
        {
            case MacroCode.Icon:
                return number && value is > 0 and <= ushort.MaxValue;
            case MacroCode.Bold or MacroCode.Italic when number && value <= 1:
            case MacroCode.ColorType or MacroCode.EdgeColorType when number && value <= ushort.MaxValue:
                close = value == 0;
                break;
            case MacroCode.Color or MacroCode.EdgeColor or MacroCode.ShadowColor:
                close = argument.TryGetPlaceholderExpression(out var type) && type == (byte)ExpressionType.StackColor;
                if (!close && !number)
                {
                    return false;
                }

                break;
            default:
                return false;
        }

        if (close)
        {
            return styles.TryPop(out var previous) && previous == code;
        }

        styles.Push(code);
        return styles.Count <= 8;
    }

    /// <summary>Separates the native bytes from the text used for matching and overlay rendering.</summary>
    internal sealed class Display(ReadOnlySeString source, ReadOnlySeString target)
    {
        /// <summary>Gets the matching original, if an expression needed evaluation.</summary>
        internal string Original { get; } = source.ExtractText();

        /// <summary>Gets the translated visible text without literal macro notation.</summary>
        internal string Text { get; } = target.ExtractText();

        /// <summary>Gets the exact translated presentation, including style payloads.</summary>
        internal ReadOnlySeString Native { get; } = target;
    }
}
