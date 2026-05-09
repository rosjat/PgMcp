using Microsoft.Extensions.Options;
using ModelContextProtocol;
using Npgsql;
using PgMcp.Config;

namespace PgMcp.Db;

public sealed class ConnectionFactory
{
    private readonly NpgsqlDataSource _ds;
    private readonly int _statementTimeoutMs;

    public ConnectionFactory(NpgsqlDataSource ds, IOptions<PgMcpOptions> options)
    {
        _ds = ds;
        _statementTimeoutMs = options.Value.StatementTimeoutSeconds * 1000;
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var c = await _ds.OpenConnectionAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText =
            $"SET default_transaction_read_only = on; SET statement_timeout = {_statementTimeoutMs}";
        await cmd.ExecuteNonQueryAsync(ct);
        return c;
    }

    public async Task<T> ReadOnlyAsync<T>(
        Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work,
        CancellationToken ct)
    {
        await using var c = await OpenAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        await using (var setRo = c.CreateCommand())
        {
            setRo.Transaction = tx;
            setRo.CommandText = "SET TRANSACTION READ ONLY";
            await setRo.ExecuteNonQueryAsync(ct);
        }
        try
        {
            var result = await work(c, tx);
            await tx.RollbackAsync(ct);
            return result;
        }
        catch (McpException)
        {
            throw;
        }
        catch (PostgresException ex)
        {
            throw new McpException($"Postgres error: {ex.MessageText} (SQLSTATE {ex.SqlState})", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new McpException(ex.Message, ex);
        }
    }
}
