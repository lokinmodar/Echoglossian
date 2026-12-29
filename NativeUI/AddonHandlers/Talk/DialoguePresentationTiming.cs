// <copyright file="DialoguePresentationTiming.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Talk;

/// <summary>Measures one captured dialogue request while its debugger session remains open.</summary>
internal sealed class DialoguePresentationTiming
{
  /// <summary>Only the first successful native write counts, even if the game repaints.</summary>
  internal const string NativeApplied = "native-applied";

  private static object? activeSession;
  private static long lastSampleId;
  private readonly object session;
  private readonly int requestId;
  private readonly long sampleId;
  private readonly long capturedAt = Stopwatch.GetTimestamp();
  private int nativeApplied;

  /// <summary>Starts a monotonic measurement for an accepted capture.</summary>
  private DialoguePresentationTiming(object session, int requestId)
  {
    this.session = session;
    this.requestId = requestId;

    // Handler-local request IDs restart when a settings change rebuilds the handlers.
    this.sampleId = Interlocked.Increment(ref lastSampleId);
  }

  /// <summary>Starts or ends a debugger session, invalidating older measurements.</summary>
  internal static void SetDebuggerOpen(bool open)
  {
    Volatile.Write(ref activeSession, open ? new object() : null);
  }

  /// <summary>Captures a request only when the translator debugger is recording.</summary>
  internal static DialoguePresentationTiming? Capture(int requestId)
  {
    var session = Volatile.Read(ref activeSession);
    return session == null ? null : new DialoguePresentationTiming(session, requestId);
  }

  /// <summary>Samples the current request at a pipeline stage or its first native application.</summary>
  internal double? GetElapsedMilliseconds(int currentRequestId, string stage)
  {
    if (this.requestId != currentRequestId ||
        this.session != Volatile.Read(ref activeSession) ||
        (stage == NativeApplied && Interlocked.Exchange(ref this.nativeApplied, 1) != 0))
    {
      return null;
    }

    return Stopwatch.GetElapsedTime(this.capturedAt).TotalMilliseconds;
  }

  /// <summary>Arms a one-shot draw marker containing only this request, the addon and the presentation mode.</summary>
  internal void TrackFirstDraw(Action<Action>? register, string addon, bool original)
  {
    if (register != null && this.session == Volatile.Read(ref activeSession))
    {
      var stage = original ? "overlay-original-drawn" : "overlay-translation-drawn";
      register(() => this.Record(addon, this.requestId, stage));
    }
  }

  /// <summary>Emits a content-free event with the same log key for every stage of a capture.</summary>
  internal void Record(string addon, int currentRequestId, string stage)
  {
    if (this.GetElapsedMilliseconds(currentRequestId, stage) is double milliseconds)
    {
      PluginRuntimeLog.Information(FormattableString.Invariant(
          $"[DialogueTiming] addon={addon} request={this.sampleId} stage={stage} captureToStageMs={milliseconds:F1}"));
    }
  }
}
