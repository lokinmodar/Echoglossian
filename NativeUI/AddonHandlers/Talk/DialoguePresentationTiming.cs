// <copyright file="DialoguePresentationTiming.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.NativeUI.AddonHandlers.Talk;

/// <summary>Measures one captured dialogue request while its debugger session remains open.</summary>
internal sealed class DialoguePresentationTiming
{
  private static object? activeSession;
  private readonly object session;
  private readonly int requestId;
  private readonly long capturedAt = Stopwatch.GetTimestamp();
  private int nativeApplied;

  /// <summary>Starts a monotonic measurement for an accepted capture.</summary>
  private DialoguePresentationTiming(object session, int requestId)
  {
    this.session = session;
    this.requestId = requestId;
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

  /// <summary>Samples this request at overlay publication or its first successful native application.</summary>
  internal double? GetElapsedMilliseconds(int currentRequestId, bool firstNativeApply)
  {
    if (this.requestId != currentRequestId ||
        this.session != Volatile.Read(ref activeSession) ||
        (firstNativeApply && Interlocked.Exchange(ref this.nativeApplied, 1) != 0))
    {
      return null;
    }

    return Stopwatch.GetElapsedTime(this.capturedAt).TotalMilliseconds;
  }

  /// <summary>Emits a content-free sample for the debugger, keyed by addon and request generation.</summary>
  internal void Record(string addon, int currentRequestId, bool firstNativeApply)
  {
    if (this.GetElapsedMilliseconds(currentRequestId, firstNativeApply) is double milliseconds)
    {
      var stage = firstNativeApply ? "native-applied" : "published";
      PluginRuntimeLog.Information(FormattableString.Invariant(
          $"[DialogueTiming] addon={addon} request={this.requestId} stage={stage} captureToStageMs={milliseconds:F1}"));
    }
  }
}
