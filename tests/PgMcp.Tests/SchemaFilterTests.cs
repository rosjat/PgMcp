using Microsoft.Extensions.Options;
using PgMcp.Config;
using PgMcp.Db;
using Xunit;

namespace PgMcp.Tests;

public class SchemaFilterTests
{
    private static SchemaFilter Make(List<string>? allow, List<string>? deny)
    {
        var opts = new PgMcpOptions { Schemas = new SchemaOptions { Allow = allow, Deny = deny } };
        return new SchemaFilter(Options.Create(opts));
    }

    [Fact]
    public void Empty_lists_allow_everything()
    {
        var f = Make(null, null);
        Assert.True(f.IsAllowed("public"));
        Assert.True(f.IsAllowed("pg_catalog"));
    }

    [Fact]
    public void Allowlist_restricts_to_listed_schemas()
    {
        var f = Make(new() { "public", "analytics" }, null);
        Assert.True(f.IsAllowed("public"));
        Assert.True(f.IsAllowed("analytics"));
        Assert.False(f.IsAllowed("internal"));
    }

    [Fact]
    public void Denylist_blocks_listed_schemas()
    {
        var f = Make(null, new() { "secret" });
        Assert.True(f.IsAllowed("public"));
        Assert.False(f.IsAllowed("secret"));
    }

    [Fact]
    public void Denylist_wildcards_match_prefix()
    {
        var f = Make(null, new() { "pg_*", "information_schema" });
        Assert.False(f.IsAllowed("pg_catalog"));
        Assert.False(f.IsAllowed("pg_toast"));
        Assert.False(f.IsAllowed("information_schema"));
        Assert.True(f.IsAllowed("public"));
    }

    [Fact]
    public void Deny_wins_over_allow()
    {
        var f = Make(new() { "*" }, new() { "secret" });
        Assert.True(f.IsAllowed("public"));
        Assert.False(f.IsAllowed("secret"));
    }

    [Fact]
    public void Matching_is_case_insensitive()
    {
        var f = Make(new() { "Public" }, null);
        Assert.True(f.IsAllowed("public"));
        Assert.True(f.IsAllowed("PUBLIC"));
    }

    [Fact]
    public void Filter_returns_only_allowed()
    {
        var f = Make(new() { "public" }, new() { "pg_*" });
        var input = new[] { "public", "pg_catalog", "private", "PUBLIC" };
        var result = f.Filter(input).ToList();
        Assert.Equal(new[] { "public", "PUBLIC" }, result);
    }
}
