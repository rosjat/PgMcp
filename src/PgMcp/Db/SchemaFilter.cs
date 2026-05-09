using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PgMcp.Config;

namespace PgMcp.Db;

public sealed class SchemaFilter
{
    private readonly List<Func<string, bool>> _allow;
    private readonly List<Func<string, bool>> _deny;

    public SchemaFilter(IOptions<PgMcpOptions> options)
    {
        var s = options.Value.Schemas;
        _allow = (s.Allow ?? new()).Select(Compile).ToList();
        _deny = (s.Deny ?? new()).Select(Compile).ToList();
    }

    public bool IsAllowed(string schema)
    {
        if (_deny.Any(p => p(schema))) return false;
        if (_allow.Count == 0) return true;
        return _allow.Any(p => p(schema));
    }

    public IEnumerable<string> Filter(IEnumerable<string> schemas)
        => schemas.Where(IsAllowed);

    private static Func<string, bool> Compile(string pattern)
    {
        if (pattern.Contains('*'))
        {
            var rx = new Regex(
                "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);
            return rx.IsMatch;
        }
        return s => string.Equals(s, pattern, StringComparison.OrdinalIgnoreCase);
    }
}
