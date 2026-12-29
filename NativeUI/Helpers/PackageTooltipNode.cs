// <copyright file="PackageTooltipNode.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Lumina.Text.ReadOnly;
using Builder = Lumina.Text.SeStringBuilder;

namespace Echoglossian.NativeUI.Helpers;

/// <summary>
/// Owns the exact bytes of one package tooltip edit. The tooltip runtime still
/// owns addon lifetime, node resolution, display mode and content identity.
/// </summary>
internal sealed unsafe class PackageTooltipNode
{
    private readonly ReadOnlySeString original;
    private readonly ReadOnlySeString replacement;
    private readonly string target;
    private bool written;

    /// <summary>Retains detached SeStrings only, never an address or a view into a builder.</summary>
    private PackageTooltipNode(ReadOnlySeString original, ReadOnlySeString replacement, string target)
    {
        this.original = original;
        this.replacement = replacement;
        this.target = target;
    }

    /// <summary>Prepares a checked edit without writing. Both fields must be ready before either is changed.</summary>
    internal static PackageTooltipNode? Prepare(
        AtkTextNode* node,
        string source,
        string target,
        ReadOnlySeString? formatted,
        PackageTooltipNode? previous)
    {
        if (node == null || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        var live = node->NodeText.AsSpan();
        if (previous != null)
        {
            return previous.target == target &&
                   (formatted == null || previous.replacement.Data.Span.SequenceEqual(formatted.Value.Data.Span)) &&
                   (live.SequenceEqual(previous.original.Data.Span) || previous.Owns(node))
                ? previous
                : null;
        }

        if (live.IsEmpty || live.Length > 16384 ||
            (node->OriginalTextPointer.Value != null && !live.SequenceEqual(node->OriginalTextPointer.AsSpan())))
        {
            return null;
        }

        var original = new ReadOnlySeString(live);
        if (!Echoglossian.IsStructuredTooltipExactTextMatch(original.ExtractText(), source) &&
            !Echoglossian.IsStructuredTooltipExactTextMatch(
                Echoglossian.EvaluateStructuredTooltipSourceText(original.AsSpan()), source))
        {
            return null;
        }

        if (formatted is { } rich)
        {
            return rich.ExtractText() == target && !rich.Data.Span.Contains((byte)0)
                ? new PackageTooltipNode(original, rich, target)
                : null;
        }

        if (!live.Contains((byte)2))
        {
            return new PackageTooltipNode(original, ReadOnlySeString.FromText(target), target);
        }

        var projected = ReadableSeStringPayloadHelper.ProjectReadablePayloadBytes(live.ToArray(), source, target);
        return projected == null ? null : new PackageTooltipNode(original, new ReadOnlySeString(projected), target);
    }

    /// <summary>Writes the translated bytes once, or again after a verified reset by the game.</summary>
    internal void Apply(AtkTextNode* node)
    {
        if (!node->NodeText.AsSpan().SequenceEqual(this.original.Data.Span) ||
            this.original.Data.Span.SequenceEqual(this.replacement.Data.Span))
        {
            return;
        }

        Write(node, this.replacement);
        this.written = true;
    }

    /// <summary>Restores formatting byte for byte only while the node still contains our own write.</summary>
    internal void Restore(AtkTextNode* node)
    {
        if (this.Owns(node))
        {
            Write(node, this.original);
        }

        this.written = false;
    }

    /// <summary>Checks ownership even when another writer leaves identical visible text with different styles.</summary>
    private bool Owns(AtkTextNode* node) =>
        this.written && node != null && node->OriginalTextPointer.Value == node->NodeText.StringPtr.Value &&
        node->NodeText.AsSpan().SequenceEqual(this.replacement.Data.Span);

    /// <summary>Uses the Lumina view with guaranteed trailing NUL for the span overload of SetText.</summary>
    private static void Write(AtkTextNode* node, ReadOnlySeString value)
    {
        var builder = Builder.SharedPool.Get();
        try
        {
            node->SetText(builder.Append(value).GetViewAsSpan());
        }
        finally
        {
            Builder.SharedPool.Return(builder);
        }
    }
}
