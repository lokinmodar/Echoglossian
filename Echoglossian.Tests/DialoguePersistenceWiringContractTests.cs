// <copyright file="DialoguePersistenceWiringContractTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.IO;

using Xunit;

namespace Echoglossian.Tests;

/// <summary>
///     Guards the callback-safe dialogue persistence wiring.
/// </summary>
public sealed class DialoguePersistenceWiringContractTests
{
    /// <summary>
    ///     Ensures dialogue handlers receive cache-only callback lookups and
    ///     coordinator-owned asynchronous database lookups.
    /// </summary>
    [Fact]
    public void AddonHandlerWiring_UsesAsynchronousDialoguePersistence()
    {
        var root = FindRepositoryRoot();
        var source = File.ReadAllText(Path.Combine(
                root.FullName,
                "NativeUI",
                "Helpers",
                "AddonHandlerWiring.cs"))
            .ReplaceLineEndings("\n");

        Assert.Contains(
            "this.FindAndReturnTalkSubtitleMessageAsync",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "this.FindAndReturnMiniTalkMessageAsync",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "this.FindAndReturnCutSceneSelectStringMessageAsync",
            source,
            StringComparison.Ordinal);
        Assert.Equal(
            4,
            CountOccurrences(source, "this.FindSelectionDialogTextAsync"));
        Assert.Contains(
            "InsertCutSceneSelectStringData(\n                          selectString,\n                          cancellationToken)",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "selectString => Task.Run(",
            source,
            StringComparison.Ordinal);
    }

    /// <summary>
    ///     Counts non-overlapping occurrences of one contract fragment.
    /// </summary>
    /// <param name="source">The source text.</param>
    /// <param name="value">The contract fragment.</param>
    /// <returns>The number of occurrences.</returns>
    private static int CountOccurrences(string source, string value)
    {
        return source.Split(value, StringSplitOptions.None).Length - 1;
    }

    /// <summary>
    ///     Finds the repository root from the test output directory.
    /// </summary>
    /// <returns>The repository root directory.</returns>
    private static DirectoryInfo FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Echoglossian.slnx")))
            {
                return current;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate repository root.");
    }
}
