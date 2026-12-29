// <copyright file="DialogueRequestState.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Talk;

/// <summary>
/// Tracks the visible line separately from the language and database scope. The handler's
/// state gate serializes changes by frame callbacks and translation workers.
/// </summary>
internal sealed class DialogueRequestState
{
  private int id;
  private CancellationTokenSource? provider;

  /// <summary>Gets the current line ID, also sampled outside the gate for draw timings.</summary>
  internal int Id => Volatile.Read(ref this.id);

  /// <summary>Retires the previous provider wait without interrupting an admitted database write.</summary>
  internal void Advance()
  {
    Volatile.Write(ref this.id, this.id + 1);
    if (this.provider is { } previous)
    {
      this.provider = null;
      _ = CancelAndDisposeAsync(previous);
    }
  }

  /// <summary>Links a live provider call to both the line lifetime and the owning worker.</summary>
  internal CancellationToken BeginProvider(CancellationToken operationToken)
  {
    this.provider = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
    return this.provider.Token;
  }

  /// <summary>Releases the current request when the worker completes before a line change.</summary>
  internal void Complete(int requestId)
  {
    if (this.id == requestId)
    {
      this.provider?.Dispose();
      this.provider = null;
    }
  }

  /// <summary>Runs cancellation callbacks asynchronously so advancing dialogue never waits on a transport.</summary>
  private static async Task CancelAndDisposeAsync(CancellationTokenSource previous)
  {
    await previous.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    previous.Dispose();
  }
}
