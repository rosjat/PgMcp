# PgMcp — Postgres Analysis MCP Server (.NET 10)

A read-only Model Context Protocol server that exposes Postgres schema, views, functions, and SELECT/WITH query execution to AI agents over Streamable HTTP.

## Quick start

With Docker Compose (points at an existing Postgres):

```bash
cp .env.example .env   # then edit PG_MCP_CONNECTION_STRING
docker compose up --build
```

Or one-shot:

```bash
docker build -t pg-mcp .
docker run --rm \
  -e PgMcp__ConnectionString="Host=host.docker.internal;Database=app;Username=app_ro;Password=..." \
  -p 8080:8080 \
  pg-mcp
```

Then check `http://localhost:8080/health` and point an MCP client at `http://localhost:8080/mcp`.

## Configuration

Bind via `appsettings.json` or `PgMcp__*` environment variables.

| Key | Default | Notes |
| --- | --- | --- |
| `PgMcp:ConnectionString` | (required) | Standard Npgsql connection string. |
| `PgMcp:StatementTimeoutSeconds` | `30` | Applied per session via `SET statement_timeout`. |
| `PgMcp:MaxRows` | `1000` | `run_query` truncates after this many rows; flag is set on the result. |
| `PgMcp:MaxBytes` | `5242880` | Soft cap on serialized result size (5 MiB). |
| `PgMcp:AuthToken` | `null` | When set, all `/mcp` requests must send `Authorization: Bearer <token>`. `/health` is always open. |
| `PgMcp:Schemas:Allow` | `[]` | Schema allowlist for introspection tools. Empty = all. Supports `*` glob. |
| `PgMcp:Schemas:Deny` | `["pg_*", "information_schema"]` | Schema denylist for introspection tool *output*. Server-side catalog queries always run. |
| `PgMcp:Http:Port` | `8080` | |

Connection string and `AuthToken` should come from a secret in production (env var or mounted file), never the JSON file.

## MCP tools

- `list_schemas` — schemas visible after allow/deny.
- `list_tables` — tables/views in a schema with `reltuples` row estimate and `pg_total_relation_size`.
- `describe_table` — columns, primary key, foreign keys, indexes, check constraints.
- `list_views` — views and matviews in a schema; optional definitions.
- `list_functions` — functions and procedures with signature, return type, language.
- `get_definition` — `pg_get_viewdef` / `pg_get_functiondef`. Tables are not handled — use `describe_table`.
- `run_query` — single-statement SELECT/WITH. Returns columns, rows, truncation flag.
- `explain_query` — `EXPLAIN (FORMAT JSON)`. Pass the bare SELECT/WITH; the tool prefixes EXPLAIN itself. `ANALYZE` is rejected.

## Read-only enforcement

The Postgres-side controls are the enforcement layer:

1. **Session**: every connection sets `default_transaction_read_only = on` and `statement_timeout`.
2. **Transaction**: every tool runs inside a `BEGIN; SET TRANSACTION READ ONLY; ... ; ROLLBACK`.
3. **`SqlGuard`** (UX layer only): rejects multi-statement input, anything not starting with SELECT/WITH/EXPLAIN, `EXPLAIN ANALYZE`, `SELECT … INTO`, and `FOR UPDATE/SHARE/NO KEY UPDATE/KEY SHARE` clauses. It does **not** catch CTE-DML (`WITH d AS (DELETE FROM t RETURNING *) SELECT * FROM d`) or side-effectful functions in a SELECT — those are caught by the session/transaction layer.

Operators should still point the server at a least-privilege user; the in-process guards prevent writes regardless, but defense in depth at the role level is good hygiene.

## MCP client config

Claude Code (`.mcp.json`):

```json
{ "mcpServers": { "pg": { "type": "http", "url": "http://localhost:8080/mcp" } } }
```

With auth:

```json
{ "mcpServers": { "pg": { "type": "http", "url": "http://localhost:8080/mcp", "headers": { "Authorization": "Bearer YOUR_TOKEN" } } } }
```

Roo Code uses the same Streamable HTTP shape.

## Development

```bash
dotnet restore
dotnet test tests/PgMcp.Tests
dotnet run --project src/PgMcp -- --PgMcp:ConnectionString="Host=localhost;Database=test;Username=...;Password=..."
```

## Out of scope (v1)

OAuth/SSO, column redaction, multi-database routing, writes/DDL, stdio transport, and table DDL extraction in `get_definition` (use `describe_table`).
