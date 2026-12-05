using System.Text;
using System.Text.RegularExpressions;

namespace Hoshin.Workflows.Steps;

/// <summary>
/// The scaffold's body check, C# only and text only (no Roslyn): every member body that holds an added line must do nothing but throw.
/// It blanks comments and string contents, finds method, constructor, accessor and expression bodies, and compares each against the lines the run added.
/// </summary>
public static partial class StubBodies
{
    /// <summary>
    /// The problems with the member bodies of <paramref name="path"/> that contain a line <paramref name="newText"/> adds to <paramref name="oldText"/>
    /// (null for a new file). A body that was already there and is untouched is not checked.
    /// </summary>
    public static List<string> Problems(string path, string newText, string? oldText)
    {
        ArgumentNullException.ThrowIfNull(newText);
        var added = AddedLines(newText, oldText);
        if (added.Count == 0)
        {
            return [];
        }

        var clean = Blank(newText);
        var bodies = new List<Body>();
        Scan(clean, 0, clean.Length, bodies);
        var problems = new List<string>();
        foreach (var body in bodies)
        {
            var first = LineOf(clean, body.Start);
            var last = LineOf(clean, Math.Min(body.End, clean.Length - 1));
            if (!added.Any(l => l >= first && l <= last))
            {
                continue;
            }

            var text = body.Text.Trim();
            if (!(body.IsExpression ? ThrowExpression().IsMatch(text) : ThrowStatement().IsMatch(text)))
            {
                problems.Add($"{path}:{first + 1}: the new member body does more than throw: a stub holds no logic");
            }
        }

        return problems;
    }

    private enum HeaderKind
    {
        Type,
        Container,
        MethodLike,
        Accessor,
        Initializer,
    }

    private sealed record Body(int Start, int End, string Text, bool IsExpression);

    [GeneratedRegex(@"^\s*throw\b[^;]*;\s*$")]
    private static partial Regex ThrowStatement();

    [GeneratedRegex(@"^\s*throw\b")]
    private static partial Regex ThrowExpression();

    [GeneratedRegex(@"^((public|internal|private|protected|static|sealed|abstract|partial|unsafe|readonly|ref|file|new)\s+)*(class|struct|interface|enum|namespace|record(\s+(class|struct))?)\b")]
    private static partial Regex TypeHeader();

    [GeneratedRegex(@"^((public|internal|private|protected)\s+)*(get|set|init|add|remove)$")]
    private static partial Regex AccessorHeader();

