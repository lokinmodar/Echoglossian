// <copyright file="NativeFontSettings.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Interface.ImGuiFileDialog;

namespace Echoglossian.PluginUI.Tabs;

/// <summary>Draws the selected language's native font profile in the first configuration tab.</summary>
internal sealed class NativeFontSettings
{
  private static readonly FontType[] Families =
  [
    FontType.Axis,
    FontType.Jupiter,
    FontType.JupiterLarge,
    FontType.MiedingerMed,
    FontType.Miedinger,
    FontType.TrumpGothic,
  ];

  private readonly FileDialogManager fileDialog = new();
  private SystemFontSelection[]? systemFonts;
  private string search = string.Empty;
  private bool fileChanged;

  /// <summary>Draws the master toggle and the current language's replacements.</summary>
  /// <param name="config">The live plugin configuration.</param>
  /// <returns>Whether the current frame edited the profile.</returns>
  public bool Draw(Config config)
  {
    var enabled = config.UseCustomFonts;
    var changed = ImGui.Checkbox(Resources.UseCustomFonts, ref enabled);
    if (changed)
    {
      config.UseCustomFonts = enabled;
      if (!enabled)
      {
        this.fileDialog.Reset();
      }
    }

    if (!enabled)
    {
      return changed;
    }

    if (LanguagePresentationPolicy.RequiresOverlayOnly(config.Lang))
    {
      ImGui.TextWrapped(Resources.CustomFontsNativeLanguageOnly);
      return changed;
    }

    using var group = ImRaii.Group();
    ImGui.TextWrapped(Resources.CustomFontsDescription);
    foreach (var family in Families)
    {
      changed |= this.DrawFamily(config, family);
    }

    return changed;
  }

  /// <summary>Renders the pending file picker outside the scrolling settings tab.</summary>
  /// <returns>Whether a file selection updated the live configuration.</returns>
  public bool DrawDialogs()
  {
    this.fileDialog.Draw();
    var changed = this.fileChanged;
    this.fileChanged = false;
    return changed;
  }

  /// <summary>Gets the display name of a game family.</summary>
  /// <param name="family">The native font family.</param>
  /// <returns>The family name displayed in settings and notifications.</returns>
  internal static string FamilyLabel(FontType family)
  {
    return family switch
    {
      FontType.Miedinger => Resources.CustomFontsMiedingerNumbers,
      FontType.MiedingerMed => "Miedinger",
      FontType.TrumpGothic => "Trump Gothic",
      FontType.JupiterLarge => Resources.CustomFontsJupiterLarge,
      _ => family.ToString(),
    };
  }

  /// <summary>Draws controls for one game font family.</summary>
  /// <param name="config">The current configuration.</param>
  /// <param name="family">The native family to edit.</param>
  /// <returns>Whether the family selection changed.</returns>
  private bool DrawFamily(Config config, FontType family)
  {
    using var id = ImRaii.PushId((int)family);
    var languageId = config.Lang;
    var selection = config.NativeFontSelections?.LastOrDefault(
        item => item?.LanguageId == languageId && item.Family == family);
    ImGui.TextUnformatted(FamilyLabel(family));
    ImGui.SameLine();
    ImGui.TextUnformatted(selection?.SystemFace is { } face
        ? $"{face.FamilyName} {face.FaceName}"
        : selection?.FilePath is { } file
            ? Path.GetFileName(file)
            : Resources.CustomFontsUseGameFont);

    if (ImGui.Button(Resources.CustomFontsSystemFonts))
    {
      this.search = string.Empty;
      this.systemFonts = null;
      ImGui.OpenPopup("SystemFontPicker");
    }

    ImGui.SameLine();
    if (ImGui.Button(Resources.CustomFontsChooseFile))
    {
      this.fileDialog.OpenFileDialog(
          Resources.CustomFontsChooseFile,
          $"{Resources.CustomFontsChooseFile}{{.ttf,.otf,.TTF,.OTF}}",
          (accepted, path) =>
          {
            if (accepted && config.UseCustomFonts && NativeFontSelection.IsFontPath(path))
            {
              this.fileChanged |= config.SetNativeFontSelection(
                  languageId, family, new NativeFontSelection(languageId, family, null, path));
            }
          });
    }

    var changed = false;
    if (selection != null)
    {
      ImGui.SameLine();
      if (ImGui.Button(Resources.CustomFontsUseGameFont))
      {
        changed = config.SetNativeFontSelection(languageId, family, null);
      }
    }

    return this.DrawSystemPicker(config, languageId, family) || changed;
  }

  /// <summary>Displays the available system faces and applies one selected row.</summary>
  /// <param name="config">The live configuration.</param>
  /// <param name="languageId">The language being edited.</param>
  /// <param name="family">The selected game font family.</param>
  /// <returns>Whether a selection changed.</returns>
  private bool DrawSystemPicker(Config config, int languageId, FontType family)
  {
    using var popup = ImRaii.Popup("SystemFontPicker");
    if (!popup)
    {
      return false;
    }

    if (this.systemFonts == null)
    {
      try
      {
        this.systemFonts = SystemFontCatalog.GetInstalledFaces();
      }
      catch (Exception exception)
      {
        PluginRuntimeLog.Warning("NativeFontSettings", $"Could not enumerate Windows fonts: {exception.Message}");
        this.systemFonts = [];
      }
    }

    if (this.systemFonts.Length == 0)
    {
      ImGui.TextWrapped(Resources.CustomFontsNoSystemFonts);
      return false;
    }

    ImGui.SetNextItemWidth(325);
    ImGui.InputText(Resources.CustomFontsSearch, ref this.search, 128);
    using var list = ImRaii.ListBox("##SystemFontList", new Vector2(430, 280));
    if (!list)
    {
      return false;
    }

    for (var i = 0; i < this.systemFonts.Length; i++)
    {
      var face = this.systemFonts[i];
      var label = $"{face.FamilyName} {face.FaceName}";
      if (!label.Contains(this.search, StringComparison.CurrentCultureIgnoreCase))
      {
        continue;
      }

      using var id = ImRaii.PushId(i);
      if (ImGui.Selectable(label))
      {
        var changed = config.SetNativeFontSelection(
            languageId, family, new NativeFontSelection(languageId, family, face, null));
        ImGui.CloseCurrentPopup();
        return changed;
      }
    }

    return false;
  }
}
