namespace PgMcp.Config;

public sealed class PgMcpOptions
{
    public string ConnectionString { get; set; } = "";
    public int StatementTimeoutSeconds { get; set; } = 30;
    public int MaxRows { get; set; } = 1000;
    public int MaxBytes { get; set; } = 5 * 1024 * 1024;
    public string? AuthToken { get; set; }
    public SchemaOptions Schemas { get; set; } = new();
    public HttpOptions Http { get; set; } = new();
}

public sealed class SchemaOptions
{
    public List<string>? Allow { get; set; }
    public List<string>? Deny { get; set; }
}

public sealed class HttpOptions
{
    public int Port { get; set; } = 8080;
}
