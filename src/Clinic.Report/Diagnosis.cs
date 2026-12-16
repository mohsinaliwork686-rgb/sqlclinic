using SqlClinic.QueryStore;

namespace SqlClinic.Report;

/// <summary>
/// The report's rules for one query: its Query Store totals, every plan it has used, and the schema. Each rule reads
/// something that follows from the data's shape (a scan of a big table for a few rows, a function around a column,
/// reads that range with the value, a large column in a list) rather than a cost estimate, which moves with the data.
/// </summary>
public static class Diagnosis
{
    /// <summary>A plan Query Store kept, with its runtime numbers, read.</summary>
    internal sealed record ReadPlan(QueryStorePlan Stats, ShowPlan Plan);

    public static IReadOnlyList<Finding> Examine(
        QueryStoreQuery query, IReadOnlyList<QueryStorePlan> plans, DatabaseSchema schema, ReportOptions? options = null)
    {
        options ??= new ReportOptions();
        var read = Read(plans);
        var statement = Text.Statement(query.Text);

        var findings = new List<Finding>();
        findings.AddRange(MissingIndexes(query, read, schema, options));
        findings.AddRange(FunctionsOnColumns(query, read, schema, options));
        if (ValueDependent(query, read, schema, options) is { } valueDependent)
        {
            findings.Add(valueDependent);
        }

        findings.AddRange(LargeColumnsInLists(query, read, schema, options));
        return [.. findings.Select(f => f with { QueryId = query.QueryId, Sql = statement, TotalLogicalReads = query.TotalLogicalReads })];
    }

    internal static List<ReadPlan> Read(IReadOnlyList<QueryStorePlan> plans) =>
        [.. plans.Where(p => !string.IsNullOrWhiteSpace(p.PlanXml)).Select(p => new ReadPlan(p, ShowPlan.Parse(p.PlanXml)))];

