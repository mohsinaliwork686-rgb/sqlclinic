using Microsoft.EntityFrameworkCore;

using OrderApi.Data;
using OrderApi.Problems;
using OrderApi.Seeding;

var builder = WebApplication.CreateBuilder(args);

// `dotnet run --project samples/OrderApi -- seed [--small]` recreates the database, loads it and exits.
if (args is ["seed", .. var seedArgs])
{
    var size = seedArgs.Contains("--small") ? SeedSize.Small : SeedSize.Full;
    await Seeder.RunAsync(OrderDatabase.ConnectionString(builder.Configuration), size, Console.Out);
    return;
}

// Read when the first context is made, so the configuration is final (the tests point it at their own server).
builder.Services.AddDbContext<OrderDb>((services, options) =>
    options.UseSqlServer(OrderDatabase.ConnectionString(services.GetRequiredService<IConfiguration>())));

var app = builder.Build();

app.MapGet("/", () => "OrderApi, the sqlclinic sample. Its five planted problems are in docs/problems.");
app.MapProblems();

app.Run();

/// <summary>For WebApplicationFactory in the tests.</summary>
public partial class Program;
