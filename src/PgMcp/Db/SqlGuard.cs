namespace PgMcp.Db;

public static class SqlGuard
{
    public sealed record GuardResult(bool Allowed, string? Reason);

    public static GuardResult Check(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return new(false, "Empty SQL.");

        var tokens = Tokenize(sql);
        if (tokens.Count == 0)
            return new(false, "No SQL tokens found (input was only whitespace or comments).");

        int firstWordIdx = -1;
        for (int k = 0; k < tokens.Count; k++)
        {
            if (tokens[k].Kind == TokenKind.Word) { firstWordIdx = k; break; }
        }
        if (firstWordIdx < 0)
            return new(false, "No SQL keyword found.");

        var firstKw = tokens[firstWordIdx].Text.ToUpperInvariant();
        if (firstKw is not ("SELECT" or "WITH" or "EXPLAIN"))
            return new(false, $"Only SELECT/WITH/EXPLAIN allowed; got '{tokens[firstWordIdx].Text}'.");

        for (int k = 0; k < tokens.Count; k++)
        {
            if (tokens[k].Kind != TokenKind.Semicolon) continue;
            for (int m = k + 1; m < tokens.Count; m++)
            {
                if (tokens[m].Kind != TokenKind.Semicolon)
                    return new(false, "Multiple statements are not allowed.");
            }
            break;
        }

        if (firstKw == "EXPLAIN")
        {
            for (int k = firstWordIdx + 1; k < tokens.Count; k++)
            {
                if (tokens[k].Kind != TokenKind.Word) continue;
                var t = tokens[k].Text.ToUpperInvariant();
                if (t == "ANALYZE")
                    return new(false, "EXPLAIN ANALYZE is not allowed; it executes the query.");
                if (t is "SELECT" or "WITH") break;
            }
        }

        for (int k = 0; k < tokens.Count; k++)
        {
            if (tokens[k].Kind != TokenKind.Word) continue;
            var w = tokens[k].Text.ToUpperInvariant();
            if (w == "INTO")
                return new(false, "SELECT ... INTO is not allowed.");
            if (w == "FOR" && k + 1 < tokens.Count && tokens[k + 1].Kind == TokenKind.Word)
            {
                var nx = tokens[k + 1].Text.ToUpperInvariant();
                if (nx is "UPDATE" or "SHARE" or "NO" or "KEY")
                    return new(false, $"FOR {nx} ... locking clauses are not allowed.");
            }
        }

        return new(true, null);
    }

    private enum TokenKind { Word, Number, String, Punct, Semicolon }

    private readonly record struct Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string sql)
    {
        var result = new List<Token>();
        int i = 0;
        int n = sql.Length;
        while (i < n)
        {
            char c = sql[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                while (i < n && sql[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                int depth = 1;
                i += 2;
                while (i < n && depth > 0)
                {
                    if (i + 1 < n && sql[i] == '/' && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (i + 1 < n && sql[i] == '*' && sql[i + 1] == '/') { depth--; i += 2; }
                    else i++;
                }
                continue;
            }

            if (c == '"')
            {
                int start = ++i;
                while (i < n)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < n && sql[i + 1] == '"') { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                string text = sql[start..i];
                if (i < n) i++;
                result.Add(new Token(TokenKind.Word, text));
                continue;
            }

            if ((c == 'E' || c == 'e') && i + 1 < n && sql[i + 1] == '\'')
            {
                i += 2;
                while (i < n)
                {
                    if (sql[i] == '\\' && i + 1 < n) { i += 2; continue; }
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                if (i < n) i++;
                result.Add(new Token(TokenKind.String, ""));
                continue;
            }

            if (c == '\'')
            {
                i++;
                while (i < n)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; }
                        break;
                    }
                    i++;
                }
                if (i < n) i++;
                result.Add(new Token(TokenKind.String, ""));
                continue;
            }

            if (c == '$')
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(sql[j]) || sql[j] == '_')) j++;
                if (j < n && sql[j] == '$')
                {
                    string close = "$" + sql[(i + 1)..j] + "$";
                    int contentStart = j + 1;
                    int closeIdx = sql.IndexOf(close, contentStart, StringComparison.Ordinal);
                    if (closeIdx >= 0)
                    {
                        i = closeIdx + close.Length;
                        result.Add(new Token(TokenKind.String, ""));
                        continue;
                    }
                    i = n;
                    continue;
                }
            }

            if (c == ';')
            {
                result.Add(new Token(TokenKind.Semicolon, ";"));
                i++;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                result.Add(new Token(TokenKind.Word, sql[start..i]));
                continue;
            }

            if (char.IsDigit(c))
            {
                int start = i;
                while (i < n && (char.IsDigit(sql[i]) || sql[i] == '.')) i++;
                result.Add(new Token(TokenKind.Number, sql[start..i]));
                continue;
            }

            result.Add(new Token(TokenKind.Punct, c.ToString()));
            i++;
        }
        return result;
    }
}