    /// <summary>
    /// A scan of a big table that keeps a few rows, filtering on a column no index starts with; or SQL Server's own
    /// missing-index hint for a column no index starts with. A hint for a column that already leads an index is about
    /// covering the query, and is left to the notes.
    /// </summary>
    private static IEnumerable<Finding> MissingIndexes(QueryStoreQuery query, List<ReadPlan> plans, DatabaseSchema schema, ReportOptions options)
    {
        var scans =
            from p in plans
            from a in p.Plan.Accesses
            where a.IsScan && a.Predicate is not null
            let table = schema.Find(a.Table)
            where table is not null
            let rows = a.TableRows ?? table.Rows
            where rows >= options.BigTableRows && a.EstimatedRows <= rows * options.FewRowsShare
            let unindexed = a.PredicateColumns.Where(c => table.IndexStartingWith(c) is null).ToList()
            where unindexed.Count > 0
            select (Plan: p, Access: a, Table: table, Rows: rows, Columns: unindexed);

        var hints =
            from p in plans
            from h in p.Plan.MissingIndexes
            let table = schema.Find(h.Table)
            where table is not null && h.Keys.Count > 0 && table.IndexStartingWith(h.Keys[0]) is null
            select (Plan: p, Hint: h, Table: table);

        var scanList = scans.ToList();
        var hintList = hints.ToList();
        foreach (var table in scanList.Select(s => s.Table).Concat(hintList.Select(h => h.Table)).Distinct())
        {
            var tableScans = scanList.Where(s => s.Table == table).ToList();
            var tableHints = hintList.Where(h => h.Table == table).ToList();
            var best = tableHints.Count == 0 ? null : tableHints.MaxBy(h => h.Hint.Impact).Hint;
            var keys = best?.Keys.ToList() ?? [];
            foreach (var column in tableScans.SelectMany(s => s.Columns))
            {
                if (!keys.Contains(column, StringComparer.OrdinalIgnoreCase))
                {
                    keys.Add(column);
                }
            }

            var evidence = new List<string>();
            string seen;
            if (tableScans.Count > 0)
            {
                var (plan, access, _, rows, columns) = tableScans[0];
                seen = $"Every run scans {table.Name}: a {access.Operation} of {access.Index ?? table.Name.Name} reads all " +
                    $"{Text.Count(rows)} rows to keep about {Text.Count(access.EstimatedRows)}, filtering on {Text.List(columns)}. " +
                    $"No index on {table.Name} starts with {Text.List(columns)}, so there's nothing to seek on.";
                evidence.Add($"Plan: {access} with the predicate `{access.Predicate}`, an estimated {Text.Count(access.EstimatedRows)} of {Text.Count(rows)} rows kept.");
                if (plan.Plan.IsTrivial && plan.Plan.MissingIndexes.Count == 0)
                {
                    evidence.Add("The plan is trivial (`StatementOptmLevel=\"TRIVIAL\"`). SQL Server skips its missing-index check for " +
                        "trivial plans, so the plan has no hint of its own: the scan and its predicate are the evidence.");
                }
            }
            else
            {
                seen = $"SQL Server's optimiser wrote into the plan that an index on {best} would make the query about " +
                    $"{Text.Count(best!.Impact)}% cheaper, and no index on {table.Name} starts with {best.Keys[0]}.";
            }

            evidence.Add(QueryStoreLine(query));
            evidence.Add($"Indexes on {table.Name}: {Text.List(table.Indexes.Select(i => i.ToString()))}. None starts with {keys[0]}.");
            evidence.AddRange(tableHints.Select(h => h.Hint).DistinctBy(h => h.ToString()).Select(h =>
                $"SQL Server's own hint in the plan: an index on {h}, estimated {Text.Count(h.Impact)}% cheaper."));

            var include = best is { Include.Count: > 0 } ? $" INCLUDE ({Text.List(best.Include)})" : "";
            yield return new Finding(
                FindingKind.MissingIndex,
                $"Missing index on {table.Name} ({Text.List(keys)})",
                seen,
                evidence,
                $"Index {Text.List(keys)} on {table.Name}, so the query seeks to the rows it wants. If the values are unique, " +
                "make the index unique too: it tells the optimiser at most one row can match. In EF Core that's a `HasIndex` " +
                "in the model and a migration.")
            {
                FixCode = $"CREATE INDEX IX_{table.Name.Name}_{string.Join("_", keys)} ON {table.Name} ({Text.List(keys)}){include};",
                FixLanguage = "sql",
                Table = table.Name,
                Columns = keys,
            };
        }
    }

    /// <summary>A scan of a big table whose filter wraps a column in a function or a conversion.</summary>
    private static IEnumerable<Finding> FunctionsOnColumns(QueryStoreQuery query, List<ReadPlan> plans, DatabaseSchema schema, ReportOptions options)
    {
        var wrapped =
            from p in plans
            from a in p.Plan.Accesses
            where a.IsScan && a.WrappedColumns.Count > 0
            let table = schema.Find(a.Table)
            where table is not null
            let rows = a.TableRows ?? table.Rows
            where rows >= options.BigTableRows
            from w in a.WrappedColumns
            select (Plan: p, Access: a, Table: table, Rows: rows, Wrapped: w);

        foreach (var group in wrapped.GroupBy(w => (w.Table, Column: w.Wrapped.Column.ToUpperInvariant())))
        {
            var (plan, access, table, rows, first) = group.First();
            var column = first.Column;
            var functions = group.Select(g => g.Wrapped.Function).Distinct().ToList();
            var function = string.Join(" and ", functions);
            var index = table.IndexStartingWith(column);
            var type = table.Column(column)?.Type;

            var seen = $"The filter wraps {column} in {function}, so SQL Server can't seek on it: it reads all {Text.Count(rows)} " +
                $"rows of {access.Index ?? table.Name.Name} and works out {function} for each one. " +
                (index is not null
                    ? $"{index.Name} starts with {column}, but an index is sorted by the column's values, not by {function} of them."
                    : $"No index starts with {column} either.");

            var evidence = new List<string>
            {
                $"Plan: {access} with the predicate `{access.Predicate}`, every row read to keep an estimated {Text.Count(access.EstimatedRows)}.",
            };
            evidence.AddRange(plan.Plan.ConvertWarnings.Where(w => w.Issue == "Seek Plan").Select(w =>
                $"SQL Server's own warning in the plan: the conversion in `{w.Expression}` may stop it from seeking."));
            evidence.Add(QueryStoreLine(query));

            var (fix, code, language) = FixFor(functions, column, type, index);
            yield return new Finding(FindingKind.FunctionOnColumn, $"{function} on {table.Name}.{column} stops a seek", seen, evidence, fix)
            {
                FixCode = code,
                FixLanguage = language,
                Table = table.Name,
                Columns = [column],
            };
        }
    }

