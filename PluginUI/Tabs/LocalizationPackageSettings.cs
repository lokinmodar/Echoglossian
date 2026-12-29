// <copyright file="LocalizationPackageSettings.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Dalamud.Interface.ImGuiFileDialog;
using Echoglossian.LocalizationPackages;

namespace Echoglossian.PluginUI.Tabs;

/// <summary>Renders local package controls. Selection dialogs never open or parse package content.</summary>
internal sealed class LocalizationPackageSettings
{
    private readonly FileDialogManager picker = new();
    private InstalledPackage? removal;

    /// <summary>Shows the exact required game revision even if the settings window is closed at startup.</summary>
    internal static void DrawVersionMismatch(LocalizationPackageRuntime? packages)
    {
        if (packages?.VersionMismatch is not { } mismatch)
        {
            return;
        }

        var popup = Resources.CustomLocalizationPackage + "###PackageVersionMismatch";
        if (!ImGui.IsPopupOpen(popup))
        {
            ImGui.OpenPopup(popup);
        }

        if (!ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        ImGui.TextWrapped(string.Format(
            CultureInfo.CurrentCulture, Resources.PackageVersionMismatch, mismatch.Required, mismatch.Installed));
        if (ImGui.Button(Resources.CloseButtonLabel))
        {
            packages.DismissVersionMismatch();
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>Displays installed revisions and queues explicit changes for the current language.</summary>
    internal void Draw(PluginConfigWindowContext context)
    {
        ImGui.TextWrapped(Resources.PackageImportHint);
        var packages = context.Packages;
        var target = RuntimeLanguageHelper.GetConfiguredTargetLanguageCode(context.Configuration.Lang);
        ImGui.BeginDisabled(packages == null || packages.IsBusy || !context.RuntimeActionsAvailable);
        if (ImGui.Button(Resources.PackageImportZip))
        {
            this.picker.OpenFileDialog(Resources.PackageImportZip, ".zip,.ZIP", (accepted, file) =>
            {
                if (accepted && context.Configuration.UseCustomLocalizationPackage)
                {
                    packages?.Install(file, true, target);
                }
            });
        }

        ImGui.SameLine();
        if (ImGui.Button(Resources.PackageImportFolder))
        {
            this.picker.OpenFolderDialog(Resources.PackageImportFolder, (accepted, folder) =>
            {
                if (accepted && context.Configuration.UseCustomLocalizationPackage)
                {
                    packages?.Install(folder, false, target);
                }
            });
        }

        ImGui.EndDisabled();
        if (packages == null)
        {
            return;
        }

        if (packages.IsBusy)
        {
            ImGui.TextUnformatted(Resources.PackageWorking);
            return;
        }

        if (packages.Failed)
        {
            ImGui.TextWrapped(Resources.PackageInvalid);
        }
        else if (packages.LastValidation is { } summary)
        {
            ImGui.TextWrapped(string.Format(
                CultureInfo.CurrentCulture, Resources.PackageValidationSummary, summary.Accepted, summary.Skipped));
        }

        if (packages.Installed.Count == 0)
        {
            ImGui.TextWrapped(Resources.PackageEmpty);
            return;
        }

        var active = ReferenceTextCacheRegistry.ActivePackage;
        bool confirm = false;
        for (var index = 0; index < packages.Installed.Count; index++)
        {
            var package = packages.Installed[index];
            using var id = ImRaii.PushId(index);
            var selected = package.Id == active?.Package.Id;
            ImGui.BeginDisabled(target != package.TargetLanguage);
            if (ImGui.Checkbox("##ActivePackage", ref selected))
            {
                packages.Select(selected ? package : null, target);
            }

            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.TextUnformatted(package.DisplayName);
            ImGui.SameLine();
            if (ImGui.SmallButton(Resources.Delete))
            {
                this.removal = package;
                confirm = true;
            }

            var revision = package.Version.Length == 64 ? package.Version[..12] : package.Version;
            ImGui.TextUnformatted(string.Format(
                CultureInfo.CurrentCulture, Resources.PackageCoverage, package.SourceLanguage,
                package.TargetLanguage, package.GameVersion, package.Fields.Count, revision));
            if (selected && active is { Stale: > 0 })
            {
                ImGui.TextUnformatted(string.Format(CultureInfo.CurrentCulture, Resources.PackageStale, active.Stale));
            }
        }

        var popup = Resources.Delete + "###RemoveLocalizationPackage";
        if (confirm)
        {
            ImGui.OpenPopup(popup);
        }

        if (this.removal is { } removal && ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted(string.Format(CultureInfo.CurrentCulture, Resources.PackageRemoveConfirmation, removal.DisplayName));
            if (ImGui.Button(Resources.Delete))
            {
                packages.Remove(removal);
                this.removal = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button(Resources.Cancel))
            {
                this.removal = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }
    }

    /// <summary>Renders file and folder pickers outside the scrolling tab.</summary>
    internal void DrawDialogs() => this.picker.Draw();
}
