// <copyright file="HindiTalkProbeCommandHelpers.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

#if DEBUG
namespace Echoglossian;

public partial class Echoglossian
{
  private const string HindiTalkProbeScope = "HindiTalkProbe";
  private HindiTalkProbeState? hindiTalkProbe;

  /// <summary>Starts or stops the single-line native Hindi diagnostic on the framework thread.</summary>
  /// <param name="enabled">Whether to begin a probe.</param>
  /// <returns>A task that settles when the framework has handled the command.</returns>
  private async Task SetHindiTalkProbeAsync(bool enabled)
  {
    try
    {
      await this.dispatchFramework(() => this.SetHindiTalkProbe(enabled), CancellationToken.None)
          .ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning(HindiTalkProbeScope, $"Hindi probe command failed: {exception.Message}");
    }
  }

  /// <summary>Captures the current Talk line and queues the sample font through the shared runtime.</summary>
  /// <param name="enabled">Whether to begin a probe.</param>
  private unsafe void SetHindiTalkProbe(bool enabled)
  {
    if (!enabled)
    {
      if (this.hindiTalkProbe != null)
      {
        this.debugAxisProfile = null;
        this.StopNativeFontSession();
      }

      return;
    }

    if (Volatile.Read(ref this.brokerShutdownStarted) || this.debugAxisProfile != null ||
        !FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
      return;
    }

    if (this.configuration.Lang != HindiTalkProbeSample.LanguageId ||
        (this.configuration.Translate && this.configuration.TranslateTalk))
    {
      PluginRuntimeLog.Information(HindiTalkProbeScope, "Select Hindi and turn off Talk translation before starting the probe.");
      return;
    }

    var body = GetHindiProbeTalkBody(out var addon);
    if (body == null || !addon->IsVisible || body->NodeText.IsEmpty)
    {
      PluginRuntimeLog.Information(HindiTalkProbeScope, "Open a Talk dialogue whose body uses Axis.");
      return;
    }

    var visible = body->NodeText.AsSpan();
    var source = body->OriginalTextPointer.Value == null
        ? visible
        : body->OriginalTextPointer.AsReadOnlySeStringSpan().Data;
    if (source.IsEmpty)
    {
      source = visible;
    }

    var original = new byte[source.Length + 1];
    source.CopyTo(original);
    var language = this.languagesDictionary[HindiTalkProbeSample.LanguageId];
    var file = UiFontFileNames.ResolvePath(PluginInterface.AssemblyLocation.DirectoryName!, language.FontName);
    this.CancelNativeFontPreparation();
    this.hindiTalkProbe = new HindiTalkProbeState((nint)addon, (nint)body, original, visible.ToArray());
    this.debugAxisProfile =
    [
      new NativeFontSelection(HindiTalkProbeSample.LanguageId, FontType.Axis, null, file)
      {
        HindiTalkProbe = true,
        GameGlyphFallbackCharacters = string.Concat(HindiTalkProbeSample.Words.Select(word => word.Glyph.ToString())),
      },
    ];
  }

  /// <summary>Checks whether a diagnostic still owns its configuration and target.</summary>
  /// <param name="selection">The requested diagnostic profile.</param>
  /// <returns>Whether the profile can remain active.</returns>
  private unsafe bool CanRunDebugAxisProfile(NativeFontSelection selection)
  {
    if (this.configuration.Lang != selection.LanguageId)
    {
      return false;
    }

    if (!selection.HindiTalkProbe)
    {
      return !this.configuration.UseCustomFonts &&
          !LanguagePresentationPolicy.RequiresOverlayOnly(this.configuration.Lang);
    }

    if (this.hindiTalkProbe is not { } probe || (this.configuration.Translate && this.configuration.TranslateTalk) ||
        !FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
      return false;
    }

    var body = GetHindiProbeTalkBody(out var addon);
    return body != null && addon->IsVisible && (nint)addon == probe.Addon && (nint)body == probe.Node &&
        body->NodeText.AsSpan().SequenceEqual(probe.OwnedText ?? probe.VisibleText);
  }

  /// <summary>Replaces the body only if the dialogue captured at command time is still visible.</summary>
  /// <returns>Whether the sample was displayed.</returns>
  private unsafe bool TryShowHindiTalkProbe()
  {
    if (this.hindiTalkProbe is not { OwnedText: null } probe)
    {
      return false;
    }

    var body = GetHindiProbeTalkBody(out var addon);
    if (body == null || !addon->IsVisible || (nint)addon != probe.Addon || (nint)body != probe.Node ||
        !body->NodeText.AsSpan().SequenceEqual(probe.VisibleText))
    {
      return false;
    }

    body->SetText(HindiTalkProbeSample.Text);
    probe.OwnedText = body->NodeText.AsSpan().ToArray();
    return true;
  }

  /// <summary>Restores the original payload while the node still displays the probe's sample.</summary>
  private unsafe void RestoreHindiTalkProbe()
  {
    var probe = this.hindiTalkProbe;
    this.hindiTalkProbe = null;
    if (probe is not { OwnedText: { } owned } || FrameworkInterface.IsFrameworkUnloading ||
        !FrameworkAccessGuard.IsClientReadyForFrameworkAccess())
    {
      return;
    }

    try
    {
      var body = GetHindiProbeTalkBody(out var addon);
      if (body != null && (nint)addon == probe.Addon && (nint)body == probe.Node &&
          body->NodeText.AsSpan().SequenceEqual(owned))
      {
        body->SetText(probe.OriginalText.AsSpan());
        PluginRuntimeLog.Information(HindiTalkProbeScope, "Restored the native Talk body.");
      }
    }
    catch (Exception exception)
    {
      PluginRuntimeLog.Warning(HindiTalkProbeScope, $"Hindi probe restoration failed: {exception.Message}");
    }
  }

  /// <summary>Resolves the live Talk body on the established Axis surface.</summary>
  /// <param name="addon">The addon resolved for this lookup.</param>
  /// <returns>The loaded Axis text node, if available.</returns>
  private static unsafe AtkTextNode* GetHindiProbeTalkBody(out AtkUnitBase* addon)
  {
    addon = GameGuiInterface.GetAddonByName<AtkUnitBase>("Talk", 1);
    var body = addon != null && addon->IsFullyLoaded() ? addon->GetTextNodeById(3) : null;
    return body != null && body->FontType == FontType.Axis ? body : null;
  }

  /// <summary>Owns a snapshot for one Talk line without retaining dereferenceable game pointers.</summary>
  /// <param name="Addon">Identity of the loaded Talk addon.</param>
  /// <param name="Node">Identity of its body text node.</param>
  /// <param name="OriginalText">Null-terminated original SeString payload.</param>
  /// <param name="VisibleText">The visible bytes at the start of the probe.</param>
  private sealed record HindiTalkProbeState(nint Addon, nint Node, byte[] OriginalText, byte[] VisibleText)
  {
    /// <summary>Gets or sets the visible bytes after the probe has replaced the body.</summary>
    internal byte[]? OwnedText { get; set; }
  }
}
#endif