    private static (string Fix, string? Code, string? Language) FixFor(IReadOnlyList<string> functions, string column, string? type, IndexInfo? index)
    {
        var seek = index is null ? "With an index on it, that seeks" : $"That seeks into {index.Name}";
        if (functions.All(f => f is "DATEPART" or "YEAR" or "MONTH" or "DAY" or "EOMONTH"))
        {
            return (
                $"Compare {column} itself with a half-open range: from the first moment of the period up to, but not " +
                $"including, the first moment of the next. {seek} and reads only the period, and the last day's late rows " +
                "still count.",
                $"var from = new DateTime(year, month, 1);\nvar to = from.AddMonths(1);\nquery.Where(x => x.{column} >= from && x.{column} < to)",
                "csharp");
        }

        if (functions.All(f => f == "CONVERT_IMPLICIT"))
        {
            return (
                $"Send the value as the column's own type{(type is null ? "" : $", {type}")}, so the one value is converted " +
                "and not every row. In EF Core, map the property as it is in the database (`IsUnicode(false)` and the length " +
                "for a varchar column) so its parameters get that type.",
                null, null);
        }

        if (functions.All(f => f is "UPPER" or "LOWER"))
        {
            return (
                $"Compare {column} as it is. Under a case-insensitive collation, SQL Server's default, `{column} = @value` " +
                "already ignores case.",
                null, null);
        }

        if (functions.All(f => f is "ISNULL" or "COALESCE"))
        {
            return ($"Compare {column} as it is and handle NULL on its own: `({column} = @value OR {column} IS NULL)`.", null, null);
        }

        return (
            $"Rewrite the filter so {column} stands alone on one side of the comparison, with the work done on the value " +
            "instead; or index a computed column for the expression.",
            null, null);
    }

