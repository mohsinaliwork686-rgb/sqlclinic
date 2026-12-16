using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SqlClinic.Report;

/// <summary>A table by schema and name, such as <c>dbo.Customers</c>.</summary>
public sealed record TableName(string Schema, string Name)
{
    public override string ToString() => $"{Schema}.{Name}";
}

/// <summary>A column of a table, as a plan names it.</summary>
public sealed record PlanColumn(TableName Table, string Column);

/// <summary>A column inside a function or a conversion in a predicate, such as <c>OrderDate</c> in <c>DATEPART</c>.</summary>
public sealed record WrappedColumn(string Column, string Function);

/// <summary>
/// An operator that reads a table or an index: a scan, a seek or a lookup, with what SQL Server estimated for it and
/// the predicate it filters rows with as it reads them.
/// </summary>
public sealed record PlanAccess(
    int NodeId,
    string Operation,
    TableName Table,
    string? Index,
    double EstimatedRows,
    double EstimatedExecutions,
    double? TableRows,
    double AverageRowSize,
    string? Predicate,
    IReadOnlyList<string> PredicateColumns,
    IReadOnlyList<WrappedColumn> WrappedColumns,
    IReadOnlyList<string> OutputColumns)
{
    /// <summary>A scan reads the whole table or index, filtering as it goes.</summary>
    public bool IsScan => Operation is "Table Scan" or "Clustered Index Scan" or "Index Scan";

    /// <summary>A key lookup (or a RID lookup on a heap) fetches columns an index didn't have, one row at a time.</summary>
    public bool IsLookup => Operation is "Key Lookup" or "RID Lookup";

    public override string ToString() => Index is null ? $"{Operation} {Table}" : $"{Operation} {Table} ({Index})";
}

/// <summary>An index SQL Server's optimiser wished it had, written into the plan as <c>&lt;MissingIndexes&gt;</c>.</summary>
public sealed record MissingIndexHint(
    TableName Table, double Impact, IReadOnlyList<string> Equality, IReadOnlyList<string> Inequality, IReadOnlyList<string> Include)
{
    /// <summary>The key columns, equality first: the order SQL Server's advice suggests.</summary>
    public IReadOnlyList<string> Keys => [.. Equality, .. Inequality];

    public override string ToString() =>
        Include.Count == 0
            ? $"{Table} ({string.Join(", ", Keys)})"
            : $"{Table} ({string.Join(", ", Keys)}) INCLUDE ({string.Join(", ", Include)})";
}

/// <summary>A parameter and the value the plan was compiled for, such as <c>@status = 'OnHold'</c>.</summary>
public sealed record CompiledParameter(string Name, string? DataType, string? CompiledValue);

/// <summary>A conversion SQL Server warns about: <c>Seek Plan</c> (it may stop a seek) or <c>Cardinality Estimate</c>.</summary>
public sealed record ConvertWarning(string Issue, string Expression);