    [GeneratedRegex(@"\[[^\[\]]*\]")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"(?<![=!<>])=(?![=>])")]
    private static partial Regex Assignment();

    private static HashSet<int> AddedLines(string newText, string? oldText)
    {
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var line in (oldText ?? string.Empty).Split('\n').Select(l => l.Trim()))
        {
            remaining[line] = remaining.GetValueOrDefault(line) + 1;
        }

        var added = new HashSet<int>();
        var lines = newText.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var key = lines[i].Trim();
            if (key.Length > 0 && remaining.GetValueOrDefault(key) > 0)
            {
                remaining[key]--;
            }
            else if (key.Length > 0)
            {
                added.Add(i);
            }
        }

        return added;
    }

    private static int LineOf(string text, int offset) => text.AsSpan(0, Math.Clamp(offset, 0, text.Length)).Count('\n');

    private static void Scan(string s, int start, int end, List<Body> bodies)
    {
        var boundary = start;
        var i = start;
        while (i < end)
        {
            var c = s[i];
            if (c is ';' or '}')
            {
                boundary = ++i;
            }
            else if (c is '(' or '[')
            {
                i = Math.Min(MatchClose(s, i, end) + 1, end);
            }
            else if (c == '=' && i + 1 < end && s[i + 1] == '>')
            {
                var stop = StatementEnd(s, i + 2, end);
                if (!Assignment().IsMatch(Flat(s[boundary..i])))
                {
                    bodies.Add(new Body(i, stop, s[(i + 2)..stop], IsExpression: true));
                }

                boundary = i = stop + 1;
            }
            else if (c == '{')
            {
                var close = MatchClose(s, i, end);
                switch (Classify(s[boundary..i]))
                {
                    case HeaderKind.Type or HeaderKind.Container:
                        Scan(s, i + 1, close, bodies);
                        break;
                    case HeaderKind.MethodLike or HeaderKind.Accessor:
                        bodies.Add(new Body(i, close, s[(i + 1)..close], IsExpression: false));
                        break;
                    default:
                        break;
                }

                boundary = i = close + 1;
            }
            else
            {
                i++;
            }
        }
    }

    private static HeaderKind Classify(string rawHeader)
    {
        var header = Attribute().Replace(rawHeader, " ").Trim();
        if (TypeHeader().IsMatch(header))
        {
            return HeaderKind.Type;
        }

        if (Assignment().IsMatch(Flat(header)))
        {
            return HeaderKind.Initializer;
        }

        if (header.Contains('(', StringComparison.Ordinal))
        {
            return HeaderKind.MethodLike;
        }

        return AccessorHeader().IsMatch(header) ? HeaderKind.Accessor : HeaderKind.Container;
    }

    /// <summary>The header without anything inside parentheses, so a default argument's <c>=</c> is not read as an assignment.</summary>
    private static string Flat(string header)
    {
        var flat = new StringBuilder(header.Length);
        var depth = 0;
        foreach (var c in header)
        {
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                flat.Append(c);
            }
        }

        return flat.ToString();
    }

    /// <summary>The index of the bracket that closes the one at <paramref name="open"/>, or <paramref name="end"/> when it never closes.</summary>
    private static int MatchClose(string s, int open, int end)
    {
        var depth = 0;
        for (var i = open; i < end; i++)
        {
            if (s[i] is '(' or '[' or '{')
            {
                depth++;
            }
            else if (s[i] is ')' or ']' or '}' && --depth == 0)
            {
                return i;
            }
        }

        return end;
    }

    private static int StatementEnd(string s, int from, int end)
    {
        var depth = 0;
        for (var i = from; i < end; i++)
        {
            if (s[i] is '(' or '[' or '{')
            {
                depth++;
            }
            else if (s[i] is ')' or ']' or '}')
            {
                depth--;
            }
            else if (s[i] == ';' && depth <= 0)
            {
                return i;
            }
        }

        return end;
    }

    /// <summary>A copy of the text with comments and the insides of string and character literals replaced by spaces; line breaks stay, so offsets and lines are unchanged.</summary>
    private static string Blank(string text)
    {
        var o = text.ToCharArray();
        var i = 0;
        while (i < o.Length)
        {
            if (o[i] == '/' && i + 1 < o.Length && o[i + 1] == '/')
            {
                while (i < o.Length && o[i] != '\n')
                {
                    o[i++] = ' ';
                }
            }
            else if (o[i] == '/' && i + 1 < o.Length && o[i + 1] == '*')
            {
                var close = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var stop = close < 0 ? o.Length : close + 2;
                for (; i < stop; i++)
                {
                    BlankChar(o, i);
                }
            }
            else if (o[i] == '"')
            {
                i = BlankString(text, o, i);
            }
            else if (o[i] == '\'')
            {
                i = BlankCharLiteral(text, o, i);
            }
            else
            {
                i++;
            }
        }

        return new string(o);
    }

    private static void BlankChar(char[] o, int i)
    {
        if (o[i] != '\n')
        {
            o[i] = ' ';
        }
    }

    private static int BlankString(string text, char[] o, int quote)
    {
        if (string.CompareOrdinal(text, quote, "\"\"\"", 0, 3) == 0)
        {
            var close = text.IndexOf("\"\"\"", quote + 3, StringComparison.Ordinal);
            var stop = close < 0 ? o.Length : close;
            for (var k = quote + 3; k < stop; k++)
            {
                BlankChar(o, k);
            }

            return close < 0 ? o.Length : close + 3;
        }

        var verbatim = (quote >= 1 && text[quote - 1] == '@') || (quote >= 2 && text[quote - 1] == '$' && text[quote - 2] == '@');
        return verbatim ? BlankVerbatim(text, o, quote) : BlankRegular(text, o, quote);
    }

    private static int BlankVerbatim(string text, char[] o, int quote)
    {
        var i = quote + 1;
        while (i < o.Length)
        {
            if (text[i] == '"' && i + 1 < o.Length && text[i + 1] == '"')
            {
                o[i] = o[i + 1] = ' ';
                i += 2;
            }
            else if (text[i] == '"')
            {
                return i + 1;
            }
            else
            {
                BlankChar(o, i++);
            }
        }

        return i;
    }

    private static int BlankRegular(string text, char[] o, int quote)
    {
        var i = quote + 1;
        while (i < o.Length && text[i] != '\n')
        {
            if (text[i] == '"')
            {
                return i + 1;
            }

            var width = text[i] == '\\' &&i + 1 < o.Length ? 2 : 1;
            for (var k = 0; k < width; k++)
            {
                BlankChar(o, i + k);
            }

            i += width;
        }

        return i;
    }

    private static int BlankCharLiteral(string text, char[] o, int quote)
    {
        var i = quote + 1;
        while (i < o.Length && text[i] != '\n')
        {
            if (text[i] == '\\' && i + 1 < o.Length)
            {
                o[i] = o[i + 1] = ' ';
                i += 2;
            }
            else if (text[i] == '\'')
            {
                return i + 1;
            }
            else
            {
                o[i++] = ' ';
            }
        }

        return i;
    }
}
