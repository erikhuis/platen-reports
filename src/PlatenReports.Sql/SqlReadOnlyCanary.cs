using System.Data.Common;

namespace PlatenReports.Sql;

/// <summary>
/// A startup check that every report connection is <b>actually</b> read-only.
/// </summary>
/// <remarks>
/// <para>The most likely deployment error is pointing the reporting connection at the
/// application's own connection string. Nothing else notices: the statement gate and the
/// read-only transaction still apply, so reports work — but every remaining protection is
/// then a keyword denylist standing in front of a principal that can write.</para>
/// <para>The canary tries <see cref="SqlDialect.CanaryStatement"/> (a <c>CREATE TABLE</c>) in a
/// transaction it always rolls back, <em>without</em> the read-only prelude, because the
/// point is to test the principal rather than the session. If the statement succeeds, the
/// host must refuse to start.</para>
/// </remarks>
public static class SqlReadOnlyCanary
{
    /// <summary>Probes every connection; throws on the first one that can write.</summary>
    /// <param name="connections">The connection allowlist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">A connection was able to create a table.</exception>
    /// <returns>A task that completes when every connection has been checked.</returns>
    public static async Task EnsureReadOnlyAsync(SqlReportConnections connections, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connections);
        foreach (var connection in connections.All)
        {
            if (await CanWriteAsync(connection, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"Report connection '{connection.Name}' can create tables. Report SQL must run as a dedicated "
                    + "read-only database principal; refusing to start. (Is it pointing at the application's own "
                    + "connection string?)");
            }
        }
    }

    /// <summary>Whether one connection can write.</summary>
    /// <param name="connection">The connection to probe.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when the canary statement succeeded.</returns>
    public static async Task<bool> CanWriteAsync(SqlReportConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var db = connection.Factory();
        await db.OpenAsync(ct).ConfigureAwait(false);
        DbTransaction? transaction = null;
        try
        {
            transaction = await db.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = connection.Dialect.CanaryStatement;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbException)
        {
            return false;
        }
        finally
        {
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (DbException)
                {
                    // A failed statement can leave the transaction already aborted.
                }

                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
