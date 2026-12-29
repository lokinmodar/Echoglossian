// <copyright file="PackageSeStringTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.LocalizationPackages;
using Echoglossian.NativeUI.Helpers;
using Echoglossian.UIOverlays.TextPresentation;
using Echoglossian.UIOverlays.TranslationOverlay;
using Lumina.Text;
using Lumina.Text.ReadOnly;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>Verifies native and readable package text independently from the game evaluator.</summary>
public sealed class PackageSeStringTests
{
    /// <summary>Both inputs must retain the exact encoded styles through resolution, without serializing them as local translations.</summary>
    [Fact]
    public void Bind_StyledTarget_RetainsNativeBytesAndSeparatesOverlayText()
    {
        var styled = new SeStringBuilder().PushColorType(500).Append("Abrir").PopColorType()
            .Append(" ").AppendBold("menu").ToReadOnlySeString();
        var notation = PackageSeString.Decode(styled.Data.ToArray());
        Assert.Equal(styled.ToMacroString(), notation);
        Assert.True(PackageSeString.TryBind(notation, default, out var formatted));
        Assert.NotNull(formatted);
        Assert.False(formatted.RequiresEvaluation);
        var display = Assert.IsType<PackageSeString.Display>(formatted.Resolve());
        Assert.Same(display, formatted.Resolve());
        Assert.Equal("Abrir menu", display.Text);
        Assert.Equal(styled.Data.ToArray(), display.Native.Data.ToArray());

        var source = GubalPackageImporterTests.CreateSource();
        var original = source.Rows[("MainCommandText", 12)];
        var field = new PackageField("MainCommandText", 12, PackageSource.Hash("MainCommandText", original), notation, "Descrição");
        var package = new InstalledPackage("test", "1", "Test", "en", "pt-BR", source.GameVersion, [field]);
        var scope = new TranslationReuseScope("en", "pt-BR", null, false);
        var row = new PackageProjection(package, source).Find(field.Family, 12, scope, source.GameVersion);
        Assert.NotNull(row);
        Assert.True(row.TryResolveCommand(scope, source.GameVersion, out var payload));
        Assert.Equal("Abrir menu", payload.TranslatedName);
        Assert.Equal(styled.Data.ToArray(), payload.PackageTooltip?.Name?.Data.ToArray());
        Assert.Null(payload.PackageTooltip?.Description);
        var presentation = Assert.IsType<RichOriginalTextPresentation>(payload.PackageTooltip?.Presentation);
        Assert.True(presentation.TryGetSeStringPayload(out var rich));
        Assert.Equal("Abrir menu\n\nDescrição", presentation.PlainText);
        var expected = new SeStringBuilder().Append(styled).AppendNewLine().AppendNewLine()
            .Append("Descrição").ToReadOnlySeString();
        Assert.Equal(expected.Data.ToArray(), rich.ToArray());
        Assert.True(row.TryResolveCommand(scope, source.GameVersion, out var repeated));
        Assert.Same(presentation, repeated.PackageTooltip?.Presentation);
        Assert.DoesNotContain("PackageTooltip", payload.Serialize());
        Assert.DoesNotContain("colortype", payload.Serialize());
    }

    /// <summary>Uses the standard overlay backend only for a checked translation with matching presentation mode.</summary>
    [Fact]
    public void PackageOverlay_CheckedTranslation_PreservesStylesAndClearsOnContentOrModeChange()
    {
        var label = new SeStringBuilder().AppendBold("Personagem").ToReadOnlySeString();
        var rich = RichOriginalTextPresentation.ForPackage("Personagem", label.Data.Span);
        Assert.Same(rich, RichOriginalTextPresentation.ForPackage("Personagem", label.Data.Span, rich));
        var recolored = new SeStringBuilder().PushColorType(44).Append("Personagem").PopColorType().ToReadOnlySeString();
        Assert.NotSame(rich, RichOriginalTextPresentation.ForPackage("Personagem", recolored.Data.Span, rich));
        using var overlay = new TranslationOverlay { CurrentText = "Personagem" };
        overlay.UpdateContentPresentation(false, rich);
        var state = overlay.CaptureRenderContentSnapshot();
        Assert.False(state.DisplaysOriginalSwapText);
        Assert.Same(rich, state.RichOriginalTextPresentation);
        Assert.True(TranslationOverlayRenderer.ShouldRenderRichOriginalText(
            TextPresentationBackendKind.PlainImGui, false, false, state.RichOriginalTextPresentation));
        Assert.False(TranslationOverlayRenderer.ShouldRenderRichOriginalText(
            TextPresentationBackendKind.PlainImGui, true, false, rich));
        Assert.False(TranslationOverlayRenderer.ShouldRenderRichOriginalText(
            TextPresentationBackendKind.RtlTexture, false, false, rich));
        Assert.False(TranslationOverlayRenderer.ShouldRenderRichOriginalText(
            TextPresentationBackendKind.PlainImGui, false, true, rich));
        overlay.UpdateContentPresentation(true, rich);
        Assert.Null(overlay.RichOriginalTextPresentation);
        overlay.UpdateContentPresentation(false, rich);
        overlay.CurrentText = "Outra categoria";
        Assert.Null(overlay.RichOriginalTextPresentation);
    }

