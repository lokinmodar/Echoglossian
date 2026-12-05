// <copyright file="EchoglossianDbContextFactory.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

namespace Echoglossian.EFCoreSqlite
{
  /// <summary>Supplies the required synchronous factory entry point for EF migration tooling.</summary>
  public class EchoglossianDbContextFactory : IDesignTimeDbContextFactory<EchoglossianDbContext>
  {
    /// <inheritdoc />
    public EchoglossianDbContext CreateDbContext(string[] args)
    {
      string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
      string fullPath = Path.Combine(appDataPath, "XIVLauncher", "pluginConfigs", "Echoglossian");
      string dbFilePath = Path.Combine(fullPath, "Echoglossian.db");

      var optionsBuilder = new DbContextOptionsBuilder<EchoglossianDbContext>();
      optionsBuilder.UseSqlite($"Data Source={dbFilePath}");

      return new EchoglossianDbContext(optionsBuilder.Options);
    }
  }
}