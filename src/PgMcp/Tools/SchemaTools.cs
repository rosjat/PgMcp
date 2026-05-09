using System.ComponentModel;
using Dapper;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PgMcp.Db;

namespace PgMcp.Tools;

[McpServerToolType]
public sealed class SchemaTools
{
    private readonly ConnectionFactory _conn;
    private readonly SchemaFilter _filter;

    public SchemaTools(ConnectionFactory conn, SchemaFilter filter)
    {
        _conn = conn;
        _filter = filter;
    }

    [McpServerTool(Name = "list_schemas")]
    [Description("List schemas visible after allow/deny filtering.")]
    public Task<IReadOnlyList<string>> ListSchemasAsync(CancellationToken cancellationToken)
        => _conn.ReadOnlyAsync<IReadOnlyList<string>>(async (c, tx) =>
        {
            var rows = await c.QueryAsync<string>(new CommandDefinition(
                "SELECT nspname FROM pg_namespace " +
                "WHERE nspname NOT LIKE 'pg_temp_%' AND nspname NOT LIKE 'pg_toast_temp_%' " +
                "ORDER BY nspname",
                transaction: tx,
                cancellationToken: cancellationToken));
            return _filter.Filter(rows).ToList();
        }, cancellationToken);

    [McpServerTool(Name = "list_tables")]
    [Description("List tables, views, and materialized views in a schema with row count estimates and total size in bytes. Row count is from pg_class.reltuples — an estimate that grows stale between ANALYZE runs.")]
    public Task<IReadOnlyList<TableInfo>> ListTablesAsync(
        [Description("Schema name; defaults to 'public'.")] string schema = "public",
        CancellationToken cancellationToken = default)
    {
        EnsureAllowed(schema);
        return _conn.ReadOnlyAsync<IReadOnlyList<TableInfo>>(async (c, tx) =>
        {
            var rows = await c.QueryAsync<TableInfo>(new CommandDefinition(@"
SELECT
    n.nspname                                                AS ""Schema"",
    c.relname                                                AS ""Name"",
    CASE c.relkind
        WHEN 'r' THEN 'table'
        WHEN 'v' THEN 'view'
        WHEN 'm' THEN 'materialized_view'
        WHEN 'p' THEN 'partitioned_table'
        ELSE c.relkind::text
    END                                                      AS ""Kind"",
    CASE WHEN c.relkind IN ('r','m','p') THEN c.reltuples::bigint END AS ""RowCountEstimate"",
    CASE WHEN c.relkind IN ('r','m','p') THEN pg_total_relation_size(c.oid) END AS ""TotalBytes""
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = @schema
  AND c.relkind IN ('r','v','m','p')
ORDER BY c.relname",
                new { schema },
                transaction: tx,
                cancellationToken: cancellationToken));
            return rows.ToList();
        }, cancellationToken);
    }