    /// <summary>Uncovered fields remain visible without creating a completed local translation or parsing provider text.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Command_PartialPackage_ShowsOriginalGapWithoutSavingItAsTranslation(bool hasTitle)
    {
        var source = GubalPackageImporterTests.CreateSource();
        var original = source.Rows[("MainCommandText", 12)];
        var field = new PackageField("MainCommandText", 12, PackageSource.Hash("MainCommandText", original),
            hasTitle ? "<bold(1)>Abrir<bold(0)>" : null, hasTitle ? null : "<italic(1)>Descrição<italic(0)>");
        var package = new InstalledPackage("test", "1", "Test", "en", "pt-BR", source.GameVersion, [field]);
        var scope = new TranslationReuseScope("en", "pt-BR", null, false);
        var row = Assert.IsType<PackageProjection.Row>(new PackageProjection(package, source).Find(
            field.Family, 12, scope, source.GameVersion));
        Assert.True(row.TryResolveCommand(scope, source.GameVersion, out var payload));
        var tooltip = new ActionTooltipCanonicalPayload
        {
            Name = payload.Name,
            Description = payload.Description!,
            TranslatedName = payload.TranslatedName,
            TranslatedDescription = payload.TranslatedDescription,
            PackageTooltip = payload.PackageTooltip,
        };
        Assert.True(tooltip.HasPackageGaps);
        Assert.False(tooltip.HasCompleteTranslation);
        Assert.Equal(hasTitle ? "Abrir\n\nOpen the menu" : "Open\n\nDescrição", tooltip.BuildTranslatedTooltipText());
        Assert.Null(hasTitle ? tooltip.TranslatedDescription : tooltip.TranslatedName);
        var stored = ActionTooltipCanonicalPayload.Deserialize(tooltip.Serialize());
        Assert.Null(stored!.PackageTooltip);
        Assert.Null(stored.BuildTranslatedTooltipText());
    }

    /// <summary>Translated branches may change their text without changing the game's selectors.</summary>
    [Theory]
    [InlineData("<if([gnum75>0],On,Off)>", "<if([gnum75>0],Sim,Não)>")]
    [InlineData("<switchplatform(1)> settings", "Ajustes de <switchplatform(1)>")]
    [InlineData("<lower(<switchplatform(1)>)>", "Usar <lower(<switchplatform(1)>)>")]
    [InlineData("<setresettime(17,2)><switch(t_wday,Sun,Mon)>", "<setresettime(17,2)><switch(t_wday,Dom,Seg)>")]
    public void Bind_OriginalExpressionShape_AllowsOnlyLocalizedText(string source, string target)
    {
        var original = ReadOnlySeString.FromMacroString(source);
        Assert.True(PackageSeString.TryBind(target, original, out var formatted));
        Assert.NotNull(formatted);
        Assert.True(formatted.RequiresEvaluation);
        Assert.Equal(target, PackageSeString.Decode(formatted.Target.Data.ToArray()));
    }

    /// <summary>Rejects modifications to nested instructions, arguments and literal presentation scopes.</summary>
    [Theory]
    [InlineData("<if([gnum75>0],On,Off)>", "<if([gnum76>0],Sim,Não)>")]
    [InlineData("<if([gnum75>0],On,Off)>", "<if([gnum75>0],<switchplatform(1)>,Não)>")]
    [InlineData("<if([gnum75>0],On,Off)>", "Sim")]
    [InlineData("<lower(<switchplatform(1)>)>", "<lower(<switchplatform(2)>)>")]
    [InlineData("<setresettime(17,2)>Now", "<setresettime(18,2)>Agora")]
    [InlineData("", "<if([gnum75>0],On,Off)>")]
    [InlineData("", "<bold(1)>Open")]
    [InlineData("", "<bold(1)><bold(0)>")]
    [InlineData("", "<bold(1)>Open<italic(0)>")]
    [InlineData("", "<italic(9)>Text<italic(0)>")]
    [InlineData("", "<icon(70000)>Text")]
    [InlineData("", "<icon(gnum75)>Text")]
    [InlineData("", "<sound(1)>Text")]
    [InlineData("", "<link(1,2,3)>Text")]
    [InlineData("", "<sheet(Item,1,0)>")]
    [InlineData("", "<unknown>")]
    [InlineData("", "<bold(")]
    public void Bind_UnexpectedExpressionOrUnsafeStyle_IsNeverPublished(string source, string target)
    {
        var original = ReadOnlySeString.FromMacroString(source);
        Assert.False(PackageSeString.TryBind(target, original, out var formatted));
        Assert.Null(formatted);
    }

    /// <summary>Bounds parser work on adversarial packages without embedding binary input in test names.</summary>
    [Fact]
    public void Decode_TruncationAndExcessiveNesting_AreRejected()
    {
        var bytes = new SeStringBuilder().AppendBold("Test").ToReadOnlySeString().Data.ToArray();
        Assert.Null(PackageSeString.Decode(bytes[..^1]));
        Assert.Null(PackageSeString.Decode(Enumerable.Repeat((byte)2, 300).ToArray()));
        Assert.False(PackageSeString.TryBind(string.Concat(Enumerable.Repeat("<lower(", 120)), default, out _));
        Assert.False(PackageSeString.TryBind("<bold(1)>" + new string('x', 1024) + "<bold(0)>", default, out _));
        Assert.False(PackageSeString.TryBind("a\0b", default, out _));
    }
}
