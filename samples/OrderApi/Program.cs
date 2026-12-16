using Microsoft.EntityFrameworkCore;

using OrderApi.Clinic;
using OrderApi.Data;
using OrderApi.Problems;
using OrderApi.Seeding;

using SqlClinic.EfCore;
using SqlClinic.Report;

var builder = WebApplication.CreateBuilder(args);

// `dotnet run --project samples/OrderApi -- seed [--small]` recreates the database, loads it and exits.
if (args is ["seed", .. var seedArgs])
{
    var size = seedArgs.Contains("--small") ? SeedSize.Small : SeedSize.Full;
    await Seeder.RunAsync(OrderDatabase.ConnectionString(builder.Configuration), size, Console.Out);
    return;
}

// `dotnet run --project samples/OrderApi -- report [--out file.md]` runs every endpoint against the API on a free
// local port, then writes the clinic's report.
var reporting = args is ["report", ..];
if (reporting)
{
    builder.WebHost.UseUrls("http://127.0.0.1:0");
}

// The clinic's N+1 detector watches every request and logs a warning for a query that repeats.
builder.Services.AddNPlusOneDetector();

// Read when the first context is made, so the configuration is final (the tests point it at their own server).
builder.Services.AddDbContext<OrderDb>((services, options) => options
    .UseSqlServer(OrderDatabase.ConnectionString(services.GetRequiredService<IConfiguration>()))
    .UseNPlusOneDetector(services));

var app = builder.Build();

app.UseNPlusOneDetector();

app.MapGet("/", () => "OrderApi, the sqlclinic sample. Its five planted problems are in docs/problems.");
app.MapProblems();

// What the detector has seen lately, newest first.
app.MapGet("/clinic/n-plus-one", (NPlusOneDetector detector) => detector.RecentFindings.Reverse());

// The clinic's report on what Query Store and the detector have seen so far, as Markdown.
app.MapGet("/clinic/report", async (NPlusOneDetector detector, IConfiguration configuration, CancellationToken ct) =>
{
    var report = await new ClinicReporter(OrderDatabase.ConnectionString(configuration)).BuildAsync(detector.RecentScopes, ct);
    return Results.Text(MarkdownReport.Write(report), "text/markdown; charset=utf-8");
});

if (reporting)
{
    await ReportCommand.RunAsync(app, args[1..], Console.Out);
    return;
}

app.Run();

/// <summary>For WebApplicationFactory in the tests.</summary>
public partial class Program;
