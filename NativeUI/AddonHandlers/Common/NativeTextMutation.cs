// <copyright file="NativeTextMutation.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Common;

/// <summary>Tracks the original text and the exact replacement owned by a native writer.</summary>
/// <param name="OriginalText">The source text observed before the write.</param>
/// <param name="AppliedText">The replacement written by the handler.</param>
internal readonly record struct NativeTextMutation(string OriginalText, string? AppliedText)
{
    /// <summary>Checks whether the field still contains this handler's replacement.</summary>
    /// <param name="liveText">The text currently in the field.</param>
    /// <returns>True when the replacement is still present.</returns>
    public bool Owns(string liveText) =>
        this.AppliedText != null && string.Equals(this.AppliedText, liveText, StringComparison.Ordinal);

    /// <summary>Records a replacement while retaining the original across consecutive plugin writes.</summary>
    /// <param name="liveText">The text in the field just before this write.</param>
    /// <param name="replacementText">The text to apply.</param>
    /// <returns>The mutation record for the new replacement.</returns>
    public NativeTextMutation WithReplacement(string liveText, string replacementText) =>
        new(this.Owns(liveText) ? this.OriginalText : liveText, replacementText);
}
