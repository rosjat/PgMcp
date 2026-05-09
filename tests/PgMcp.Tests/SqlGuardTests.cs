using PgMcp.Db;
using Xunit;

namespace PgMcp.Tests;

public class SqlGuardTests
{
    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("select * from t")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x")]
    [InlineData("EXPLAIN SELECT 1")]
    [InlineData("EXPLAIN (FORMAT JSON) SELECT 1")]
    [InlineData("EXPLAIN (VERBOSE, FORMAT JSON) SELECT 1")]
    [InlineData("SELECT * FROM t WHERE c = ';not_a_stmt'")]
    [InlineData("SELECT 1; ")]
    [InlineData("SELECT 1;")]
    [InlineData("/* comment */ SELECT 1")]
    [InlineData("-- line comment\nSELECT 1")]
    [InlineData("SELECT $$dollar; quoted$$ AS x")]
    [InlineData("SELECT $tag$with -- pseudo-comment$tag$ AS x")]
    public void Accepts_valid_read_queries(string sql)
    {
        var r = SqlGuard.Check(sql);
        Assert.True(r.Allowed, r.Reason);
    }

    [Theory]
    [InlineData("UPDATE t SET x = 1")]
    [InlineData("DELETE FROM t")]
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("DROP TABLE t")]
    [InlineData("TRUNCATE t")]
    [InlineData("CREATE TABLE x (id int)")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("SELECT 1; UPDATE t SET x = 1")]
    [InlineData("EXPLAIN ANALYZE SELECT 1")]
    [InlineData("explain analyze select 1")]
    [InlineData("EXPLAIN (ANALYZE) SELECT 1")]
    [InlineData("EXPLAIN (ANALYZE true, FORMAT JSON) SELECT 1")]
    [InlineData("SELECT * INTO new_t FROM t")]
    [InlineData("SELECT * FROM t FOR UPDATE")]
    [InlineData("SELECT * FROM t FOR SHARE")]
    [InlineData("SELECT * FROM t FOR NO KEY UPDATE")]
    [InlineData("SELECT * FROM t FOR KEY SHARE")]
    [InlineData("")]
    [InlineData("   \t\n  ")]
    [InlineData("-- only a comment")]
    public void Rejects_writes_locks_and_invalid(string sql)
    {
        var r = SqlGuard.Check(sql);
        Assert.False(r.Allowed);
        Assert.NotNull(r.Reason);
    }
}
