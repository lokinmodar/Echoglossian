// <copyright file="PluginShutdownGate.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.PluginRuntime.Startup;

/// <summary>
///     Excludes overlapping plugin lifetimes, including reloads into a new
///     assembly load context after the host's shutdown wait expires.
/// </summary>
internal static class PluginShutdownGate
{
    private const string LifetimeKey = "lokinmodar.Echoglossian.PluginLifetime";
    private static readonly SemaphoreSlim Lifetime = GetSharedLifetime();

    /// <summary>Waits until any previous lifetime has finished its cleanup.</summary>
    /// <param name="cancellationToken">Cancels the incoming plugin load.</param>
    /// <returns>A task completing once the new lifetime owns the gate.</returns>
    internal static Task EnterAsync(CancellationToken cancellationToken) =>
        Lifetime.WaitAsync(cancellationToken);

    /// <summary>Releases the lifetime only after its cleanup has settled.</summary>
    internal static void Exit() => Lifetime.Release();

    /// <summary>Bounds the host's wait without releasing the cleanup owner's gate.</summary>
    /// <param name="cleanup">The actual cleanup and final release task.</param>
    /// <param name="timeout">The maximum asynchronous wait for the host.</param>
    /// <param name="onTimeout">Reports a deferred cleanup.</param>
    /// <param name="onDeferredFailure">Reports a later cleanup failure.</param>
    /// <returns>A task completed after cleanup or the host deadline.</returns>
    internal static async Task WaitForCleanupAsync(
        Task cleanup,
        TimeSpan timeout,
        Action onTimeout,
        Action<Exception> onDeferredFailure)
    {
        using var cancelTimer = new CancellationTokenSource();
        var timer = Task.Delay(timeout, cancelTimer.Token);
        if (await Task.WhenAny(cleanup, timer).ConfigureAwait(false) == cleanup)
        {
            cancelTimer.Cancel();
            await cleanup.ConfigureAwait(false);
            return;
        }

        _ = ObserveDeferredCleanupAsync(cleanup, onDeferredFailure);
        onTimeout();
    }

    /// <summary>Gets a BCL semaphore shared across Dalamud assembly load contexts.</summary>
    /// <returns>The in-process plugin lifetime semaphore.</returns>
    private static SemaphoreSlim GetSharedLifetime()
    {
        // Serialize lookup/creation only. The interned key is shared across
        // load contexts, and no I/O or asynchronous work runs in this lock.
        lock (string.Intern(LifetimeKey))
        {
            var domain = AppDomain.CurrentDomain;
            if (domain.GetData(LifetimeKey) is SemaphoreSlim existing)
            {
                return existing;
            }

            var created = new SemaphoreSlim(1, 1);
            domain.SetData(LifetimeKey, created);
            return created;
        }
    }

    /// <summary>Observes a failure after Dalamud has stopped waiting.</summary>
    /// <param name="cleanup">The retiring operation.</param>
    /// <param name="report">The late failure observer.</param>
    /// <returns>A task completing when the retiring operation settles.</returns>
    private static async Task ObserveDeferredCleanupAsync(Task cleanup, Action<Exception> report)
    {
        try
        {
            await cleanup.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            report(error);
        }
    }
}
