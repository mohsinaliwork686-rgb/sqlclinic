using Microsoft.Data.SqlClient;

using SqlClinic.EfCore;
using SqlClinic.QueryStore;

namespace SqlClinic.Report;

/// <summary>
/// Builds the report: Query Store's top queries and their plans, read for the operators that matter, plans that
/// depend on the value, and the N+1 detector's findings, each with its evidence and a suggested fix.
/// </summary>
public sealed class ClinicReporter(string connectionString, ReportOptions? options = null)
{
    public ReportOptions Options { get; } = options ?? new ReportOptions();

    /// <summary>
    /// Flushes Query Store, reads its top queries, their plans and the schema, and puts them together with the scopes
    /// the N+1 detector has seen. Read-only apart from the flush.
    /// </summary>
    public async Task<ClinicReport> BuildAsync(IEnumerable<ScopeReport>? scopes = null, CancellationToken cancellationToken = default)
    {
        var reader = new QueryStoreReader(connectionString);
        await reader.FlushAsync(cancellationToken);
        var schema = await DatabaseSchema.ReadAsync(connectionString, cancellationToken);

        // Twice as many as asked for, because queries on system views (the report's own, for one) are left out below.
        var top = await reader.TopQueriesAsync(Options.RankBy, Options.TopQueries * 2, Options.Since, cancellationToken: cancellationToken);
        var queries = new List<(QueryStoreQuery, IReadOnlyList<QueryStorePlan>)>();
        foreach (var query in top)
        {
            queries.Add((query, await reader.PlansAsync(query.QueryId, cancellationToken)));
        }

        var builder = new SqlConnectionStringBuilder(connectionString);
        return Assemble(builder.DataSource, builder.InitialCatalog, DateTimeOffset.UtcNow, schema, queries, [.. scopes ?? []], Options);
    }

    /// <summary>Puts a report together from what's been read. Separate from the reading, so it can be tested without a database.</summary>
    public static ClinicReport Assemble(
        string server, string database, DateTimeOffset at, DatabaseSchema schema,
        IReadOnlyList<(QueryStoreQuery Query, IReadOnlyList<QueryStorePlan> Plans)> queries, IReadOnlyList<ScopeReport> scopes,
        ReportOptions? options = null)
    {
        options ??= new ReportOptions();
        var findings = new List<Finding>();
        var examined = new List<ExaminedQuery>();
        foreach (var (query, plans) in queries)
        {
            var read = Diagnosis.Read(plans);
            if (!read.Any(p => p.Plan.Accesses.Any(a => schema.Find(a.Table) is not null)))
            {
                continue; // nothing but system views and constants
            }

            if (examined.Count == options.TopQueries)
            {
                break;
            }

            var found = Diagnosis.Examine(query, plans, schema, options);
            findings.AddRange(found);
            examined.Add(new ExaminedQuery(
                query.QueryId,
                Text.Statement(query.Text),
                query.Executions,
                query.AverageLogicalReads,
                query.AverageDurationMs,
                plans.Count,
                [.. read.SelectMany(p => p.Plan.Accesses).Select(a => a.ToString()).Distinct()],
                found.Count > 0 ? [] : Notes(read, schema)));
        }

        findings.AddRange(NPlusOne(scopes, [.. queries.Where(q => examined.Any(e => e.QueryId == q.Query.QueryId))]));
        var ordered = findings
            .OrderByDescending(f => f.TotalLogicalReads)
            .ThenBy(f => f.Kind)
            .ThenBy(f => f.Title, StringComparer.Ordinal)
            .ToList();
        return new ClinicReport(at, server, database, options.RankBy, scopes.Count, ordered, examined);
    }

