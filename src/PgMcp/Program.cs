using Microsoft.Extensions.Options;
using Npgsql;
using PgMcp.Config;
using PgMcp.Db;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddOptions<PgMcpOptions>()
    .Bind(builder.Configuration.GetSection("PgMcp"))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString),
        "PgMcp:ConnectionString is required.")
    .ValidateOnStart();

builder.Services.AddSingleton<NpgsqlDataSource>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<PgMcpOptions>>().Value;
    var dsBuilder = new NpgsqlDataSourceBuilder(opts.ConnectionString);
    dsBuilder.UseLoggerFactory(sp.GetRequiredService<ILoggerFactory>());
    return dsBuilder.Build();
});

builder.Services.AddSingleton<ConnectionFactory>();
builder.Services.AddSingleton<SchemaFilter>();

builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithToolsFromAssembly();

builder.WebHost.ConfigureKestrel(opts =>
{
    var port = builder.Configuration.GetValue<int?>("PgMcp:Http:Port") ?? 8080;
    opts.ListenAnyIP(port);
});

var app = builder.Build();

var token = app.Configuration.GetValue<string?>("PgMcp:AuthToken");
if (!string.IsNullOrWhiteSpace(token))
{
    var expected = $"Bearer {token}";
    app.Use(async (ctx, next) =>
    {
        if (ctx.Request.Path.StartsWithSegments("/health"))
        {
            await next();
            return;
        }
        if (!ctx.Request.Headers.TryGetValue("Authorization", out var auth) ||
            !string.Equals(auth.ToString(), expected, StringComparison.Ordinal))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        await next();
    });
}

app.MapGet("/health", async (ConnectionFactory cf, CancellationToken ct) =>
{
    try
    {
        await using var c = await cf.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT 1";
        await cmd.ExecuteScalarAsync(ct);
        return Results.Ok(new { status = "ok" });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapMcp("/mcp");

app.Run();
