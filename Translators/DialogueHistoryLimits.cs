// <copyright file="DialogueHistoryLimits.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.Translators;

/// <summary>Immutable limits for the prior turns sent to one dialogue engine.</summary>
public sealed record DialogueHistoryLimits
{
  /// <summary>Largest number of prior turns retained by the dialogue handlers.</summary>
  public const int MaxTurns = 3;

  /// <summary>Largest configurable estimate for the history portion of a request.</summary>
  public const int MaxBudget = 4096;

  /// <summary>Gets the original three-turn behavior with no token budget.</summary>
  internal static DialogueHistoryLimits Default { get; } = new();

  /// <summary>Gets the number of prior turns to keep, including zero.</summary>
  public int MaxPriorTurns
  {
    get;
    init => field = Math.Clamp(value, 0, MaxTurns);
  } = MaxTurns;

  /// <summary>Gets the estimated history token budget. Zero disables the budget.</summary>
  public int EstimatedTokenBudget
  {
    get;
    init => field = Math.Clamp(value, 0, MaxBudget);
  }
}