/// <summary>
/// What a showplan says, read for the things that make a query slow: scans and their predicates, key lookups,
/// functions and conversions around columns, SQL Server's own missing-index hints, and the values the plan was
/// compiled for. Read from the estimated plans Query Store keeps, so there are estimates here and no actual counts.
/// </summary>
public sealed partial record ShowPlan(
    string? OptimizationLevel,
    double EstimatedRows,
    double EstimatedCost,
    IReadOnlyList<PlanAccess> Accesses,
    IReadOnlyList<MissingIndexHint> MissingIndexes,
    IReadOnlyList<ConvertWarning> ConvertWarnings,
    IReadOnlyList<CompiledParameter> Parameters,
    IReadOnlyList<PlanColumn> Output,
    double OutputRowSize)
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    /// <summary>A plan's trivial when there was only one sensible way to run it, and the optimiser skipped the rest.</summary>
    public bool IsTrivial => OptimizationLevel == "TRIVIAL";

    /// <summary>The compiled values in one line, such as <c>@status = 'OnHold'</c>.</summary>
    public string CompiledFor => string.Join(", ", Parameters.Where(p => p.CompiledValue is not null).Select(p => $"{p.Name} = {p.CompiledValue}"));

    public static ShowPlan Parse(string planXml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planXml);
        var document = XDocument.Parse(planXml);
        var statement = document.Descendants(Ns + "StmtSimple").FirstOrDefault(s => s.Element(Ns + "QueryPlan") is not null);
        var queryPlan = statement?.Element(Ns + "QueryPlan");
        var root = queryPlan?.Element(Ns + "RelOp");

        return new ShowPlan(
            OptimizationLevel: (string?)statement?.Attribute("StatementOptmLevel"),
            EstimatedRows: Number(statement?.Attribute("StatementEstRows")),
            EstimatedCost: Number(statement?.Attribute("StatementSubTreeCost")),
            Accesses: [.. document.Descendants(Ns + "RelOp").Select(ReadAccess).OfType<PlanAccess>()],
            MissingIndexes: [.. document.Descendants(Ns + "MissingIndexGroup").SelectMany(ReadMissingIndexes)],
            ConvertWarnings:
            [
                .. document.Descendants(Ns + "PlanAffectingConvert")
                    .Select(w => new ConvertWarning((string?)w.Attribute("ConvertIssue") ?? "", Readable((string?)w.Attribute("Expression")) ?? "")),
            ],
            Parameters:
            [
                .. (queryPlan?.Element(Ns + "ParameterList")?.Elements(Ns + "ColumnReference") ?? [])
                    .Select(p => new CompiledParameter(
                        (string?)p.Attribute("Column") ?? "",
                        (string?)p.Attribute("ParameterDataType"),
                        (string?)p.Attribute("ParameterCompiledValue")))
                    .OrderBy(p => p.Name, StringComparer.Ordinal),
            ],
            Output: [.. Columns(root?.Element(Ns + "OutputList"))],
            OutputRowSize: Number(root?.Attribute("AvgRowSize")));
    }

    private static PlanAccess? ReadAccess(XElement relOp)
    {
        var read = relOp.Element(Ns + "IndexScan") ?? relOp.Element(Ns + "TableScan");
        var target = read?.Element(Ns + "Object");
        if (read is null || target?.Attribute("Table") is null)
        {
            return null;
        }

        var physical = (string?)relOp.Attribute("PhysicalOp") ?? "";
        var lookup = (string?)read.Attribute("Lookup") is "1" or "true";
        var operation = lookup && physical != "RID Lookup" ? "Key Lookup" : physical;

        // The residual predicate is on the scan itself, or on a Filter straight above it when it couldn't be pushed down.
        var predicates = new List<XElement>();
        if (read.Element(Ns + "Predicate")?.Element(Ns + "ScalarOperator") is { } own)
        {
            predicates.Add(own);
        }

        if (relOp.Parent is { } parent && parent.Name == Ns + "Filter"
            && parent.Element(Ns + "Predicate")?.Element(Ns + "ScalarOperator") is { } filter)
        {
            predicates.Add(filter);
        }

        var bare = new List<string>();
        var wrapped = new List<WrappedColumn>();
        foreach (var predicate in predicates)
        {
            Walk(predicate, function: null, bare, wrapped);
        }

        var table = new TableName(Unquote((string?)target.Attribute("Schema")), Unquote((string?)target.Attribute("Table")));
        return new PlanAccess(
            NodeId: (int)Number(relOp.Attribute("NodeId")),
            Operation: operation,
            Table: table,
            Index: target.Attribute("Index") is { } index ? Unquote(index.Value) : null,
            EstimatedRows: Number(relOp.Attribute("EstimateRows")),
            EstimatedExecutions: 1 + Number(relOp.Attribute("EstimateRebinds")) + Number(relOp.Attribute("EstimateRewinds")),
            TableRows: relOp.Attribute("TableCardinality") is { } rows ? Number(rows) : null,
            AverageRowSize: Number(relOp.Attribute("AvgRowSize")),
            Predicate: predicates.Count == 0 ? null : string.Join(" AND ", predicates.Select(p => Readable((string?)p.Attribute("ScalarString")))),
            PredicateColumns: [.. bare.Distinct(StringComparer.OrdinalIgnoreCase)],
            WrappedColumns: [.. wrapped.Distinct()],
            OutputColumns: [.. Columns(relOp.Element(Ns + "OutputList")).Where(c => c.Table == table).Select(c => c.Column)]);
    }

    /// <summary>
    /// Sorts the columns in a predicate into those compared as they are, which an index can seek on, and those inside a
    /// function or a conversion, which it can't. Parameters and the optimiser's own expressions have no table and are
    /// left out, so <c>CONVERT_IMPLICIT</c> on a parameter or on a count doesn't count.
    /// </summary>
    private static void Walk(XElement element, string? function, List<string> bare, List<WrappedColumn> wrapped)
    {
        foreach (var child in element.Elements())
        {
            if (child.Name == Ns + "ColumnReference")
            {
                if (child.Attribute("Table") is not null)
                {
                    var column = Unquote((string?)child.Attribute("Column"));
                    if (function is null)
                    {
                        bare.Add(column);
                    }
                    else
                    {
                        wrapped.Add(new WrappedColumn(column, function));
                    }
                }

                continue;
            }

            Walk(child, function ?? FunctionName(child), bare, wrapped);
        }
    }

    private static string? FunctionName(XElement element) => element.Name.LocalName switch
    {
        // LIKE is a comparison, and a prefix LIKE can seek; everything else intrinsic is a function of the column.
        "Intrinsic" when (string?)element.Attribute("FunctionName") is { } name && name != "like" => name.ToUpperInvariant(),
        "Convert" => (string?)element.Attribute("Implicit") is "1" or "true" ? "CONVERT_IMPLICIT" : "CONVERT",
        "UserDefinedFunction" => (string?)element.Attribute("FunctionName") ?? "a function",
        "Arithmetic" => "arithmetic",
        _ => null,
    };

    private static IEnumerable<MissingIndexHint> ReadMissingIndexes(XElement group)
    {
        var impact = Number(group.Attribute("Impact"));
        foreach (var index in group.Elements(Ns + "MissingIndex"))
        {
            IReadOnlyList<string> Usage(string usage) =>
            [
                .. index.Elements(Ns + "ColumnGroup")
                    .Where(g => (string?)g.Attribute("Usage") == usage)
                    .SelectMany(g => g.Elements(Ns + "Column"))
                    .Select(c => Unquote((string?)c.Attribute("Name"))),
            ];

            yield return new MissingIndexHint(
                new TableName(Unquote((string?)index.Attribute("Schema")), Unquote((string?)index.Attribute("Table"))),
                impact, Usage("EQUALITY"), Usage("INEQUALITY"), Usage("INCLUDE"));
        }
    }

    private static IEnumerable<PlanColumn> Columns(XElement? outputList) =>
        (outputList?.Elements(Ns + "ColumnReference") ?? [])
            .Where(c => c.Attribute("Table") is not null)
            .Select(c => new PlanColumn(
                new TableName(Unquote((string?)c.Attribute("Schema")), Unquote((string?)c.Attribute("Table"))),
                Unquote((string?)c.Attribute("Column"))));

    private static double Number(XAttribute? attribute) =>
        attribute is not null && double.TryParse(attribute.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static string Unquote(string? name) => name?.Trim('[', ']') ?? "";

    /// <summary>
    /// Shortens the four-part names SQL Server writes into a predicate, <c>[Orders].[dbo].[Orders].[Status] as
    /// [o].[Status]</c>, to the alias and column the query used, <c>[o].[Status]</c>, or to schema, table and column
    /// when there's no alias.
    /// </summary>
    internal static string? Readable(string? expression) =>
        expression is null ? null : DatabasePrefix().Replace(AliasedColumn().Replace(expression, "$1"), "$1");

    [GeneratedRegex(@"\[[^\]]*\]\.\[[^\]]*\]\.\[[^\]]*\]\.\[[^\]]*\] as (\[[^\]]*\]\.\[[^\]]*\])")]
    private static partial Regex AliasedColumn();

    [GeneratedRegex(@"\[[^\]]*\]\.(\[[^\]]*\]\.\[[^\]]*\]\.\[[^\]]*\])")]
    private static partial Regex DatabasePrefix();
}