    /// <summary>
    /// One plan whose reads range far wider than the rows it returns, or several plans whose average reads are far
    /// apart: which plan runs, and how well, depends on the value it was compiled for.
    /// </summary>
    private static Finding? ValueDependent(QueryStoreQuery query, List<ReadPlan> plans, DatabaseSchema schema, ReportOptions options)
    {
        var ran = plans.Where(p => p.Stats.Executions > 0).ToList();
        var within = ran.Where(p =>
            p.Stats.MaxLogicalReads >= options.ValueDependentMinReads
            && Ratio(p.Stats.MaxLogicalReads, p.Stats.MinLogicalReads) >= options.ValueDependentRatio * Ratio(p.Stats.MaxRows, p.Stats.MinRows)).ToList();

        var costliest = ran.MaxBy(p => p.Stats.AverageLogicalReads);
        var cheapest = ran.MinBy(p => p.Stats.AverageLogicalReads);
        var across = ran.Count > 1
            && costliest!.Stats.AverageLogicalReads >= options.ValueDependentMinReads
            && Ratio(costliest.Stats.AverageLogicalReads, cheapest!.Stats.AverageLogicalReads)
                >= options.ValueDependentRatio * Ratio(costliest.Stats.AverageRows, cheapest.Stats.AverageRows);

        if (within.Count == 0 && !across)
        {
            return null;
        }

        var worst = within.MaxBy(p => p.Stats.MaxLogicalReads) ?? costliest!;
        var parameters = worst.Plan.Parameters.Select(p => p.Name).ToList();
        var seen = new List<string>();
        if (within.Count > 0)
        {
            var s = worst.Stats;
            seen.Add($"Query {query.QueryId} ran one plan, compiled for {CompiledFor(worst)}, for {Text.Runs(s.Executions)}. " +
                $"It read between {Text.Count(s.MinLogicalReads)} and {Text.Count(s.MaxLogicalReads)} pages a run while returning " +
                $"{RowRange(s)} each time: what it reads depends on the value, not on what comes back. A plan that suits the " +
                "value it was compiled for is reused for values it doesn't suit.");
        }

        if (across)
        {
            seen.Add($"Query Store has kept {ran.Count} plans for query {query.QueryId}, and they cost very differently: " +
                Text.List(ran.Select(p => $"compiled for {CompiledFor(p)}, {Text.Count(p.Stats.AverageLogicalReads)} reads a run")) +
                ". Which one runs depends on the value it happened to be compiled for after the last restart, deploy or " +
                "statistics update.");
        }

        var evidence = ran.Select(p =>
            $"Plan {p.Stats.PlanId}, compiled for {CompiledFor(p)}: {Operators(p.Plan)}. {Text.Runs(p.Stats.Executions)}, " +
            $"{Text.Count(p.Stats.MinLogicalReads)} to {Text.Count(p.Stats.MaxLogicalReads)} reads (average " +
            $"{Text.Count(p.Stats.AverageLogicalReads)}), {RowRange(p.Stats)} a run.").ToList();
        evidence.Add(QueryStoreLine(query));
        evidence.AddRange(ran.SelectMany(p => p.Plan.MissingIndexes.Select(h => (Plan: p, Hint: h))).DistinctBy(x => x.Hint.ToString()).Select(x =>
            $"SQL Server's own hint in the plan compiled for {CompiledFor(x.Plan)}: an index on {x.Hint}, estimated " +
            $"{Text.Count(x.Hint.Impact)}% cheaper."));

        var lookup = worst.Plan.Accesses.FirstOrDefault(a => a.IsLookup && a.OutputColumns.Count > 0);
        var seekIndex = lookup is null
            ? null
            : worst.Plan.Accesses.FirstOrDefault(a => a.Operation == "Index Seek" && a.Table == lookup.Table && a.Index != lookup.Index);
        var index = seekIndex?.Index is { } name ? schema.Find(lookup!.Table)?.Indexes.FirstOrDefault(i => i.Name == name) : null;

        const string otherwise = "If the index can't change, give each value its own plan (a literal for a handful of known " +
            "values, `OPTION (RECOMPILE)` for a query that runs rarely), or force the plan that's good enough for every value " +
            "in Query Store.";
        var finding = new Finding(
            FindingKind.ValueDependentPlan,
            parameters.Count == 0 ? $"The plan for query {query.QueryId} depends on the value" : $"The plan depends on the value of {Text.List(parameters)}",
            string.Join(" ", seen),
            evidence,
            index is not null
                ? $"Cover the query, so no value needs key lookups: add the columns the key lookup fetches " +
                  $"({Text.List(lookup!.OutputColumns)}) to {index.Name}. The seek then suits every value, rare or common. {otherwise}"
                : $"Find what makes the plan suit one value and not another; usually it's key lookups, or a seek chosen for a " +
                  $"value that matches a few rows. {otherwise}")
        {
            Table = lookup?.Table ?? worst.Plan.Accesses.FirstOrDefault()?.Table,
            Columns = parameters,
        };

        if (index is not null)
        {
            var include = index.Included.Concat(lookup!.OutputColumns).Distinct(StringComparer.OrdinalIgnoreCase);
            finding = finding with
            {
                FixCode = $"CREATE INDEX {index.Name} ON {lookup.Table} ({Text.List(index.Keys)}) INCLUDE ({Text.List(include)})\n    WITH (DROP_EXISTING = ON);",
                FixLanguage = "sql",
            };
        }

        return finding;
    }

