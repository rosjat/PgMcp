using System.ComponentModel;
using Dapper;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PgMcp.Db;

namespace PgMcp.Tools;

[McpServerToolType]
public sealed class ObjectTools
{
    private readonly ConnectionFactory _conn;
    private readonly SchemaFilter _filter;

    public ObjectTools(ConnectionFactory conn, SchemaFilter filter)
    {
        _conn = conn;
        _filter = filter;
    }

    [McpServerTool(Name = "list_views")]
    [Description("List views and materialized views in a schema, optionally including their SQL definitions.")]
    public Task<IReadOnlyList<ViewInfo>> ListViewsAsync(
        [Description("Schema name; defaults to 'public'.")] string schema = "public",
        [Description("Include the view's SQL definition. Defaults to false.")] bool includeDefinition = false,
        CancellationToken cancellationToken = default)
    {
        EnsureAllowed(schema);
        return _conn.ReadOnlyAsync<IReadOnlyList<ViewInfo>>(async (c, tx) =>
        {
            var sql = includeDefinition
                ? @"SELECT n.nspname AS ""Schema"", c.relname AS ""Name"",
                       CASE c.relkind WHEN 'v' THEN 'view' WHEN 'm' THEN 'materialized_view' END AS ""Kind"",
                       pg_get_viewdef(c.oid, true) AS ""Definition""
                   FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                   WHERE n.nspname = @schema AND c.relkind IN ('v','m')
                   ORDER BY c.relname"
                : @"SELECT n.nspname AS ""Schema"", c.relname AS ""Name"",
                       CASE c.relkind WHEN 'v' THEN 'view' WHEN 'm' THEN 'materialized_view' END AS ""Kind"",
                       NULL::text AS ""Definition""
                   FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                   WHERE n.nspname = @schema AND c.relkind IN ('v','m')
                   ORDER BY c.relname";
            var rows = await c.QueryAsync<ViewInfo>(new CommandDefinition(
                sql, new { schema }, transaction: tx, cancellationToken: cancellationToken));
            return rows.ToList();
        }, cancellationToken);
    }

    [McpServerTool(Name = "list_functions")]
    [Description("List functions and procedures in a schema with their argument signature, language, and return type.")]
    public Task<IReadOnlyList<FunctionInfo>> ListFunctionsAsync(
        [Description("Schema name; defaults to 'public'.")] string schema = "public",
        CancellationToken cancellationToken = default)
    {
        EnsureAllowed(schema);
        return _conn.ReadOnlyAsync<IReadOnlyList<FunctionInfo>>(async (c, tx) =>
        {
            var rows = await c.QueryAsync<FunctionInfo>(new CommandDefinition(@"
SELECT
    n.nspname                                       AS ""Schema"",
    p.proname                                       AS ""Name"",
    pg_get_function_identity_arguments(p.oid)       AS ""Arguments"",
    pg_get_function_result(p.oid)                   AS ""ReturnType"",
    l.lanname                                       AS ""Language"",
    CASE p.prokind WHEN 'f' THEN 'function' WHEN 'p' THEN 'procedure' WHEN 'a' THEN 'aggregate' WHEN 'w' THEN 'window' END AS ""Kind""
FROM pg_proc p
JOIN pg_namespace n ON n.oid = p.pronamespace
JOIN pg_language  l ON l.oid = p.prolang
WHERE n.nspname = @schema
  AND p.prokind IN ('f','p')
ORDER BY p.proname, p.oid",
                new { schema }, transaction: tx, cancellationToken: cancellationToken));
            return rows.ToList();
        }, cancellationToken);
    }

    [McpServerTool(Name = "get_definition")]
    [Description("Get the source / DDL of a view, materialized view, or function. Returns the first match if multiple function overloads exist with the same name.")]
    public Task<string> GetDefinitionAsync(
        [Description("Schema name.")] string schema,
        [Description("Object name (view, materialized view, or function).")] string name,
        CancellationToken cancellationToken = default)
    {
        EnsureAllowed(schema);
        return _conn.ReadOnlyAsync(async (c, tx) =>
        {
            var rel = await c.QuerySingleOrDefaultAsync<RelLookup?>(new CommandDefinition(@"
SELECT c.relkind::text AS ""Relkind"", c.oid::oid AS ""Oid""
FROM pg_class c
JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = @schema AND c.relname = @name",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken));

            if (rel is not null)
            {
                if (rel.Relkind is "v" or "m")
                {
                    return await c.QuerySingleAsync<string>(new CommandDefinition(
                        "SELECT pg_get_viewdef(@oid, true)",
                        new { oid = rel.Oid },
                        transaction: tx,
                        cancellationToken: cancellationToken));
                }
                throw new McpException(
                    $"'{schema}.{name}' is a {rel.Relkind!}; get_definition only handles views, materialized views, and functions. Use describe_table for tables.");
            }

            var fnDef = await c.QuerySingleOrDefaultAsync<string?>(new CommandDefinition(@"
SELECT pg_get_functiondef(p.oid)
FROM pg_proc p
JOIN pg_namespace n ON n.oid = p.pronamespace
WHERE n.nspname = @schema AND p.proname = @name
ORDER BY p.oid
LIMIT 1",
                new { schema, name }, transaction: tx, cancellationToken: cancellationToken));

            if (fnDef is not null) return fnDef;

            throw new McpException(
                $"'{schema}.{name}' was not found as a view, materialized view, or function.");
        }, cancellationToken);
    }

    private void EnsureAllowed(string schema)
    {
        if (!_filter.IsAllowed(schema))
            throw new McpException($"Schema '{schema}' is not allowed by the configured allow/deny rules.");
    }
}


public sealed record ViewInfo(string Schema, string Name, string Kind, string? Definition);

public sealed record FunctionInfo(
    string Schema,
    string Name,
    string Arguments,
    string ReturnType,
    string Language,
    string Kind);

internal sealed record RelLookup(string Relkind, uint Oid);
