using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

using OrderApi.Data;

using SqlClinic.EfCore;
using SqlClinic.Report;

namespace OrderApi.Clinic;

/// <summary>
/// <c>dotnet run --project samples/OrderApi -- report [--out file.md]</c>: empties Query Store, starts the API on a
/// free local port, runs <see cref="Examination"/> against it, and writes the clinic's report on what it saw.
/// </summary>
public static class ReportCommand
{
    public const string DefaultFile = "sqlclinic-report.md";

    public static async Task RunAsync(WebApplication app, IReadOnlyList<string> args, TextWriter log, CancellationToken cancellationToken = default)
    {
        var file = args.SkipWhile(a => a != "--out").Skip(1).FirstOrDefault() ?? DefaultFile;
        var connectionString = OrderDatabase.ConnectionString(app.Configuration);

        var emails = await Examination.SampleEmailsAsync(connectionString, cancellationToken);
        log.WriteLine("Emptying Query Store and the database's plan cache, so the report shows only this run...");
        await Examination.ResetAsync(connectionString, cancellationToken);

        await app.StartAsync(cancellationToken);
        try
        {
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var client = new HttpClient { BaseAddress = new Uri(address) };
            await Examination.RunAsync(client, emails, log, cancellationToken);
        }
        finally
        {
            await app.StopAsync(cancellationToken);
        }

        var detector = app.Services.GetRequiredService<NPlusOneDetector>();
        var report = await new ClinicReporter(connectionString).BuildAsync(detector.RecentScopes, cancellationToken);
        await File.WriteAllTextAsync(file, MarkdownReport.Write(report), cancellationToken);

        log.WriteLine($"Read {report.Examined.Count} queries' plans and {report.ScopesWatched} requests: {report.Findings.Count} findings, in {Path.GetFullPath(file)}.");
        for (var i = 0; i < report.Findings.Count; i++)
        {
            log.WriteLine($"  {i + 1}. {report.Findings[i].Title}");
        }
    }
}
