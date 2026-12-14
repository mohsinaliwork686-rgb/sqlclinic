using Microsoft.EntityFrameworkCore;

using OrderApi.Data;
using OrderApi.Problems;
using OrderApi.Seeding;

var builder = WebApplication.CreateBuilder(args);
var connectionString = OrderDatabase.ConnectionString(builder.Configuration);

// `dotnet run --project samples/OrderApi -- seed [--small]` recreates the database, loads it and exits.
if (args is ["seed", .. var seedArgs])
{
    var size = seedArgs.Contains("--small") ? SeedSize.Small : SeedSize.Full;
    await Seeder.RunAsync(connectionString, size, Console.Out);
    return;
}

builder.Services.AddDbContext<OrderDb>(options => options.UseSqlServer(connectionString));

var app = builder.Build();

app.MapGet("/", () => "OrderApi, the sqlclinic sample. Its five planted problems are in docs/problems.");
app.MapProblems();

app.Run();

/// <summary>For WebApplicationFactory in the tests.</summary>
public partial class Program;
