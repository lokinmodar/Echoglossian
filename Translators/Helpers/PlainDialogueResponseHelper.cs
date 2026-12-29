// <copyright file="PlainDialogueResponseHelper.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators.Helpers;

/// <summary>Decodes the two dialogue fields from one text response without another provider request.</summary>
internal static class PlainDialogueResponseHelper
{
    private static readonly TranslationField[] NamedFields =
        [new("Speaker", "translated speaker"), new("Text", "translated line")];

    /// <summary>Gets the numbered response format shared with the regular machine translation transport.</summary>
    internal static string NamedFormat { get; } = TranslationFieldPipeCodec.Encode(NamedFields);

    /// <summary>Checks whether the current request needs a translated name as well as the line.</summary>
    internal static bool WantsSpeaker(DialogueTranslationContext context)
    {
        return context.TranslateSpeaker && context.Draft == null && !string.IsNullOrWhiteSpace(context.SpeakerName);
    }

    /// <summary>Accepts a translated pair, an unexpected valid JSON reply, or just the translated line.</summary>
    internal static StructuredDialogueTranslationResponse? Parse(
        string output, DialogueTranslationContext? context, bool fixText = false)
    {
        if (context is not { } dialogue)
        {
            var normalized = output.Trim().Trim('"');
            return new StructuredDialogueTranslationResponse(string.Empty, fixText ? FixText(normalized) : normalized);
        }

        var text = output.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var newline = text.IndexOf('\n');
            if (newline < 0 || !text.EndsWith("```", StringComparison.Ordinal) || newline >= text.Length - 3)
            {
                return null;
            }

            text = text[(newline + 1)..^3].Trim();
        }

        // A model may quote the entire transport record. Quotes in a line or field belong to the dialogue.
        if (text.Length > 2 && text[0] == '"' && text[^1] == '"')
        {
            var inner = text.AsSpan(1, text.Length - 2).Trim();
            if (inner.StartsWith("{") || inner.StartsWith("0|") || inner.StartsWith("0 |") ||
                (WantsSpeaker(dialogue) && inner.StartsWith("1|")))
            {
                text = inner.ToString();
            }
        }

        string? speaker = null;
        if (text.StartsWith('{'))
        {
            var parsed = StructuredDialogueTranslationResponseValidator.ParseAndValidate(text);
            if (!parsed.IsValid || parsed.Response is not { } pair)
            {
                return null;
            }

            speaker = pair.SpeakerTranslated;
            text = pair.TextTranslated.Trim();
        }
        else if (WantsSpeaker(dialogue) &&
                 (text.StartsWith("1|", StringComparison.Ordinal) || text.StartsWith("0||1|", StringComparison.Ordinal)))
        {
            // Renumber the lone line so the existing codec still validates delimiters and escapes.
            var line = text.StartsWith('1') ? text[2..] : text[5..];
            if (!TranslationFieldPipeCodec.TryDecode("0|" + line, [NamedFields[1]], out var fields))
            {
                return null;
            }

            text = fields[0].Text;
        }
        else if (text.StartsWith("0|", StringComparison.Ordinal) || text.StartsWith("0 |", StringComparison.Ordinal))
        {
            if (!TranslationFieldPipeCodec.TryDecode(text, NamedFields, out var fields))
            {
                return null;
            }

            speaker = fields[0].Text;
            text = fields[1].Text;
        }

        if (fixText)
        {
            text = FixText(text);
        }

        if (!TranslationResultGuard.IsPersistableTranslation(text) ||
            StructuredDialogueTranslationResponseValidator.ContainsProtocolMarkup(text))
        {
            return null;
        }

        var name = WantsSpeaker(dialogue) && TranslationResultGuard.IsPersistableTranslation(speaker) &&
            !StructuredDialogueTranslationResponseValidator.ContainsProtocolMarkup(speaker)
            ? speaker!.Trim()
            : string.Empty;
        return new StructuredDialogueTranslationResponse(name, text);
    }
}
