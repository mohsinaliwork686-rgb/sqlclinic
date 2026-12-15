using System.Text;
using System.Text.RegularExpressions;

namespace SqlClinic.EfCore;

/// <summary>
/// The shape of a SQL command: the same statement whatever its values. Literals become <c>?</c>, parameter names
/// become <c>@?</c>, an <c>IN</c> list of any length becomes <c>IN (...)</c>, and comments and runs of whitespace go.
/// Two commands with the same shape are the same query run twice, which is what an N+1 looks like.
/// </summary>
public static partial class SqlShape
{
    public static string Normalise(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var shape = new StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (c == '-' && next == '-')
            {
                // A line comment, to the end of the line.
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }

                Space(shape);
            }
            else if (c == '/' && next == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                Space(shape);
            }
            else if (c == '\'' || ((c is 'N' or 'n') && next == '\'' && !IsIdentifierChar(Previous(sql, i))))
            {
                // A string literal, N'' or not, with '' as an escaped quote inside.
                i = SkipString(sql, c == '\'' ? i : i + 1);
                shape.Append('?');
            }
            else if (c == '[' || c == '"')
            {
                // A quoted identifier: copied as it is, digits and all.
                var close = c == '[' ? ']' : '"';
                var end = sql.IndexOf(close, i + 1);
                end = end < 0 ? sql.Length - 1 : end;
                shape.Append(sql, i, end - i + 1);
                i = end + 1;
            }
            else if (c == '@' && next == '@')
            {
                // A system function such as @@ROWCOUNT, kept.
                var start = i;
                i += 2;
                while (i < sql.Length && IsIdentifierChar(sql[i]))
                {
                    i++;
                }

                shape.Append(sql, start, i - start);
            }
            else if (c == '@')
            {
                i++;
                while (i < sql.Length && IsIdentifierChar(sql[i]))
                {
                    i++;
                }

                shape.Append("@?");
            }
            else if (char.IsAsciiDigit(c) && !IsIdentifierChar(Previous(sql, i)))
            {
                // A number, with a decimal part or an exponent if it has one.
                while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] == '.' || sql[i] is 'e' or 'E'
                    || (sql[i] is '+' or '-' && sql[i - 1] is 'e' or 'E')))
                {
                    i++;
                }

                shape.Append('?');
            }
            else if (char.IsWhiteSpace(c))
            {
                Space(shape);
                i++;
            }
            else
            {
                shape.Append(c);
                i++;
            }
        }

        var collapsed = InList().Replace(shape.ToString().Trim(), "IN (...)");
        return collapsed;
    }

    private static int SkipString(string sql, int openingQuote)
    {
        var i = openingQuote + 1;
        while (i < sql.Length)
        {
            if (sql[i] == '\'')
            {
                if (i + 1 < sql.Length && sql[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return sql.Length;
    }

    private static void Space(StringBuilder shape)
    {
        if (shape.Length > 0 && shape[^1] != ' ')
        {
            shape.Append(' ');
        }
    }

    private static char Previous(string sql, int i) => i > 0 ? sql[i - 1] : '\0';

    private static bool IsIdentifierChar(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

    [GeneratedRegex(@"IN \((?: ?(?:\?|@\?) ?,)* ?(?:\?|@\?) ?\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InList();
}