    /// <summary>A large-value column, such as <c>nvarchar(max)</c>, in what a query returns, for many rows a run.</summary>
    private static IEnumerable<Finding> LargeColumnsInLists(QueryStoreQuery query, List<ReadPlan> plans, DatabaseSchema schema, ReportOptions options)
    {
        var large =
            from p in plans
            where p.Stats.AverageRows >= options.ListRows
            from c in p.Plan.Output
            let table = schema.Find(c.Table)
            let column = table?.Column(c.Column)
            where column is { IsLarge: true }
            select (Plan: p, Table: table, Column: column);

        foreach (var group in large.GroupBy(l => l.Table))
        {
            var (plan, table, _) = group.First();
            var columns = group.Select(g => g.Column).DistinctBy(c => c.Name).ToList();
            var names = Text.List(columns.Select(c => $"{c.Name} ({c.Type})"));
            var output = plan.Plan.Output.Where(c => c.Table == table.Name).Select(c => c.Column).Distinct().ToList();
            var kept = output.Where(c => !columns.Any(l => string.Equals(l.Name, c, StringComparison.OrdinalIgnoreCase))).ToList();
            var perRun = plan.Stats.AverageRows * plan.Plan.OutputRowSize / 1024;

            yield return new Finding(
                FindingKind.LargeColumnInList,
                $"Large column in a list: {table.Name}.{Text.List(columns.Select(c => c.Name))}",
                $"Each run returns about {Text.Rows(plan.Stats.AverageRows)}, each with {names}. The plan estimates " +
                $"{Text.Count(plan.Plan.OutputRowSize)} bytes a row, about {Text.Count(perRun)} KB a run. A list rarely shows a " +
                "long column; if this one doesn't, every run reads it, sends it and throws it away.",
                [
                    $"Selects {output.Count} of the {table.Columns.Count} columns of {table.Name}: {Text.List(output)}.",
                    $"Plan: {Operators(plan.Plan)}.",
                    QueryStoreLine(query) + $" {Text.Rows(plan.Stats.AverageRows)} a run.",
                ],
                "Select only the columns the caller shows, with a projection, and load the long column only where one row " +
                "needs it. The report can't see the caller: if the list does show it, this isn't a problem.")
            {
                FixCode = kept.Count == 0 ? null : $".Select(x => new {{ {Text.List(kept.Select(c => "x." + c))} }})",
                FixLanguage = "csharp",
                Table = table.Name,
                Columns = [.. columns.Select(c => c.Name)],
            };
        }
    }

    internal static string QueryStoreLine(QueryStoreQuery query) =>
        $"Query Store: query {query.QueryId}, {Text.Runs(query.Executions)}, {Text.Count(query.AverageLogicalReads)} logical reads " +
        $"and {Text.Ms(query.AverageDurationMs)} ms a run on average.";

    internal static string Operators(ShowPlan plan) =>
        plan.Accesses.Count == 0
            ? "no table reads"
            : string.Join(", ", plan.Accesses.Select(a =>
                a.IsLookup && a.OutputColumns.Count > 0 ? $"{a} for {Text.List(a.OutputColumns)}" : a.ToString()));

    private static string CompiledFor(ReadPlan plan) =>
        plan.Plan.CompiledFor is { Length: > 0 } values ? values : "its first values";

    private static string RowRange(QueryStorePlan plan) =>
        plan.MinRows == plan.MaxRows ? Text.Rows(plan.MinRows) : $"{Text.Count(plan.MinRows)} to {Text.Rows(plan.MaxRows)}";

    private static double Ratio(double high, double low) => Math.Max(high, 1) / Math.Max(low, 1);
}
