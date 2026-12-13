// <copyright file="SyncDatabaseHotPathAuditTests.cs" company="lokinmodar">
// Copyright (c) lokinmodar. All rights reserved.
// Licensed under the Creative Commons Attribution-NonCommercial-NoDerivatives 4.0 International Public License license.
// </copyright>

using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Echoglossian.Tests;

/// <summary>
/// Verifies the repository synchronous-database audit command contract.
/// </summary>
public sealed class SyncDatabaseHotPathAuditTests
{
    /// <summary>Attributes structured persistence inside the shared base to its owning migration domain.</summary>
    /// <param name="fileName">The shared base or safe async partial file.</param>
    /// <param name="method">The structured persistence operation.</param>
    [Theory]
    [InlineData("DbFirstGameWindowAddonHandler.cs", "FindStringArrayData")]
    [InlineData("DbFirstGameWindowAddonHandler.cs", "InsertStringArrayData")]
    [InlineData("DbFirstGameWindowAddonHandler.Translation.cs", "FindStringArrayData")]
    [InlineData("DbFirstGameWindowAddonHandler.Translation.cs", "InsertStringArrayData")]
    public void AuditScript_SharedBaseStructuredPersistence_BelongsToDb6(string fileName, string method)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            $"NativeUI/AddonHandlers/Common/{fileName}",
            $"public void Read() {{ StringArrayDataPersistenceHelper.{method}(dir, row); GameWindowPersistenceHelper.InsertGameWindow(dir, row); }}");
        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var findings = document.RootElement.GetProperty("allowedFindings").EnumerateArray().ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, findings.Length);
        Assert.Equal("DB-6", Assert.Single(findings, finding => finding.GetProperty("evidence").GetString()!
            .StartsWith("StringArrayDataPersistenceHelper", StringComparison.Ordinal)).GetProperty("stage").GetString());
        Assert.Equal("DB-5", Assert.Single(findings, finding => finding.GetProperty("evidence").GetString()!
            .StartsWith("GameWindowPersistenceHelper", StringComparison.Ordinal)).GetProperty("stage").GetString());
    }

    /// <summary>
    ///     Ensures awaited collection results lose database provenance while later query aliases remain audited.
    /// </summary>
    /// <param name="materialization">The asynchronous collection materialization.</param>
    [Theory]
    [InlineData("ToListAsync()")]
    [InlineData("ToArrayAsync()")]
    [InlineData("ToDictionaryAsync(row => row.Id)")]
    [InlineData("ToHashSetAsync()")]
    public void AuditScript_AwaitedCollection_IsMemoryButLaterQueryRemainsDebt(string materialization)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "DBHelpers/AsyncCollectionFixture.cs",
            "public async Task Read(EchoglossianDbContext context) { " +
            $"var rows = await context.Rows.{materialization}.ConfigureAwait(false); " +
            "_ = rows.FirstOrDefault(); _ = rows.ToList(); " +
            "var query = context.Rows.Where(row => row.Id > 0); _ = query.FirstOrDefault(); }");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var queries = document.RootElement.GetProperty("allowedFindings").EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "sync-ef-query")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("FirstOrDefault( [occurrence 1]", Assert.Single(queries).GetProperty("evidence").GetString());
    }

    /// <summary>
    ///     Ensures an async collection alias does not erase a database-context parameter in another method.
    /// </summary>
    [Fact]
    public void AuditScript_AwaitedCollection_DoesNotEraseContextParameterInAnotherMethod()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "DBHelpers/RepeatedIdentifierFixture.cs",
            "public async Task Load(EchoglossianDbContext context) { " +
            "var rows = await context.Rows.ToListAsync().ConfigureAwait(false); } " +
            "public void Read(EchoglossianDbContext rows) { _ = rows.Rows.FirstOrDefault(); }");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var queries = document.RootElement.GetProperty("allowedFindings").EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "sync-ef-query")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("FirstOrDefault( [occurrence 1]", Assert.Single(queries).GetProperty("evidence").GetString());
    }

    /// <summary>
    ///     Ensures EF local-view operations are memory-only without exempting real queries in the same statement.
    /// </summary>
    [Fact]
    public void AuditScript_LocalView_IsMemoryButLaterDatabaseReceiversRemainDebt()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "DBHelpers/LocalCollectionFixture.cs",
            "public void Read(EchoglossianDbContext context) { " +
            "var localRows = context.Rows.Local; _ = localRows.ToList(); " +
            "_ = context.Rows.Local.FirstOrDefault(); " +
            "foreach (var row in context.Rows.Local) {} " +
            "_ = context.Rows.Local.FirstOrDefault() ?? context.Rows.FirstOrDefault(); " +
            "var query = context.Rows.Where(row => row.Id > 0); _ = query.ToList(); }");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var queries = document.RootElement.GetProperty("allowedFindings").EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "sync-ef-query")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(2, queries.Length);
        Assert.Contains(queries, finding => finding.GetProperty("evidence").GetString() == "FirstOrDefault( [occurrence 1]");
        Assert.Contains(queries, finding => finding.GetProperty("evidence").GetString() == "ToList( [occurrence 1]");
    }

    /// <summary>
    /// Ensures async helper calls are excluded while synchronous calls remain findings.
    /// </summary>
    /// <param name="methodName">The persistence operation prefix.</param>
    [Theory]
    [InlineData("FindReferenceText")]
    [InlineData("InsertReferenceText")]
    [InlineData("RecordReferenceText")]
    [InlineData("UpsertReferenceText")]
    public void AuditScript_AsyncPersistenceHelper_IsNotSynchronousDebt(string methodName)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "DBHelpers/Fixture.cs",
            $"ReferenceTextPersistenceHelper.{methodName}(context, row); " +
            $"await ReferenceTextPersistenceHelper.{methodName}Async(context, row);");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var finding = Assert.Single(document.RootElement.GetProperty("allowedFindings").EnumerateArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("persistence-helper-call", finding.GetProperty("category").GetString());
        Assert.Equal(
            $"ReferenceTextPersistenceHelper.{methodName}( [occurrence 1]",
            finding.GetProperty("evidence").GetString());
    }

    /// <summary>
    /// Ensures an untracked synchronous save in a runtime path fails the audit.
    /// </summary>
    [Fact]
    public void AuditScript_NewRuntimeSaveChanges_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/Helpers/Fixture.cs",
            "public void Tick() { context.SaveChanges(); }");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-save", result.Output, StringComparison.Ordinal);
        Assert.Contains("NativeUI/Helpers/Fixture.cs", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures synchronous set-based update and delete operations fail the audit.
    /// </summary>
    /// <param name="methodName">The synchronous bulk operation method name.</param>
    [Theory]
    [InlineData("ExecuteUpdate")]
    [InlineData("ExecuteDelete")]
    public void AuditScript_SynchronousBulkWrite_ReturnsFailure(string methodName)
    {
        using var fixture = this.CreateFixture();
        var statement = methodName == "ExecuteUpdate"
            ? "query.ExecuteUpdate(setters => setters);"
            : "query.ExecuteDelete();";
        fixture.WriteSource("DBHelpers/BulkWriteFixture.cs", statement);

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-bulk-write", result.Output, StringComparison.Ordinal);
        Assert.Contains(methodName, result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures raw synchronous SQLite command execution fails the audit.
    /// </summary>
    /// <param name="methodName">The synchronous SQLite method name.</param>
    [Theory]
    [InlineData("ExecuteNonQuery")]
    [InlineData("ExecuteReader")]
    [InlineData("ExecuteScalar")]
    [InlineData("ExecuteSqlInterpolated")]
    public void AuditScript_SynchronousSqliteCommand_ReturnsFailure(
        string methodName)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/RawSqliteFixture.cs",
            $"command.{methodName}();");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-sql-command", result.Output, StringComparison.Ordinal);
        Assert.Contains(methodName, result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures database-like text in comments and literals does not create an
    /// audit finding.
    /// </summary>
    /// <param name="source">The non-code source fixture.</param>
    [Theory]
    [InlineData("// context.SaveChanges();")]
    [InlineData("/// <summary>context.SaveChanges()</summary>")]
    [InlineData("/* context.SaveChanges(); */")]
    [InlineData("var text = \"context.SaveChanges();\";")]
    [InlineData("var text = @\"context.SaveChanges();\";")]
    public void AuditScript_NonCodeDatabaseText_IsIgnored(string source)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource("NativeUI/NonCodeFixture.cs", source);

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.Equal(0, result.ExitCode);
    }

    /// <summary>
    /// Ensures direct synchronous operations split before their opening
    /// parenthesis fail the audit.
    /// </summary>
    /// <param name="operationName">The operation or constructed type name.</param>
    /// <param name="category">The expected audit category.</param>
    [Theory]
    [InlineData("SaveChanges", "sync-ef-save")]
    [InlineData("ExecuteUpdate", "sync-ef-bulk-write")]
    [InlineData("EchoglossianDbContext", "direct-db-context")]
    [InlineData("Wait", "blocking-wait")]
    public void AuditScript_WrappedDirectOperation_ReturnsFailure(
        string operationName,
        string category)
    {
        using var fixture = this.CreateFixture();
        var source = operationName == "EchoglossianDbContext"
            ? string.Join(
                Environment.NewLine,
                "var context = new EchoglossianDbContext",
                "    (configDir);")
            : string.Join(
                Environment.NewLine,
                $"operation.{operationName}",
                "    ();");
        fixture.WriteSource("NativeUI/WrappedDirectFixture.cs", source);

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(category, result.Output, StringComparison.Ordinal);
        Assert.Contains(operationName, result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures synchronously awaiting a task through GetAwaiter and GetResult
    /// fails the audit.
    /// </summary>
    [Fact]
    public void AuditScript_GetAwaiterGetResult_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/BlockingFixture.cs",
            "databaseTask.GetAwaiter().GetResult();");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("blocking-wait", result.Output, StringComparison.Ordinal);
        Assert.Contains("GetAwaiter", result.Output, StringComparison.Ordinal);
    }

    /// <summary>Checks that the native font result stays visible as a reviewed observation in CI.</summary>
    [Fact]
    public void AuditScript_NativeFontCompletedTask_IsReviewed()
    {
        using var fixture = this.CreateFixture();
        const string path = "GeneralHelpers/NativeFontRuntime.cs";
        fixture.WriteSource(path, File.ReadAllText(Path.Combine(this.FindRepositoryRoot().FullName, path)));

        Assert.Equal(0, this.RunAudit(fixture, updateBaseline: true).ExitCode);
        var result = this.RunAudit(fixture, updateBaseline: false, enforce: true);
        using var baseline = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var finding = Assert.Single(baseline.RootElement.GetProperty("allowedFindings").EnumerateArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"completed-task-result|{path}|.GetAwaiter().GetResult( [occurrence 1]", finding.GetProperty("id").GetString());
    }

    /// <summary>Checks that only the guarded native font result read qualifies, even after refreshing the baseline.</summary>
    /// <param name="original">The reviewed source fragment.</param>
    /// <param name="replacement">A change that introduces a possible blocking wait.</param>
    [Theory]
    [InlineData("if (!pending.Work.IsCompleted)", "if (false)")]
    [InlineData("if (!pending.Work.IsCompleted)", "if (!other.Work.IsCompleted)")]
    [InlineData("this.pendingNativeFonts = null;", "pending = other; this.pendingNativeFonts = null;")]
    [InlineData("this.StartNativeFontPreparation(profile);", "this.CompleteNativeFontPreparation(other, canApply);")]
    [InlineData("pending.Work.GetAwaiter()", "other.Work.GetAwaiter()")]
    public void AuditScript_NativeFontUnguardedWait_IsProhibited(string original, string replacement)
    {
        using var fixture = this.CreateFixture();
        const string path = "GeneralHelpers/NativeFontRuntime.cs";
        var source = File.ReadAllText(Path.Combine(this.FindRepositoryRoot().FullName, path));
        fixture.WriteSource(path, source.Replace(original, replacement, StringComparison.Ordinal));

        Assert.Equal(0, this.RunAudit(fixture, updateBaseline: true).ExitCode);
        var result = this.RunAudit(fixture, updateBaseline: false, enforce: true);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains($"prohibited sync database finding: blocking-wait|{path}|", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures a regular Result property on a response DTO is not classified as
    /// a blocking task wait.
    /// </summary>
    [Fact]
    public void AuditScript_OrdinaryResultProperty_IsNotBlockingWait()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "Translators/ResponseFixture.cs",
            "_ = deepLResponse.Result.Texts;");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var blockingFindings = document.RootElement
            .GetProperty("allowedFindings")
            .EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "blocking-wait")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(blockingFindings);
    }

    /// <summary>
    /// Ensures Result access on a declared task remains blocking debt.
    /// </summary>
    [Fact]
    public void AuditScript_TaskResult_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/TaskResultFixture.cs",
            "Task<string> translationTask = TranslateAsync(); _ = translationTask.Result;");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("blocking-wait", result.Output, StringComparison.Ordinal);
        Assert.Contains(".Result", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures a persistence-helper invocation split across source lines fails
    /// the audit.
    /// </summary>
    [Fact]
    public void AuditScript_WrappedPersistenceHelperCall_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/WrappedHelperFixture.cs",
            string.Join(
                Environment.NewLine,
                "StringArrayDataPersistenceHelper",
                "    .InsertStringArrayData(config, row);"));

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("persistence-helper-call", result.Output, StringComparison.Ordinal);
        Assert.Contains("InsertStringArrayData", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures an untracked synchronous database context construction in the
    /// startup cache path fails the audit and is assigned an approved stage.
    /// </summary>
    [Fact]
    public void AuditScript_NewCacheDbContext_ReturnsFailureWithApprovedStage()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "Cache/Fixture.cs",
            "public void Load() { using var context = new EchoglossianDbContext(configDir); }");

        var result = this.RunAudit(fixture, updateBaseline: false);
        var report = File.ReadAllText(fixture.ReportPath);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("direct-db-context", result.Output, StringComparison.Ordinal);
        Assert.Contains("Cache/Fixture.cs", result.Output, StringComparison.Ordinal);
        Assert.Contains("## DB-7", report, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures every production source directory is audited without requiring
    /// an explicit scanner allowlist entry.
    /// </summary>
    /// <param name="sourceDirectory">The production source directory.</param>
    [Theory]
    [InlineData("PluginRuntime")]
    [InlineData("Services")]
    public void AuditScript_ProductionSourceDirectory_ReturnsFailure(
        string sourceDirectory)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            $"{sourceDirectory}/Fixture.cs",
            "public void Save() { context.SaveChanges(); }");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-save", result.Output, StringComparison.Ordinal);
        Assert.Contains($"{sourceDirectory}/Fixture.cs", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures synchronous queries through the plugin database context fail the
    /// audit outside the legacy database directories.
    /// </summary>
    /// <param name="sourceDirectory">The production source directory.</param>
    [Theory]
    [InlineData("Cache")]
    [InlineData("NativeUI/Helpers")]
    public void AuditScript_DbContextQueryOutsideDatabaseDirectories_ReturnsFailure(
        string sourceDirectory)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            $"{sourceDirectory}/Fixture.cs",
            "public void Load(EchoglossianDbContext context) { _ = context.Rows.ToList(); }");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-query", result.Output, StringComparison.Ordinal);
        Assert.Contains($"{sourceDirectory}/Fixture.cs", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures synchronous EF query terminals beyond the original allowlist
    /// fail the audit.
    /// </summary>
    /// <param name="methodName">The synchronous query terminal.</param>
    [Theory]
    [InlineData("Last")]
    [InlineData("Max")]
    [InlineData("Sum")]
    [InlineData("ToDictionary")]
    public void AuditScript_AdditionalDbContextQueryTerminal_ReturnsFailure(
        string methodName)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/AdditionalQueryFixture.cs",
            $"public void Load(EchoglossianDbContext context) {{ _ = context.Rows.{methodName}(); }}");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-query", result.Output, StringComparison.Ordinal);
        Assert.Contains(methodName, result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures database-query provenance survives local query aliases until
    /// materialization.
    /// </summary>
    [Fact]
    public void AuditScript_DbContextQueryThroughLocalAliases_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "Cache/AliasedQueryFixture.cs",
            string.Join(
                Environment.NewLine,
                "public void Load(EchoglossianDbContext context)",
                "{",
                "    var query = context.Rows.Where(row => row.Id > 0);",
                "    var orderedQuery = query.OrderBy(row => row.Id);",
                "    _ = orderedQuery.ToList();",
                "}"));

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-query", result.Output, StringComparison.Ordinal);
        Assert.Contains("ToList", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures synchronously enumerating a context-derived alias with foreach
    /// fails the audit.
    /// </summary>
    [Fact]
    public void AuditScript_DbContextQueryForeachAlias_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/ForeachQueryFixture.cs",
            string.Join(
                Environment.NewLine,
                "public void Load(EchoglossianDbContext context)",
                "{",
                "    var query = context.Rows.Where(row => row.Id > 0);",
                "    foreach (var row in query)",
                "    {",
                "        Consume(row);",
                "    }",
                "}"));

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("sync-ef-query", result.Output, StringComparison.Ordinal);
        Assert.Contains("foreach", result.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Ensures an in-memory LINQ terminal in a database-context source file is
    /// not misclassified as synchronous database debt.
    /// </summary>
    [Fact]
    public void AuditScript_InMemoryQueryInDbContextFile_IsNotDatabaseDebt()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "Cache/Fixture.cs",
            string.Join(
                Environment.NewLine,
                "public void Load(EchoglossianDbContext context) { _ = context.Rows.ToList().Select(row => row.Id).ToList(); }",
                "public void Normalize(List<int> rows) { _ = rows.ToList(); }"));

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var queryFindings = document.RootElement
            .GetProperty("allowedFindings")
            .EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "sync-ef-query")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Single(queryFindings);
    }

    /// <summary>
    /// Ensures database-oriented directories do not make an in-memory LINQ
    /// terminal database debt by location alone.
    /// </summary>
    /// <param name="relativePath">The production fixture path.</param>
    [Theory]
    [InlineData("DBHelpers/Fixture.cs")]
    [InlineData("DBManagerUI/Services/Fixture.cs")]
    [InlineData("EFCoreSqlite/Models/Fixture.cs")]
    public void AuditScript_InMemoryQueryInDatabaseDirectory_IsNotDatabaseDebt(
        string relativePath)
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            relativePath,
            "public void Normalize(List<int> rows) { _ = rows.ToList(); }");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var queryFindings = document.RootElement
            .GetProperty("allowedFindings")
            .EnumerateArray()
            .Where(finding => finding.GetProperty("category").GetString() == "sync-ef-query")
            .ToArray();

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(queryFindings);
    }

    /// <summary>
    /// Ensures an explicitly captured baseline passes unchanged and fails after
    /// the finding is removed without refreshing the baseline.
    /// </summary>
    [Fact]
    public void AuditScript_BaselineLifecycle_DetectsResolvedDebt()
    {
        using var fixture = this.CreateFixture();
        const string relativePath = "DBHelpers/Fixture.cs";
        fixture.WriteSource(relativePath, "public void Save() { context.SaveChanges(); }");

        var update = this.RunAudit(fixture, updateBaseline: true);
        var unchanged = this.RunAudit(fixture, updateBaseline: false);
        fixture.DeleteSource(relativePath);
        var resolved = this.RunAudit(fixture, updateBaseline: false);

        Assert.Equal(0, update.ExitCode);
        Assert.Equal(0, unchanged.ExitCode);
        Assert.NotEqual(0, resolved.ExitCode);
        Assert.Contains(
            "resolved baseline finding",
            resolved.Output,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ensures changing baseline metadata without regenerating the baseline
    /// fails the exact-contract comparison.
    /// </summary>
    [Fact]
    public void AuditScript_ChangedBaselineStage_ReturnsFailure()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "DBHelpers/ActionFixture.cs",
            "public void Save() { context.SaveChanges(); }");
        var update = this.RunAudit(fixture, updateBaseline: true);
        var baseline = File.ReadAllText(fixture.BaselinePath);
        Assert.Contains("\"stage\": \"DB-4\"", baseline, StringComparison.Ordinal);
        File.WriteAllText(
            fixture.BaselinePath,
            baseline.Replace(
                "\"stage\": \"DB-4\"",
                "\"stage\": \"DB-7\"",
                StringComparison.Ordinal));

        var changed = this.RunAudit(fixture, updateBaseline: false);

        Assert.Equal(0, update.ExitCode);
        Assert.NotEqual(0, changed.ExitCode);
        Assert.Contains(
            "changed baseline finding",
            changed.Output,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ensures tests, output, vendor code, and migration snapshots are excluded.
    /// </summary>
    [Fact]
    public void AuditScript_NonRuntimePaths_AreExcluded()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource("Echoglossian.Tests/Fixture.cs", "context.SaveChanges();");
        fixture.WriteSource("EFCoreSqlite/Migrations/Fixture.cs", "context.SaveChanges();");
        fixture.WriteSource("vendor/Fixture.cs", "context.SaveChanges();");
        fixture.WriteSource("NativeUI/obj/Fixture.cs", "context.SaveChanges();");

        var result = this.RunAudit(fixture, updateBaseline: false);

        Assert.Equal(0, result.ExitCode);
    }

    /// <summary>
    /// Ensures generated findings receive an approved migration stage.
    /// </summary>
    [Fact]
    public void AuditScript_UpdateBaseline_AssignsApprovedStage()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/Helpers/ReferenceTextFixture.cs",
            "ReferenceTextPersistenceHelper.FindReferenceText(config, probe);");

        var result = this.RunAudit(fixture, updateBaseline: true);
        using var document = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var finding = document.RootElement
            .GetProperty("allowedFindings")
            .EnumerateArray()
            .Single();

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("DB-2", finding.GetProperty("stage").GetString());
        Assert.False(string.IsNullOrWhiteSpace(finding.GetProperty("id").GetString()));
    }

    /// <summary>
    /// Ensures removing one repeated synchronous call fails without refreshing
    /// the baseline, even when the remaining call is in the same source file.
    /// </summary>
    [Fact]
    public void AuditScript_RepeatedCallLifecycle_DetectsOneResolvedOccurrence()
    {
        using var fixture = this.CreateFixture();
        const string relativePath = "DBHelpers/RepeatedSaveFixture.cs";
        fixture.WriteSource(
            relativePath,
            "public void Save() { context.SaveChanges(); context.SaveChanges(); }");

        var update = this.RunAudit(fixture, updateBaseline: true);
        using var baseline = JsonDocument.Parse(File.ReadAllText(fixture.BaselinePath));
        var ids = baseline.RootElement
            .GetProperty("allowedFindings")
            .EnumerateArray()
            .Select(finding => finding.GetProperty("id").GetString())
            .ToArray();
        fixture.WriteSource(
            relativePath,
            "public void Save() { context.SaveChanges(); }");
        var resolved = this.RunAudit(fixture, updateBaseline: false);

        Assert.Equal(0, update.ExitCode);
        Assert.Equal(2, ids.Length);
        Assert.Equal(2, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.All(ids, id => Assert.Equal(2, id!.Count(character => character == '|')));
        Assert.All(ids, id => Assert.DoesNotContain("line", id!, StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(0, resolved.ExitCode);
        Assert.Contains(
            "resolved baseline finding",
            resolved.Output,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ensures baseline and Markdown report bytes are identical when generated
    /// by Windows PowerShell and PowerShell 7.
    /// </summary>
    [Fact]
    public void AuditScript_UpdateBaseline_IsByteStableAcrossPowerShellEngines()
    {
        using var fixture = this.CreateFixture();
        fixture.WriteSource(
            "NativeUI/Helpers/Fixture.cs",
            "public void Tick() { context.SaveChanges(); }");

        var windowsPowerShell = this.RunAudit(
            fixture,
            updateBaseline: true,
            shellFileName: "powershell.exe");
        var windowsBaseline = File.ReadAllBytes(fixture.BaselinePath);
        var windowsReport = File.ReadAllBytes(fixture.ReportPath);
        var powerShell7 = this.RunAudit(
            fixture,
            updateBaseline: true,
            shellFileName: "pwsh.exe");

        Assert.Equal(0, windowsPowerShell.ExitCode);
        Assert.Equal(0, powerShell7.ExitCode);
        Assert.Equal(windowsBaseline, File.ReadAllBytes(fixture.BaselinePath));
        Assert.Equal(windowsReport, File.ReadAllBytes(fixture.ReportPath));
    }

    /// <summary>
    ///     Checks that an async coordinated read passes and that a synchronous
    ///     terminal fails even when present in the baseline.
    /// </summary>
    [Fact]
    public void AuditScript_EnforceRejectsBaselineSyncQueryInsideCoordinatorCallback()
    {
        using var fixture = this.CreateFixture();
        const string path = "NativeUI/Helpers/DrawFixture.cs";
        const string asyncRead = """
            private void OnDraw()
            {
                coordinator.TryScheduleRead(key, priority, (database, token) =>
                {
                    var query = database.Rows.Where(row => visibleIds.Contains(row.Id));
                    return query.ToListAsync(token);
                }, publish: null, out _);
            }
            """;

        fixture.WriteSource(path, asyncRead);
        var allowed = this.RunAudit(fixture, updateBaseline: false, enforce: true);
        Assert.Equal(0, allowed.ExitCode);

        fixture.WriteSource(path, asyncRead.Replace(
            "query.ToListAsync(token)",
            "Task.FromResult(query.ToList())",
            StringComparison.Ordinal));
        var baseline = this.RunAudit(fixture, updateBaseline: true);
        Assert.Equal(0, baseline.ExitCode);

        var rejected = this.RunAudit(fixture, updateBaseline: false, enforce: true);
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Contains($"prohibited sync database finding: sync-ef-query|{path}|ToList(", rejected.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Contains(", rejected.Output, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Checks that async startup context creation stays visible and that a
    ///     neighboring synchronous query still fails the gate.
    /// </summary>
    [Fact]
    public void AuditScript_StartupContextIsReviewedButNeighboringSyncQueryFails()
    {
        using var fixture = this.CreateFixture();
        const string path = "Echoglossian.cs";
        const string startup = """
            await using (var context = new EchoglossianDbContext(ConfigDirectory))
            {
                await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
                await context.Rows.ToListAsync(cancellationToken);
            }
            """;

        fixture.WriteSource(path, startup);
        var baseline = this.RunAudit(fixture, updateBaseline: true);
        Assert.Equal(0, baseline.ExitCode);

        var allowed = this.RunAudit(fixture, updateBaseline: false, enforce: true);
        Assert.Equal(0, allowed.ExitCode);
        Assert.Contains("startup-db-context", File.ReadAllText(fixture.ReportPath), StringComparison.Ordinal);

        fixture.WriteSource(path, startup.Replace(
            "await context.Rows.ToListAsync(cancellationToken)",
            "context.Rows.ToList()",
            StringComparison.Ordinal));
        var rejected = this.RunAudit(fixture, updateBaseline: false, enforce: true);
        Assert.NotEqual(0, rejected.ExitCode);
        Assert.Contains($"prohibited sync database finding: sync-ef-query|{path}|ToList(", rejected.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("prohibited sync database finding: startup-db-context", rejected.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates an isolated audit fixture repository.
    /// </summary>
    /// <returns>The isolated audit fixture repository.</returns>
    private AuditFixture CreateFixture()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "EchoglossianSyncDbAuditTests",
            Guid.NewGuid().ToString("N"));
        return new AuditFixture(root);
    }

    /// <summary>
    /// Runs the audit command against an isolated fixture repository.
    /// </summary>
    /// <param name="fixture">The fixture repository to audit.</param>
    /// <param name="updateBaseline">Whether the audit should refresh its baseline.</param>
    /// <param name="shellFileName">The PowerShell executable to run.</param>
    /// <param name="enforce">Whether to run with the CI prohibition policy.</param>
    /// <returns>The process result.</returns>
    private AuditProcessResult RunAudit(
        AuditFixture fixture,
        bool updateBaseline,
        string shellFileName = "powershell.exe",
        bool enforce = false)
    {
        var scriptPath = Path.Combine(
            this.FindRepositoryRoot().FullName,
            "scripts",
            "audit-sync-db-hotpaths.ps1");
        var startInfo = new ProcessStartInfo
        {
            FileName = shellFileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                     "-File", scriptPath,
                     "-RepositoryRoot", fixture.RootPath,
                     "-BaselinePath", fixture.BaselinePath,
                     "-ReportPath", fixture.ReportPath,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (updateBaseline)
        {
            startInfo.ArgumentList.Add("-UpdateBaseline");
        }

        if (enforce)
        {
            startInfo.ArgumentList.Add("-Enforce");
        }

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        var standardOutput = process!.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        Assert.True(process.WaitForExit(30_000), "Audit process timed out.");
        return new AuditProcessResult(
            process.ExitCode,
            standardOutput + Environment.NewLine + standardError);
    }

    /// <summary>
    /// Finds the repository root from the test output directory.
    /// </summary>
    /// <returns>The repository root directory.</returns>
    private DirectoryInfo FindRepositoryRoot()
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

    /// <summary>
    /// Represents the result of an audit process invocation.
    /// </summary>
    /// <param name="ExitCode">The audit process exit code.</param>
    /// <param name="Output">The audit process combined output.</param>
    private sealed record AuditProcessResult(int ExitCode, string Output);

    /// <summary>
    /// Provides an isolated file-system fixture for audit process tests.
    /// </summary>
    private sealed class AuditFixture : IDisposable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="AuditFixture" /> class.
        /// </summary>
        /// <param name="rootPath">The root path for the fixture repository.</param>
        internal AuditFixture(string rootPath)
        {
            this.RootPath = rootPath;
            this.BaselinePath = Path.Combine(rootPath, "baseline.json");
            this.ReportPath = Path.Combine(rootPath, "report.md");
            Directory.CreateDirectory(rootPath);
            File.WriteAllText(this.BaselinePath, "{\"schemaVersion\":1,\"allowedFindings\":[]}");
        }

        /// <summary>
        /// Gets the root path for the fixture repository.
        /// </summary>
        internal string RootPath { get; }

        /// <summary>
        /// Gets the fixture baseline path.
        /// </summary>
        internal string BaselinePath { get; }

        /// <summary>
        /// Gets the fixture report path.
        /// </summary>
        internal string ReportPath { get; }

        /// <summary>
        /// Writes a source file into the fixture repository.
        /// </summary>
        /// <param name="relativePath">The source path relative to the fixture root.</param>
        /// <param name="content">The source content.</param>
        internal void WriteSource(string relativePath, string content)
        {
            var path = Path.Combine(
                this.RootPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        /// <summary>
        /// Deletes a source file from the fixture repository.
        /// </summary>
        /// <param name="relativePath">The source path relative to the fixture root.</param>
        internal void DeleteSource(string relativePath)
        {
            var path = Path.Combine(
                this.RootPath,
                relativePath.Replace('/', Path.DirectorySeparatorChar));
            File.Delete(path);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Directory.Exists(this.RootPath))
            {
                Directory.Delete(this.RootPath, recursive: true);
            }
        }
    }
}