    [McpServerTool(Name = "describe_table")]
    [Description("Describe a table or view: columns (name/type/nullable/default), primary key, foreign keys, indexes, and check constraints.")]
    public Task<TableDescription> DescribeTableAsync(
        [Description("Schema name.")] string schema,
        [Description("Table or view name.")] string name,
        CancellationToken cancellationToken = default)
    {
        EnsureAllowed(schema);
        return _conn.ReadOnlyAsync(async (c, tx) =>
        {
            var columns = (await c.QueryAsync<ColumnInfo>(new CommandDefinition(@"
SELECT
    column_name                       AS ""Name"",
    CASE
        WHEN data_type = 'USER-DEFINED' THEN udt_name
        ELSE data_type
    END                               AS ""DataType"",
    (is_nullable = 'YES')             AS ""Nullable"",
    column_default                    AS ""Default""
FROM information_schema.columns
WHERE table_schema = @schema AND table_name = @name
ORDER BY ordinal_position",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken))).ToList();

            var pk = (await c.QueryAsync<string>(new CommandDefinition(@"
SELECT a.attname
FROM pg_constraint con
JOIN pg_class      c  ON c.oid = con.conrelid
JOIN pg_namespace  n  ON n.oid = c.relnamespace
JOIN unnest(con.conkey) WITH ORDINALITY k(attnum, ord) ON TRUE
JOIN pg_attribute  a  ON a.attrelid = c.oid AND a.attnum = k.attnum
WHERE con.contype = 'p' AND n.nspname = @schema AND c.relname = @name
ORDER BY k.ord",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken))).ToList();

            var fkRows = await c.QueryAsync<ForeignKeyRow>(new CommandDefinition(@"
SELECT
    con.conname                          AS ""Name"",
    a.attname                            AS ""Column"",
    fn.nspname                           AS ""ReferencedSchema"",
    fc.relname                           AS ""ReferencedTable"",
    fa.attname                           AS ""ReferencedColumn"",
    k.ord                                AS ""Ord""
FROM pg_constraint con
JOIN pg_class      c  ON c.oid = con.conrelid
JOIN pg_namespace  n  ON n.oid = c.relnamespace
JOIN pg_class      fc ON fc.oid = con.confrelid
JOIN pg_namespace  fn ON fn.oid = fc.relnamespace
JOIN unnest(con.conkey)  WITH ORDINALITY k(attnum, ord)  ON TRUE
JOIN unnest(con.confkey) WITH ORDINALITY fk(attnum, ord) ON fk.ord = k.ord
JOIN pg_attribute  a  ON a.attrelid  = c.oid  AND a.attnum  = k.attnum
JOIN pg_attribute  fa ON fa.attrelid = fc.oid AND fa.attnum = fk.attnum
WHERE con.contype = 'f' AND n.nspname = @schema AND c.relname = @name
ORDER BY con.conname, k.ord",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken));

            var fks = fkRows
                .GroupBy(r => r.Name)
                .Select(g => new ForeignKeyInfo(
                    g.Key,
                    g.Select(r => r.Column).ToList(),
                    g.First().ReferencedSchema,
                    g.First().ReferencedTable,
                    g.Select(r => r.ReferencedColumn).ToList()))
                .ToList();

            var indexes = (await c.QueryAsync<IndexInfo>(new CommandDefinition(@"
SELECT
    i.relname                                AS ""Name"",
    ix.indisunique                           AS ""Unique"",
    pg_get_indexdef(ix.indexrelid)           AS ""Definition""
FROM pg_index ix
JOIN pg_class      c  ON c.oid  = ix.indrelid
JOIN pg_class      i  ON i.oid  = ix.indexrelid
JOIN pg_namespace  n  ON n.oid  = c.relnamespace
WHERE n.nspname = @schema AND c.relname = @name
ORDER BY i.relname",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken))).ToList();

            var checks = (await c.QueryAsync<CheckConstraintInfo>(new CommandDefinition(@"
SELECT
    con.conname                              AS ""Name"",
    pg_get_constraintdef(con.oid, true)      AS ""Expression""
FROM pg_constraint con
JOIN pg_class      c  ON c.oid = con.conrelid
JOIN pg_namespace  n  ON n.oid = c.relnamespace
WHERE con.contype = 'c' AND n.nspname = @schema AND c.relname = @name
ORDER BY con.conname",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken))).ToList();

            return new TableDescription(schema, name, columns, pk, fks, indexes, checks);
        }, cancellationToken);
    }

    private void EnsureAllowed(string schema)
    {
        if (!_filter.IsAllowed(schema))
            throw new McpException($"Schema '{schema}' is not allowed by the configured allow/deny rules.");
    }
}

public sealed record TableInfo(
    string Schema,
    string Name,
    string Kind,
    long? RowCountEstimate,
    long? TotalBytes);

public sealed record ColumnInfo(string Name, string DataType, bool Nullable, string? Default);

public sealed record ForeignKeyInfo(
    string Name,
    IReadOnlyList<string> Columns,
    string ReferencedSchema,
    string ReferencedTable,
    IReadOnlyList<string> ReferencedColumns);

public sealed record IndexInfo(string Name, bool Unique, string Definition);

public sealed record CheckConstraintInfo(string Name, string Expression);

public sealed record TableDescription(
    string Schema,
    string Name,
    IReadOnlyList<ColumnInfo> Columns,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<ForeignKeyInfo> ForeignKeys,
    IReadOnlyList<IndexInfo> Indexes,
    IReadOnlyList<CheckConstraintInfo> Checks);

internal sealed record ForeignKeyRow(
    string Name,
    string Column,
    string ReferencedSchema,
    string ReferencedTable,
    string ReferencedColumn,
    long Ord);
