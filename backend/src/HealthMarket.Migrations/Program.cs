using HealthMarket.Migrations;

// Usage: dotnet run --project src/HealthMarket.Migrations -- "<connection string>" [--sample-data]
// The connection string can also come from ConnectionStrings__Main.
var connectionString = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__Main");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Pass a connection string or set ConnectionStrings__Main.");
    return 2;
}

try
{
    MigrationRunner.Run(connectionString, sampleData: args.Contains("--sample-data"));
    Console.WriteLine("Database is up to date.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
