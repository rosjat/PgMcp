using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PgMcp.Config;
using PgMcp.Db;

namespace PgMcp.Tools;

[McpServerToolType]
public sealed class QueryTools
{
    private readonly ConnectionFactory _conn;
    private readonly PgMcpOptions _opts;
    private readonly ILogger<QueryTools> _log;

    public QueryTools(ConnectionFactory conn, IOptions<PgMcpOptions> opts, ILogger<QueryTools> log)
    {
        _conn = conn;
        _opts = opts.Value;
        _log = log;
    }

    [McpServerTool(Name = "run_query")]
    [Description("Execute a read-only SELECT/WITH query and return columns + rows + a truncation flag. Truncated when MaxRows or MaxBytes is hit. SchemaFilter does not apply here — schema-level access control on arbitrary SQL must come from the connecting Postgres role's privileges.")]
    public Task<QueryResult> RunQueryAsync(
        [Description("SELECT or WITH query. Single statement only. Writes, locking clauses (FOR UPDATE/SHARE), and SELECT INTO are rejected.")] string sql,
        CancellationToken cancellationToken = default)
    {
        var guard = SqlGuard.Check(sql);
        if (!guard.Allowed)
            throw new McpException(guard.Reason ?? "SQL rejected.");

        return _conn.ReadOnlyAsync(async (c, tx) =>
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);

            var columns = new string[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
                columns[i] = reader.GetName(i);

            var rows = new List<object?[]>();
            long bytes = 0;
            bool truncated = false;

            while (await reader.ReadAsync(cancellationToken))
            {
                if (rows.Count >= _opts.MaxRows) { truncated = true; break; }

                var row = new object?[reader.FieldCount];
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    row[i] = await reader.IsDBNullAsync(i, cancellationToken)
                        ? null
                        : reader.GetValue(i);
                    bytes += EstimateBytes(row[i]);
                }
                rows.Add(row);

                if (bytes >= _opts.MaxBytes) { truncated = true; break; }
            }

            _log.LogInformation(
                "run_query rows={Rows} bytes~{Bytes} truncated={Truncated} sqlLen={Len}",
                rows.Count, bytes, truncated, sql.Length);

            return new QueryResult(columns, rows, truncated);
        }, cancellationToken);
    }

    [McpServerTool(Name = "explain_query")]
    [Description("Return EXPLAIN (FORMAT JSON) for a SELECT/WITH query without executing it. ANALYZE is rejected. Pass the bare query — the tool prefixes EXPLAIN itself.")]
    public Task<string> ExplainQueryAsync(
        [Description("SELECT or WITH query. Do not include EXPLAIN — the tool adds it.")] string sql,
        CancellationToken cancellationToken = default)
    {
        var guard = SqlGuard.Check(sql);
        if (!guard.Allowed)
            throw new McpException(guard.Reason ?? "SQL rejected.");
        if (sql.TrimStart().StartsWith("EXPLAIN", StringComparison.OrdinalIgnoreCase))
            throw new McpException(
                "Pass a SELECT/WITH query without a leading EXPLAIN; explain_query adds it.");

        return _conn.ReadOnlyAsync(async (c, tx) =>
        {
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "EXPLAIN (FORMAT JSON) " + sql;

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            var sb = new System.Text.StringBuilder();
            while (await reader.ReadAsync(cancellationToken))
            {
                if (await reader.IsDBNullAsync(0, cancellationToken)) continue;
                sb.AppendLine(reader.GetValue(0)?.ToString());
            }
            return sb.ToString().TrimEnd();
        }, cancellationToken);
    }

    private static long EstimateBytes(object? v) => v switch
    {
        null => 4,
        string s => s.Length * 2L,
        byte[] b => b.LongLength,
        _ => 16
    };
}

public sealed record QueryResult(
    IReadOnlyList<string> Columns,
    IReadOnlyList<object?[]> Rows,
    bool Truncated);
