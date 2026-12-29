// <copyright file="ConfigurationExamples.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.PluginUI;

/// <summary>Images borrowed from the live plugin for a configuration draw.</summary>
/// <param name="Talk">The NPC dialogue box.</param>
/// <param name="Choice">The regular text choice list.</param>
/// <param name="CutsceneChoice">The cutscene response list.</param>
internal readonly record struct ConfigurationExamples(
    IDalamudTextureWrap? Talk,
    IDalamudTextureWrap? Choice,
    IDalamudTextureWrap? CutsceneChoice)
{
    /// <summary>Shows the example for the preceding checkbox on hover.</summary>
    /// <param name="image">The texture supplied by the host, if any.</param>
    internal static void DrawTooltip(IDalamudTextureWrap? image)
    {
        if (image == null || !ImGui.IsItemHovered())
        {
            return;
        }

        var size = Fit(image.Size);
        if (size == Vector2.Zero)
        {
            return;
        }

        using var tooltip = ImRaii.Tooltip();
        if (tooltip.Alive)
        {
            ImGui.Image(image.Handle, size);
        }
    }

    /// <summary>Fits a wide example without stretching small images.</summary>
    /// <param name="size">The original texture dimensions.</param>
    /// <returns>The display size, or zero for an empty texture.</returns>
    internal static Vector2 Fit(Vector2 size)
    {
        if (size.X <= 0 || size.Y <= 0)
        {
            return Vector2.Zero;
        }

        return size * MathF.Min(1f, 480f / size.X);
    }
}
