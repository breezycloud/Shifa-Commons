using System.Reflection;
using DbUp;
using DbUp.Engine;
using DbUp.Engine.Output;
using DbUp.Helpers;

namespace HealthMarket.Migrations;

/// <summary>
/// Applies embedded SQL scripts with DbUp, one transaction per script:
/// <list type="number">
/// <item><c>Scripts/Schema</c>: journaled, run once, in name order (schema + reference data).</item>
/// <item><c>Scripts/Seed</c>: journaled, fictional sample data, only when <c>sampleData</c> is true.</item>
/// <item><c>Scripts/Always</c>: idempotent, run every time (partition upkeep, optional extensions).</item>
/// </list>
/// </summary>
public static class MigrationRunner
{
    private static readonly Assembly Scripts = typeof(MigrationRunner).Assembly;

    public static void Run(string connectionString, bool sampleData, IUpgradeLog? log = null)
    {
        log ??= new ConsoleUpgradeLog();
        EnsureDatabase.For.PostgresqlDatabase(connectionString, log);

        Upgrade(connectionString, ".Scripts.Schema.", journaled: true, log);
        if (sampleData) Upgrade(connectionString, ".Scripts.Seed.", journaled: true, log);
        Upgrade(connectionString, ".Scripts.Always.", journaled: false, log);
    }

    private static void Upgrade(string connectionString, string folder, bool journaled, IUpgradeLog log)
    {
        var builder = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(Scripts, name => name.Contains(folder, StringComparison.Ordinal))
            .WithTransactionPerScript()
            .WithVariablesDisabled()   // dollar-quoted PL/pgSQL bodies look like $variables$
            .LogTo(log);
        if (!journaled) builder = builder.JournalTo(new NullJournal());

        DatabaseUpgradeResult result = builder.Build().PerformUpgrade();
        if (!result.Successful)
            throw new InvalidOperationException($"Migration failed in {result.ErrorScript?.Name}: {result.Error.Message}", result.Error);
    }
}