    /// <summary>
    /// SQL Server's hints on a query with no finding. Each one names a column that already leads an index (or it would
    /// have been a finding), so it's about covering the query: worth knowing, not a problem the plan shows.
    /// </summary>
    private static List<string> Notes(List<Diagnosis.ReadPlan> plans, DatabaseSchema schema) =>
    [
        .. plans.SelectMany(p => p.Plan.MissingIndexes).DistinctBy(h => h.ToString()).Select(h =>
        {
            var leading = h.Keys.Count > 0 ? schema.Find(h.Table)?.IndexStartingWith(h.Keys[0]) : null;
            var why = leading is null ? "" : $" {leading.Name} already starts with {h.Keys[0]}, so it's about covering the query.";
            return $"SQL Server's plan suggests an index on {h}, estimated {Text.Count(h.Impact)}% cheaper.{why}";
        }),
    ];

    /// <summary>The detector's findings, one per SQL shape, with Query Store's numbers for that shape when it has them.</summary>
    internal static IEnumerable<Finding> NPlusOne(
        IReadOnlyList<ScopeReport> scopes, IReadOnlyList<(QueryStoreQuery Query, IReadOnlyList<QueryStorePlan> Plans)> queries)
    {
        foreach (var shape in scopes.SelectMany(s => s.Findings).GroupBy(f => f.Shape, StringComparer.Ordinal))
        {
            var names = shape.Select(f => f.Scope).Distinct(StringComparer.Ordinal).ToList();
            var counts = shape.Select(f => f.Count).ToList();
            var requests = scopes.Where(s => names.Contains(s.Name, StringComparer.Ordinal)).ToList();
            var flagged = requests.Where(s => s.Findings.Any(f => f.Shape == shape.Key)).ToList();
            var commands = flagged.Select(s => s.Commands).ToList();
            var where = Text.List(names);
            var (match, plans) = queries.FirstOrDefault(q => SqlShape.Normalise(Text.Statement(q.Query.Text)) == shape.Key);

            var evidence = new List<string>
            {
                $"N+1 detector: {Text.Count(flagged.Count)} of {Text.Count(requests.Count)} scopes for {where} had it, " +
                $"{Range(commands)} commands each, {Range(counts)} of them this one.",
            };
            if (match is not null)
            {
                evidence.Add($"Query Store: query {match.QueryId} ran {Text.Count(match.Executions)} times, " +
                    $"{Text.Count(match.AverageLogicalReads)} logical reads and {Text.Ms(match.AverageDurationMs)} ms each: cheap alone, " +
                    "costly in number.");
            }

            var accesses = Diagnosis.Read(plans ?? []).SelectMany(p => p.Plan.Accesses).ToList();
            if (accesses.Count > 0 && !accesses.Any(a => a.IsScan))
            {
                evidence.Add($"Its plan isn't the problem: every run seeks ({Text.List(accesses.Select(a => a.ToString()).Distinct())}). " +
                    "The count is, and only the commands show it.");
            }

            yield return new Finding(
                FindingKind.NPlusOne,
                $"N+1 queries in {where}",
                $"{where} sent the same query {Range(counts)} times in one scope, with only its parameters changing. Each " +
                "one is cheap; together they're a round trip per row where one or two would do.",
                evidence,
                "Load the rows with the query that found their parents: `.Include(...)` for one query with a join, " +
                "`.AsSplitQuery()` for two, or a projection with `.Select(...)` straight into the response. Or collect the " +
                "keys and load the rows in one query with `WHERE ... IN (...)`.")
            {
                FixCode = "var parents = await query.Include(p => p.Children).ToListAsync();                  // one round trip\n" +
                    "var parents = await query.Include(p => p.Children).AsSplitQuery().ToListAsync();   // two",
                FixLanguage = "csharp",
                Sql = shape.First().SampleSql,
                QueryId = match?.QueryId,
                Scopes = names,
                TotalLogicalReads = match?.TotalLogicalReads ?? 0,
            };
        }
    }

    private static string Range(IReadOnlyCollection<int> values) =>
        values.Min() == values.Max() ? Text.Count(values.Min()) : $"{Text.Count(values.Min())} to {Text.Count(values.Max())}";
}
