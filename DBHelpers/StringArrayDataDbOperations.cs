// <copyright file="StringArrayDataDbOperations.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using Echoglossian.DBHelpers;
using Echoglossian.EFCoreSqlite.Models;
using Echoglossian.Persistence;

namespace Echoglossian;

/// <summary>
///     Routes structured StringArrayData reads and writes through the
///     process-lifetime persistence coordinator.
/// </summary>
public partial class Echoglossian
{
    /// <summary>Gets the active process-lifetime persistence adapter.</summary>
    internal static StringArrayDataPersistenceWriter? StringArrayDataWriter =>
        activeInstance?.stringArrayDataPersistenceWriter;

    /// <summary>Resolves one canonical row without blocking a callback thread.</summary>
    /// <param name="probe">The captured lookup identity.</param>
    /// <param name="scope">The captured reuse policy.</param>
    /// <returns>The committed row, or <see langword="null" />.</returns>
    internal static async Task<StringArrayDatas?> FindStringArrayDataAsync(
        StringArrayDatas probe,
        TranslationReuseScope scope)
    {
        var writer = StringArrayDataWriter;
        if (writer == null || writer.ShutdownToken.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            while (true)
            {
                var admission = writer.TryFind(
                    probe,
                    scope,
                    out var completion);
                if (admission == PersistenceAdmissionStatus.RejectedCapacity)
                {
                    await Task.Delay(25, writer.ShutdownToken)
                        .ConfigureAwait(false);
                    continue;
                }

                var result = await completion.ConfigureAwait(false);
                return result.Status == PersistenceCompletionStatus.Succeeded
                    ? result.Value
                    : null;
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Persists one completed canonical row asynchronously.</summary>
    /// <param name="row">The captured row.</param>
    /// <param name="admitIfCurrent">The optional atomic ownership guard.</param>
    /// <returns>Whether persistence committed or was unchanged.</returns>
    internal static async Task<bool> PersistStringArrayDataAsync(
        StringArrayDatas row,
        Func<Action, bool>? admitIfCurrent = null)
    {
        var writer = StringArrayDataWriter;
        if (writer == null || writer.ShutdownToken.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            while (true)
            {
                Task<PersistenceWriteResult>? completion = null;
                var admission = PersistenceAdmissionStatus.RejectedShutdown;
                void Admit()
                {
                    admission = writer.TryPersist(row, out completion);
                }

                if (admitIfCurrent != null)
                {
                    if (!admitIfCurrent(Admit))
                    {
                        return false;
                    }
                }
                else
                {
                    Admit();
                }

                if (admission == PersistenceAdmissionStatus.RejectedCapacity)
                {
                    if (admitIfCurrent == null)
                    {
                        await Task.Delay(25, writer.ShutdownToken)
                            .ConfigureAwait(false);
                        continue;
                    }

                    await Task.Delay(25, writer.ShutdownToken)
                        .ConfigureAwait(false);
                    continue;
                }

                var result = await completion!.ConfigureAwait(false);
                return result.Status is PersistenceCompletionStatus.Succeeded
                    or PersistenceCompletionStatus.Unchanged;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
