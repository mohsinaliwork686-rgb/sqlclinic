using System.Globalization;
using System.Text;

using SqlClinic.QueryStore;

namespace SqlClinic.Report;

/// <summary>Writes a <see cref="ClinicReport"/> as Markdown: a summary, one section per finding, and what else was looked at.</summary>
public static class MarkdownReport
{
    public static string Write(ClinicReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var md = new StringBuilder();
        var ranking = report.RankedBy switch
        {
            QueryStoreRanking.TotalDuration => "total duration",
            QueryStoreRanking.TotalCpu => "total CPU",
            _ => "total logical reads",
        };

        md.AppendLine("# sqlclinic report").AppendLine();
        md.Append(CultureInfo.InvariantCulture, $"`{report.Database}` on `{report.Server}`, {report.GeneratedAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC. ")
            .Append(CultureInfo.InvariantCulture, $"The report read the plans of the top {report.Examined.Count} queries in Query Store by {ranking}, ")
            .Append(CultureInfo.InvariantCulture, $"and {Scopes(report.ScopesWatched)} from the N+1 detector.")
            .AppendLine().AppendLine();

        if (report.Findings.Count == 0)
        {
            md.AppendLine("**No findings.**").AppendLine();
        }
        else
        {
            md.Append(CultureInfo.InvariantCulture, $"**{(report.Findings.Count == 1 ? "1 finding" : $"{report.Findings.Count} findings")}**, costliest first:")
                .AppendLine().AppendLine();
            md.AppendLine("| # | Finding | About |").AppendLine("| - | ------- | ----- |");
            for (var i = 0; i < report.Findings.Count; i++)
            {
                var f = report.Findings[i];
                md.Append(CultureInfo.InvariantCulture, $"| {i + 1} | {Cell(f.KindName)} | {Cell(About(f))} |").AppendLine();
            }

            md.AppendLine();
        }

        for (var i = 0; i < report.Findings.Count; i++)
        {
            WriteFinding(md, i + 1, report.Findings[i]);
        }

        WriteExamined(md, report);
        return md.ToString();
    }

    private static void WriteFinding(StringBuilder md, int number, Finding finding)
    {
        md.Append(CultureInfo.InvariantCulture, $"## {number}. {finding.Title}").AppendLine().AppendLine();
        md.Append("**What was seen.** ").AppendLine(finding.Seen).AppendLine();
        md.AppendLine("**Evidence.**").AppendLine();
        foreach (var line in finding.Evidence)
        {
            md.Append("- ").AppendLine(line);
        }

        md.AppendLine();
        if (finding.Sql is not null)
        {
            Code(md, "sql", finding.Sql);
        }

        md.Append("**Suggested fix.** ").AppendLine(finding.Fix).AppendLine();
        if (finding.FixCode is not null)
        {
            Code(md, finding.FixLanguage ?? "", finding.FixCode);
        }
    }

    private static void WriteExamined(StringBuilder md, ClinicReport report)
    {
        if (report.Examined.Count == 0)
        {
            md.AppendLine("## Looked at").AppendLine().AppendLine("Query Store had no queries on user tables to read.");
            return;
        }

        md.AppendLine("## Looked at").AppendLine();
        md.AppendLine("Every query the report read the plans of, in Query Store's order, and what each one's plans do.").AppendLine();
        foreach (var query in report.Examined)
        {
            var numbers = report.Findings
                .Select((f, i) => (f, Number: i + 1))
                .Where(x => x.f.QueryId == query.QueryId)
                .Select(x => x.Number.ToString(CultureInfo.InvariantCulture))
                .ToList();
            var verdict = numbers.Count == 0 ? "no finding" : $"finding {string.Join(", ", numbers)}";
            md.Append(CultureInfo.InvariantCulture, $"- **Query {query.QueryId}**, {verdict}: {Text.Runs(query.Executions)}, ")
                .Append(CultureInfo.InvariantCulture, $"{Text.Count(query.AverageLogicalReads)} reads and {Text.Ms(query.AverageDurationMs)} ms a run, ")
                .Append(query.Plans == 1 ? "1 plan" : $"{query.Plans.ToString(CultureInfo.InvariantCulture)} plans")
                .Append(query.Operators.Count == 0 ? "." : $"; {Text.List(query.Operators)}.")
                .AppendLine();
            md.Append("  `").Append(Text.OneLine(query.Statement).Replace("`", "'", StringComparison.Ordinal)).AppendLine("`");
            foreach (var note in query.Notes)
            {
                md.Append("  - ").AppendLine(note);
            }
        }
    }

    private static string About(Finding finding)
    {
        var what = finding.Kind == FindingKind.NPlusOne
            ? Text.List(finding.Scopes)
            : finding.Table is null ? "" : finding.Columns.Count == 0 ? finding.Table.ToString() : $"{finding.Table} ({Text.List(finding.Columns)})";
        return finding.QueryId is { } id ? $"{what}, query {id.ToString(CultureInfo.InvariantCulture)}" : what;
    }

    private static string Scopes(int count) => count == 1 ? "1 scope" : $"{Text.Count(count)} scopes";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static void Code(StringBuilder md, string language, string code)
    {
        var fence = code.Contains("```", StringComparison.Ordinal) ? "````" : "```";
        md.Append(fence).AppendLine(language).AppendLine(code.TrimEnd()).AppendLine(fence).AppendLine();
    }
}
