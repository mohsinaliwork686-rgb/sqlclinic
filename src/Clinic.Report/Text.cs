using System.Globalization;
using System.Text;

namespace SqlClinic.Report;

/// <summary>Numbers and SQL as the report writes them, the same on every machine.</summary>
internal static class Text
{
    public static string Count(double value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Ms(double value) => value.ToString(value < 10 ? "N2" : "N1", CultureInfo.InvariantCulture);

    public static string Rows(double value) => Math.Abs(value - 1) < 0.0005 ? "1 row" : $"{Count(value)} rows";

    public static string Runs(long value) => value == 1 ? "1 run" : $"{Count(value)} runs";

    /// <summary>
    /// The statement without the parameter declarations Query Store keeps in front of a parameterised one:
    /// <c>(@p int)SELECT ...</c> becomes <c>SELECT ...</c>.
    /// </summary>
    public static string Statement(string text)
    {
        var trimmed = text.TrimStart();
        if (!trimmed.StartsWith("(@", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var depth = 0;
        for (var i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '(')
            {
                depth++;
            }
            else if (trimmed[i] == ')' && --depth == 0)
            {
                return trimmed[(i + 1)..].TrimStart();
            }
        }

        return trimmed;
    }

    /// <summary>
    /// The statement on one line, cut to a length a list can show. When it's too long, the start and the
    /// <c>WHERE</c> clause are kept, since that's what tells two similar queries apart.
    /// </summary>
    public static string OneLine(string sql, int max = 110)
    {
        var text = Collapse(sql);
        if (text.Length <= max)
        {
            return text;
        }

        var where = text.IndexOf(" WHERE ", StringComparison.OrdinalIgnoreCase);
        if (where < max / 2)
        {
            return Cut(text, max);
        }

        var head = Cut(text[..where], 45);
        return $"{head} {Cut(text[(where + 1)..], max - head.Length - 1)}";
    }

    private static string Cut(string text, int max) =>
        text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 3).TrimEnd(), "...");

    private static string Collapse(string sql)
    {
        var line = new StringBuilder(sql.Length);
        foreach (var c in sql)
        {
            if (char.IsWhiteSpace(c))
            {
                if (line.Length > 0 && line[^1] != ' ')
                {
                    line.Append(' ');
                }
            }
            else
            {
                line.Append(c);
            }
        }

        return line.ToString().Trim();
    }

    public static string List(IEnumerable<string> items) => string.Join(", ", items);
}
