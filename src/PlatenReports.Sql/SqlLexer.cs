using System.Text;

namespace PlatenReports.Sql;

internal enum SqlTokenKind
{
    Whitespace,
    Comment,
    Word,
    QuotedIdentifier,
    StringLiteral,
    Number,
    Placeholder,
    Semicolon,
    OpenParen,
    CloseParen,
    Dot,
    Punctuation,
}

/// <param name="Kind">What the token is.</param>
/// <param name="Text">The exact source text, so a rewrite can reassemble the statement verbatim.</param>
/// <param name="Offset">Where it starts in the source, for error messages.</param>
/// <param name="Value">For a placeholder, the bare parameter name; otherwise <see langword="null"/>.</param>
internal readonly record struct SqlToken(SqlTokenKind Kind, string Text, int Offset, string? Value = null);

/// <summary>
/// Splits SQL into tokens well enough to know, for every character, whether it is code, a
/// string literal, a quoted identifier or a comment.
/// </summary>
/// <remarks>
/// That single distinction is what every check in <see cref="SqlStatementGate"/> rests on. The
/// origin console did <c>IndexOf(';')</c> on raw text, so <c>WHERE name = 'a;b'</c> was
/// rejected as two statements; a keyword scan on raw text has the mirror-image bug. This lexer
/// does not parse SQL and never needs to.
/// </remarks>
internal static class SqlLexer
{
    /// <summary>Tokenises <paramref name="sql"/>.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="features">The dialect's lexical forms.</param>
    /// <param name="errors">Receives lexical errors; tokenising continues past them where it can.</param>
    /// <returns>Every token, whitespace and comments included.</returns>
    public static List<SqlToken> Tokenize(string sql, SqlLexerFeatures features, List<string> errors)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        while (i < sql.Length)
        {
            var start = i;
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';

            if (char.IsWhiteSpace(c))
            {
                while (i < sql.Length && char.IsWhiteSpace(sql[i]))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Whitespace, sql[start..i], start));
            }
            else if (c == '-' && next == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }

                Add(tokens, SqlTokenKind.Comment, sql, start, i, errors);
            }
            else if (c == '/' && next == '*')
            {
                i = ScanBlockComment(sql, i, features.HasFlag(SqlLexerFeatures.NestedBlockComments), errors);
                Add(tokens, SqlTokenKind.Comment, sql, start, i, errors);
            }
            else if (c == '\'')
            {
                i = ScanQuoted(sql, i, '\'', backslashEscapes: false, errors, "string literal");
                Add(tokens, SqlTokenKind.StringLiteral, sql, start, i, errors);
            }
            else if ((c is 'E' or 'e') && next == '\'' && features.HasFlag(SqlLexerFeatures.EscapeStringPrefix)
                     && !PrecededByWordChar(sql, i))
            {
                i = ScanQuoted(sql, i + 1, '\'', backslashEscapes: true, errors, "string literal");
                Add(tokens, SqlTokenKind.StringLiteral, sql, start, i, errors);
            }
            else if (c == '"')
            {
                i = ScanQuoted(sql, i, '"', backslashEscapes: false, errors, "quoted identifier");
                Add(tokens, SqlTokenKind.QuotedIdentifier, sql, start, i, errors);
            }
            else if (c == '[' && features.HasFlag(SqlLexerFeatures.BracketIdentifiers))
            {
                i = ScanQuoted(sql, i, ']', backslashEscapes: false, errors, "bracketed identifier");
                Add(tokens, SqlTokenKind.QuotedIdentifier, sql, start, i, errors);
            }
            else if (c == '`' && features.HasFlag(SqlLexerFeatures.BacktickIdentifiers))
            {
                i = ScanQuoted(sql, i, '`', backslashEscapes: false, errors, "backtick identifier");
                Add(tokens, SqlTokenKind.QuotedIdentifier, sql, start, i, errors);
            }
            else if (c == '$' && features.HasFlag(SqlLexerFeatures.DollarQuotes) && TryReadDollarTag(sql, i, out var tag))
            {
                var close = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (close < 0)
                {
                    errors.Add($"Unterminated dollar-quoted string starting at offset {start}.");
                    i = sql.Length;
                }
                else
                {
                    i = close + tag.Length;
                }

                Add(tokens, SqlTokenKind.StringLiteral, sql, start, i, errors);
            }
            else if (c == '{' && next == '{')
            {
                var close = sql.IndexOf("}}", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    errors.Add($"Unterminated '{{{{' placeholder at offset {start}.");
                    tokens.Add(new SqlToken(SqlTokenKind.Punctuation, sql[start..], start));
                    i = sql.Length;
                    continue;
                }

                i = close + 2;
                var inner = sql[(start + 2)..close].Trim();
                if (!IsIdentifier(inner))
                {
                    errors.Add(
                        $"Invalid placeholder '{sql[start..i]}' at offset {start}: only a bare parameter name is allowed "
                        + "inside '{{ }}' in SQL. These are bound parameters, not Scriban expressions.");
                }

                tokens.Add(new SqlToken(SqlTokenKind.Placeholder, sql[start..i], start, inner));
            }
            else if (IsWordStart(c))
            {
                while (i < sql.Length && IsWordPart(sql[i]))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Word, sql[start..i], start));
            }
            else if (char.IsAsciiDigit(c))
            {
                while (i < sql.Length && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] is '.' or '_'))
                {
                    i++;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Number, sql[start..i], start));
            }
            else
            {
                i++;
                var kind = c switch
                {
                    ';' => SqlTokenKind.Semicolon,
                    '(' => SqlTokenKind.OpenParen,
                    ')' => SqlTokenKind.CloseParen,
                    '.' => SqlTokenKind.Dot,
                    _ => SqlTokenKind.Punctuation,
                };
                tokens.Add(new SqlToken(kind, sql[start..i], start));
            }
        }

        return tokens;
    }

    /// <summary>Whether <paramref name="name"/> is a bare identifier: a letter or underscore, then letters, digits or underscores.</summary>
    /// <param name="name">The candidate.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsIdentifier(string name) =>
        name.Length > 0
        && (char.IsAsciiLetter(name[0]) || name[0] == '_')
        && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

    private static void Add(List<SqlToken> tokens, SqlTokenKind kind, string sql, int start, int end, List<string> errors)
    {
        var text = sql[start..end];
        if (text.Contains("{{", StringComparison.Ordinal))
        {
            var what = kind switch
            {
                SqlTokenKind.Comment => "a comment",
                SqlTokenKind.QuotedIdentifier => "a quoted identifier",
                _ => "a string literal",
            };
            errors.Add(
                $"Placeholder inside {what} at offset {start}: it would not be bound, and the text would reach the "
                + "database verbatim. Move the placeholder outside the quotes, e.g. col LIKE '%' || {{name}} || '%'.");
        }

        tokens.Add(new SqlToken(kind, text, start));
    }

    private static int ScanBlockComment(string sql, int i, bool nested, List<string> errors)
    {
        var start = i;
        var depth = 0;
        while (i < sql.Length)
        {
            if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                if (depth > 0 && !nested)
                {
                    i += 2;
                    continue;
                }

                depth++;
                i += 2;
            }
            else if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/')
            {
                depth--;
                i += 2;
                if (depth == 0)
                {
                    return i;
                }
            }
            else
            {
                i++;
            }
        }

        errors.Add($"Unterminated block comment starting at offset {start}.");
        return sql.Length;
    }

    private static int ScanQuoted(
        string sql, int i, char close, bool backslashEscapes, List<string> errors, string what)
    {
        var start = i;
        i++; // past the opening quote
        while (i < sql.Length)
        {
            var c = sql[i];
            if (backslashEscapes && c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == close)
            {
                // A doubled closing quote is an escaped quote, in every dialect we read.
                if (i + 1 < sql.Length && sql[i + 1] == close)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        errors.Add($"Unterminated {what} starting at offset {start}.");
        return sql.Length;
    }

    private static bool TryReadDollarTag(string sql, int i, out string tag)
    {
        // $$ or $ident$. A '$' after a word character is part of an identifier, and '$1' is a
        // positional parameter, not a quote.
        tag = string.Empty;
        if (PrecededByWordChar(sql, i))
        {
            return false;
        }

        var j = i + 1;
        if (j < sql.Length && sql[j] == '$')
        {
            tag = "$$";
            return true;
        }

        if (j >= sql.Length || !(char.IsAsciiLetter(sql[j]) || sql[j] == '_'))
        {
            return false;
        }

        while (j < sql.Length && (char.IsAsciiLetterOrDigit(sql[j]) || sql[j] == '_'))
        {
            j++;
        }

        if (j < sql.Length && sql[j] == '$')
        {
            tag = sql[i..(j + 1)];
            return true;
        }

        return false;
    }

    private static bool PrecededByWordChar(string sql, int i) => i > 0 && IsWordPart(sql[i - 1]);

    private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsWordPart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';
}

/// <summary>Convenience for rebuilding a statement from its tokens.</summary>
internal static class SqlTokenExtensions
{
    public static string Join(this IEnumerable<SqlToken> tokens)
    {
        var builder = new StringBuilder();
        foreach (var token in tokens)
        {
            builder.Append(token.Text);
        }

        return builder.ToString();
    }
}
