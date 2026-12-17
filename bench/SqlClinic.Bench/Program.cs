using BenchmarkDotNet.Running;

using SqlClinic.Bench;

// Each planted problem's query against its fix, on the full seed. Start SQL Server and seed it first:
//   docker compose up -d
//   dotnet run --project samples/OrderApi -- seed
//   dotnet run -c Release --project bench/SqlClinic.Bench
// Arguments go to BenchmarkDotNet, so --filter '*PriceList*' runs one problem.
var connectionString = Database.ConnectionString();
await Database.CheckFullSeedAsync(connectionString, Console.Out);
await SameAnswers.CheckAsync(connectionString, Console.Out);

BenchmarkRunner.Run<PlantedProblems>(args: args);
