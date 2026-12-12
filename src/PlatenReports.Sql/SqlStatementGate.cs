namespace PlatenReports.Sql;

/// <summary>A data set's SQL after the gate: native parameter tokens, and the names they bind.</summary>
/// <param name="CommandText">The text sent to the database. Contains no supplied value, ever.</param>
/// <param name="ParameterNames">The distinct portable placeholder names, in first-use order.</param>
public sealed record PreparedSqlStatement(string CommandText, IReadOnlyList<string> ParameterNames);

/// <summary>
/// Decides whether a definition's SQL may run, and rewrites its portable <c>{{name}}</c>
/// placeholders to the dialect's native parameter tokens.
/// </summary>
/// <remarks>
/// <para>Rules, all checked against tokens rather than raw text so literals and comments never
/// confuse them:</para>
/// <list type="bullet">
/// <item>Exactly one statement. A single trailing <c>;</c> is tolerated and dropped.</item>
/// <item>It starts with <c>SELECT</c>, <c>WITH</c> or <c>VALUES</c> (after any opening
/// parentheses).</item>
/// <item>No forbidden keyword <b>anywhere</b> in it — not just at the start, because
/// <c>WITH x AS (DELETE … RETURNING *) SELECT * FROM x</c> starts with <c>WITH</c>.</item>
/// <item>No call to a denied function (<c>pg_sleep</c>, <c>pg_read_file</c>, <c>dblink</c>,
/// <c>load_extension</c>, …).</item>
/// <item>A placeholder holds a bare identifier only, and never sits inside a literal, quoted
/// identifier or comment, where it would reach the database unbound.</item>
/// </list>
/// <para>This is defence in depth, not the boundary. The boundary is a read-only database
/// principal, which <see cref="SqlReadOnlyCanary"/> checks at startup, and a read-only
/// transaction, which every render opens.</para>
/// </remarks>
public static class SqlStatementGate
{
    // Scanned across the whole statement. Only words that write, lock, change session state or
    // run other SQL — the ones a data-modifying CTE or a trailing clause could smuggle past the
    // leading-keyword check. Statement-only verbs that are also common column names (COMMENT,
    // OWNER, LOCK, …) are left to that check: they cannot start a statement the gate admits.
    // A column that collides anyway is quoted, which the scan never sees.
    private static readonly HashSet<string> ForbiddenKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "TRUNCATE",
        "CREATE", "ALTER", "DROP", "GRANT", "REVOKE",
        "COPY", "INTO",
        "CALL", "EXEC", "EXECUTE", "PREPARE", "DEALLOCATE", "DECLARE",
        "BEGIN", "COMMIT", "ROLLBACK", "SAVEPOINT",
        "SET", "RESET", "DISCARD", "LISTEN", "NOTIFY", "UNLISTEN",
        "VACUUM", "ANALYZE", "ANALYSE", "EXPLAIN", "REINDEX", "CLUSTER", "REFRESH", "CHECKPOINT",
        "ATTACH", "DETACH", "PRAGMA",
        "SHUTDOWN", "KILL", "WAITFOR", "OPENROWSET", "OPENDATASOURCE", "OPENQUERY",
    };

    // Called as functions. Some read the server's file system, some sleep, some run arbitrary
    // SQL from a string and so would launder anything past the keyword scan.
    private static readonly HashSet<string> DeniedFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        // PostgreSQL
        "pg_sleep", "pg_sleep_for", "pg_sleep_until",
        "pg_read_file", "pg_read_binary_file", "pg_ls_dir", "pg_stat_file", "pg_ls_logdir", "pg_ls_waldir",
        "pg_ls_tmpdir", "pg_ls_archive_statusdir",
        "lo_import", "lo_export", "lo_from_bytea", "lo_put", "lo_create", "lo_unlink",
        "dblink", "dblink_exec", "dblink_connect", "dblink_send_query",
        "set_config", "pg_terminate_backend", "pg_cancel_backend", "pg_reload_conf", "pg_rotate_logfile",
        "pg_advisory_lock", "pg_advisory_xact_lock", "pg_advisory_lock_shared", "pg_advisory_xact_lock_shared",
        "pg_try_advisory_lock", "pg_try_advisory_xact_lock",
        "query_to_xml", "query_to_xml_and_xmlschema", "query_to_xmlschema", "cursor_to_xml",
        "pg_notify", "txid_current", "pg_current_xact_id", "nextval", "setval",
        // SQLite
        "load_extension", "readfile", "writefile", "edit", "fts3_tokenizer",
        // MySQL / SQL Server, denied now so the list is right before those dialects land
        "sleep", "benchmark", "load_file", "get_lock", "xp_cmdshell", "sp_executesql",
    };

    private static readonly HashSet<string> LeadingKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WITH", "VALUES",
    };

    /// <summary>Checks and rewrites one statement.</summary>
    /// <param name="sql">The statement as the definition wrote it.</param>
    /// <param name="dialect">The dialect it is written for.</param>
    /// <param name="errors">Receives every problem found; nothing is returned when it is non-empty.</param>
    /// <returns>The prepared statement, or <see langword="null"/> when there were errors.</returns>
    public static PreparedSqlStatement? Prepare(string sql, SqlDialect dialect, List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        var before = errors.Count;
        if (string.IsNullOrWhiteSpace(sql))
        {
            errors.Add("SQL is empty.");
            return null;
        }

        var tokens = SqlLexer.Tokenize(sql, dialect.LexerFeatures, errors);
        var significant = tokens.Where(t => t.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment)).ToList();

        // One statement: a semicolon may only be the last significant token.
        var semicolons = significant.Select((t, i) => (t, i)).Where(x => x.t.Kind == SqlTokenKind.Semicolon).ToList();
        if (semicolons.Count > 1 || (semicolons.Count == 1 && semicolons[0].i != significant.Count - 1))
        {
            errors.Add("Only a single statement is allowed: a ';' may only end the statement.");
        }

        var leading = significant.FirstOrDefault(t => t.Kind != SqlTokenKind.OpenParen);
        if (leading.Kind != SqlTokenKind.Word || !LeadingKeywords.Contains(leading.Text))
        {
            errors.Add($"Only SELECT, WITH or VALUES statements are allowed; this one starts with '{leading.Text}'.");
        }

        for (var i = 0; i < significant.Count; i++)
        {
            var token = significant[i];
            if (token.Kind != SqlTokenKind.Word)
            {
                continue;
            }

            // t.update, schema.delete: a qualified name, not a keyword.
            var qualified = i > 0 && significant[i - 1].Kind == SqlTokenKind.Dot;
            if (!qualified && ForbiddenKeywords.Contains(token.Text))
            {
                errors.Add($"Forbidden keyword '{token.Text.ToUpperInvariant()}' at offset {token.Offset}: report SQL is read-only.");
            }

            var isCall = i + 1 < significant.Count && significant[i + 1].Kind == SqlTokenKind.OpenParen;
            if (isCall && DeniedFunctions.Contains(token.Text))
            {
                errors.Add($"Function '{token.Text}' is not allowed in report SQL (offset {token.Offset}).");
            }
        }

        if (errors.Count > before)
        {
            return null;
        }

        // Rewrite. Drop a trailing semicolon: some drivers reject it inside a parameterised command.
        var trailing = semicolons.Count == 1 ? semicolons[0].t.Offset : -1;
        var names = new List<string>();
        var text = new System.Text.StringBuilder(sql.Length);
        foreach (var token in tokens)
        {
            if (token.Offset == trailing && token.Kind == SqlTokenKind.Semicolon)
            {
                continue;
            }

            if (token.Kind == SqlTokenKind.Placeholder)
            {
                var name = token.Value!;
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }

                text.Append(dialect.ParameterToken(name));
            }
            else
            {
                text.Append(token.Text);
            }
        }

        return new PreparedSqlStatement(text.ToString().TrimEnd(), names);
    }
}
