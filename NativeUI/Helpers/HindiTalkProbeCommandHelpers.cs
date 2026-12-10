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

  /// <summary>Starts or stops the native Hindi diagnostic on the framework thread.</summary>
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
    this.hindiTalkProbe = new HindiTalkProbeState(
        (nint)addon, (nint)body, original, visible.ToArray(),
        body->GetWidth(), body->GetHeight(), body->TextFlags);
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
        !body->NodeText.AsSpan().SequenceEqual(probe.VisibleText) ||
        body->GetWidth() != probe.Width || body->GetHeight() != probe.Height || body->TextFlags != probe.TextFlags)
    {
      return false;
    }

    // Keep reflow from splitting the UTF-8 words before the layout hook can match them.
    probe.OwnedText = probe.VisibleText;
    body->TextFlags = HindiTalkProbeSample.GetExplicitLineFlags(probe.TextFlags);
    body->SetText(HindiTalkProbeSample.Text);
    probe.RestoreDimensions(body);
    probe.OwnedText = body->NodeText.AsSpan().ToArray();
    var explicitBreaks = probe.OwnedText.Count(value => value == (byte)'\n');
    PluginRuntimeLog.Information(
        HindiTalkProbeScope,
        $"Hindi probe layout: {body->GetWidth()}x{body->GetHeight()}, {explicitBreaks} line breaks.");
    return true;
  }

  /// <summary>Releases the probe's layout and restores its original payload if the dialogue has not advanced.</summary>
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
      if (body == null || (nint)addon != probe.Addon || (nint)body != probe.Node)
      {
        return;
      }

      var liveFlags = body->TextFlags;
      var restoredFlags = HindiTalkProbeSample.RestoreTextFlags(probe.TextFlags, liveFlags);
      body->TextFlags = restoredFlags;
      if (!body->NodeText.AsSpan().SequenceEqual(owned))
      {
        // The game supplied a new line while the sample's flags were active.
        if (restoredFlags != liveFlags && body->OriginalTextPointer.Value != null)
        {
          body->ApplyTextFlow();
        }

        return;
      }

      probe.RestoreDimensions(body);
      body->SetText(probe.OriginalText.AsSpan());
      var restoredVisible = body->NodeText.AsSpan().SequenceEqual(probe.VisibleText);
      if (!restoredVisible)
      {
        // SetText points OriginalTextPointer at NodeText. If the game reflows the copied source
        // differently, put back its captured visible payload with its original line breaks.
        var visible = new byte[probe.VisibleText.Length + 1];
        probe.VisibleText.CopyTo(visible, 0);
        try
        {
          body->TextFlags = HindiTalkProbeSample.GetExplicitLineFlags(restoredFlags);
          body->SetText(visible.AsSpan());
        }
        finally
        {
          body->TextFlags = restoredFlags;
        }
      }

      probe.RestoreDimensions(body);
      PluginRuntimeLog.Information(
          HindiTalkProbeScope,
          $"Restored the native Talk body at {body->GetWidth()}x{body->GetHeight()}. " +
          $"Captured visible text matches: {body->NodeText.AsSpan().SequenceEqual(probe.VisibleText)}.");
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
  /// <param name="Width">The original native wrap width.</param>
  /// <param name="Height">The original native node height.</param>
  /// <param name="TextFlags">The original text flow flags.</param>
  private sealed record HindiTalkProbeState(
      nint Addon, nint Node, byte[] OriginalText, byte[] VisibleText, ushort Width, ushort Height, TextFlags TextFlags)
  {
    /// <summary>Gets or sets the visible bytes after the probe has replaced the body.</summary>
    internal byte[]? OwnedText { get; set; }

    /// <summary>Resets the diagnostic node to its baseline dimensions.</summary>
    /// <param name="body">The live body verified by the diagnostic.</param>
    internal unsafe void RestoreDimensions(AtkTextNode* body)
    {
      body->SetWidth(this.Width);
      body->SetHeight(this.Height);
    }
  }
}
#endif
