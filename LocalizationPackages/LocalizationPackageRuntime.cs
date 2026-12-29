// <copyright file="LocalizationPackageRuntime.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.LocalizationPackages;

/// <summary>
/// Owns one UI operation at a time. The Framework captures canonical sources and
/// publishes completed installations. File and SQLite operations run on a worker.
/// </summary>
internal sealed class LocalizationPackageRuntime(
    LocalizationPackageStore store,
    Func<string, PackageSource> captureSource,
    Func<string, CancellationToken, Task<byte[]?>> readOriginal) : IAsyncDisposable
{
    private readonly CancellationTokenSource shutdown = new();
    private Change? request;
    private Completion? completion;
    private Task? worker;
    private InstalledPackage? attempted;

    /// <summary>Gets the last committed installations, including inactive languages.</summary>
    internal IReadOnlyList<InstalledPackage> Installed { get; private set; } = [];

    /// <summary>Gets whether the settings panel must wait for the current operation.</summary>
    internal bool IsBusy => this.request != null;

    /// <summary>Gets the current worker for shutdown and integration checks.</summary>
    internal Task PendingWork => this.worker ?? Task.CompletedTask;

    /// <summary>Gets whether the latest request was rejected or failed.</summary>
    internal bool Failed { get; private set; }

    /// <summary>Gets the last successful file validation counts for the settings panel.</summary>
    internal (int Accepted, int Skipped)? LastValidation { get; private set; }

    /// <summary>Gets the required and installed versions until the user dismisses the warning.</summary>
    internal PackageVersionException? VersionMismatch { get; private set; }

    /// <summary>Dismisses this specific warning without retrying the import.</summary>
    internal void DismissVersionMismatch() => this.VersionMismatch = null;

    /// <summary>Loads installed data during startup without requiring the original ZIP or folder.</summary>
    internal async Task LoadAsync(CancellationToken token)
    {
        try
        {
            this.Installed = await Task.Run(() => store.LoadAsync(token), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            this.Reject(error);
        }
    }

    /// <summary>Accepts one selected local input for the captured target language.</summary>
    internal void Install(string path, bool release, string target)
    {
        this.request ??= new Change(target, path, release, null);
    }

    /// <summary>Accepts removal after the settings panel has confirmed package ownership.</summary>
    internal void Remove(InstalledPackage package)
    {
        this.request ??= new Change(package.TargetLanguage, null, false, package.Id);
    }

    /// <summary>Requests activation or deactivation on the next Framework tick.</summary>
    internal void Select(InstalledPackage? package, string target)
    {
        this.request ??= new Change(target, null, false, null, package);
    }

    /// <summary>Starts a worker or publishes its result on a later Framework tick.</summary>
    /// <returns>True when a new installation snapshot reached the Framework.</returns>
    internal bool Tick(Config config, string target)
    {
        if (this.request is not { } change)
        {
            return false;
        }

        if (this.worker == null)
        {
            this.Failed = false;
            if (change.Path == null && change.RemoveId == null)
            {
                this.request = null;
                return change.Target == target && this.ApplySelection(config, change.Selection, target);
            }

            try
            {
                var source = change.Path == null ? null : captureSource(change.Target);
                this.worker = Task.Run(() => this.CommitAsync(change, source, this.shutdown.Token));
            }
            catch (Exception error)
            {
                this.request = null;
                this.Reject(error);
            }

            return false;
        }

        if (!this.worker.IsCompleted)
        {
            return false;
        }

        // CommitAsync writes a single result before Task completion. The Framework
        // never blocks the worker or shares its SQLite connection.
        var result = this.completion!;
        this.worker = null;
        this.request = null;
        this.completion = null;
        if (result.Error != null)
        {
            this.Reject(result.Error);
            return false;
        }

        this.Installed = result.Packages!;
        this.LastValidation = result.Validation;
        if (change.RemoveId != null &&
            config.ActiveLocalizationPackages.GetValueOrDefault(change.Target) == change.RemoveId)
        {
            config.SelectLocalizationPackage(change.Target, null);
        }

        return true;
    }

    /// <summary>Validates a selection before replacing an existing active installation.</summary>
    private bool ApplySelection(Config config, InstalledPackage? package, string target)
    {
        if (this.IsBusy || !config.UseCustomLocalizationPackage)
        {
            return false;
        }

        try
        {
            if (package != null && (!this.Installed.Contains(package) || package.TargetLanguage != target))
            {
                return false;
            }

            this.Publish(package, target);
            config.SelectLocalizationPackage(target, package?.Id);
            this.Failed = false;
            return true;
        }
        catch (Exception error)
        {
            this.Reject(error);
            return false;
        }
    }

    /// <summary>Restores the selected revision after startup, language changes or an atomic update.</summary>
    internal void Refresh(Config config, string target)
    {
        var selected = config.UseCustomLocalizationPackage
            ? config.ActiveLocalizationPackages.GetValueOrDefault(target)
            : null;
        var package = selected == null ? null :
            this.Installed.FirstOrDefault(item => item.Id == selected && item.TargetLanguage == target);
        if (ReferenceEquals(this.attempted, package))
        {
            return;
        }

        try
        {
            this.Publish(package, target);
        }
        catch (Exception error)
        {
            // A saved selection may belong to an earlier game patch. Do not
            // publish stale fields or retry the popup on unrelated settings edits.
            this.attempted = package;
            ReferenceTextCacheRegistry.PublishPackage(null);
            this.Reject(error);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await this.shutdown.CancelAsync().ConfigureAwait(false);
        await this.PendingWork.ConfigureAwait(false);
        this.shutdown.Dispose();
    }

    /// <summary>Publishes both sheets only after verifying the entire selected revision.</summary>
    private void Publish(InstalledPackage? package, string target)
    {
        var active = package == null ? null : new PackageProjection(package, captureSource(target));
        if (active != null && active.Stale == package!.Fields.Count)
        {
            throw new InvalidDataException();
        }

        ReferenceTextCacheRegistry.PublishPackage(active);
        this.attempted = package;
    }

    /// <summary>Validates before opening a write transaction and returns only committed rows.</summary>
    private async Task CommitAsync(Change change, PackageSource? source, CancellationToken token)
    {
        try
        {
            if (change.RemoveId != null)
            {
                this.completion = new Completion(await store.RemoveAsync(change.RemoveId, token).ConfigureAwait(false), null);
                return;
            }

            var (package, accepted, skipped) = await GubalPackageImporter.ReadAsync(
                change.Path!, change.Release, source!, readOriginal, token).ConfigureAwait(false);
            var packages = await store.InstallAsync(package, token).ConfigureAwait(false);
            this.completion = new Completion(packages, null, (accepted, skipped));
        }
        catch (Exception error)
        {
            this.completion = new Completion(null, error);
        }
    }

    /// <summary>Reports an operation outcome without logging package text, paths or exception messages.</summary>
    private void Reject(Exception error)
    {
        this.Failed = true;
        this.LastValidation = null;
        this.VersionMismatch = error as PackageVersionException;
        PluginRuntimeLog.Warning("LocalizationPackages", $"Package operation rejected ({error.GetType().Name}).");
    }

    /// <summary>Stores the immutable UI choice until the next Framework tick.</summary>
    private sealed record Change(string Target, string? Path, bool Release, string? RemoveId, InstalledPackage? Selection = null);

    /// <summary>Publishes one worker result after all file handles have been released.</summary>
    private sealed record Completion(
        IReadOnlyList<InstalledPackage>? Packages, Exception? Error, (int Accepted, int Skipped)? Validation = null);
}
