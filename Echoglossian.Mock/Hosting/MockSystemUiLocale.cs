// <copyright file="MockSystemUiLocale.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using DalaMock.Core.Mocks;

namespace Echoglossian.Mock.Hosting;

/// <summary>Provides a display language through the DalaMock plugin service container.</summary>
/// <param name="locale">The simulated system display language.</param>
public sealed class MockSystemUiLocale(string locale) : IMockService
{
    /// <inheritdoc/>
    public string ServiceName => "System UI locale";

    /// <summary>Returns the simulated system display language.</summary>
    /// <returns>The language tag configured by the host.</returns>
    public string GetLocale() => locale;
}
