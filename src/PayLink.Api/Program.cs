using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.OpenApi.Models;
using Npgsql;
using PayLink.Api.Database;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.Support;
using PayLink.Api.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "PayLink Bill-Payment & Wallet API",
        Version = "v1",
        Description = "PayLink modular monolith API for Accounts & Wallet, Biller Catalog, Support Operations, and Audit Logging."
    });

    options.AddSecurityDefinition("UserRoleHeader", new OpenApiSecurityScheme
    {
        Name = "X-User-Role",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Caller role: Customer, Agent, Support, or Admin"
    });

    options.AddSecurityDefinition("UserIdHeader", new OpenApiSecurityScheme
    {
        Name = "X-User-Id",
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Description = "Optional caller User GUID"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "UserRoleHeader" }
            },
            Array.Empty<string>()
        },
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "UserIdHeader" }
            },
            Array.Empty<string>()
        }
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

var connectionString = builder.Configuration.GetConnectionString("Default");
var usePostgres = !string.IsNullOrWhiteSpace(connectionString) &&
                  !string.Equals(connectionString, "InMemory", StringComparison.OrdinalIgnoreCase);

if (usePostgres)
{
    builder.Services.AddSingleton<IPayLinkStore>(_ => new PostgresPayLinkStore(connectionString!));
}
else
{
    builder.Services.AddSingleton<IPayLinkStore, InMemoryPayLinkStore>();
}

builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
builder.Services.AddScoped<IBillerCatalogService, BillerCatalogService>();
builder.Services.AddScoped<ISupportService, SupportService>();

var app = builder.Build();

if (usePostgres)
{
    var migrator = new DatabaseMigrator(
        connectionString!,
        app.Services.GetRequiredService<ILogger<DatabaseMigrator>>());
    await migrator.MigrateAsync();
}

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "PayLink API v1");
    c.RoutePrefix = "swagger";
});

// Liveness: the app is running.
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }))
   .WithTags("Health")
   .WithSummary("Liveness check");

// Readiness: the app can reach the database (or reports InMemory mode).
app.MapGet("/health/db", async (IConfiguration config) =>
{
    var cs = config.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(cs) || string.Equals(cs, "InMemory", StringComparison.OrdinalIgnoreCase))
    {
        return Results.Ok(new { status = "Healthy", database = "in-memory" });
    }

    try
    {
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        return Results.Ok(new { status = "Healthy", database = "up" });
    }
    catch (Exception)
    {
        return Results.Json(new { status = "Unhealthy", database = "down" }, statusCode: 503);
    }
})
.WithTags("Health")
.WithSummary("Database readiness check");

app.MapAccountsAndWalletEndpoints();
app.MapBillerCatalogEndpoints();
app.MapSupportEndpoints();
app.MapAuditEndpoints();

app.Run();

public partial class Program { }
