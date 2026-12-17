using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.OpenApi.Models;
using Npgsql;
using PayLink.Api.BillerIntegration;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Database;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions;
using PayLink.Api.Modules.FeesAndCommissions.Strategies;
using PayLink.Api.Modules.Notifications;
using PayLink.Api.Modules.Support;
using PayLink.Api.Payments;
using PayLink.Api.Persistence;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default");
var usePostgres = !string.IsNullOrWhiteSpace(connectionString) &&
                  !string.Equals(connectionString, "InMemory", StringComparison.OrdinalIgnoreCase);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "PayLink Bill-Payment & Wallet API",
        Version = "v1",
        Description = "PayLink modular monolith API for Accounts & Wallet, Biller Catalog, Support Operations, Audit Logging, Payments, Fees, Notifications, and Biller Integration."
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

builder.Services.AddBillerIntegration(builder.Configuration);

// Member 2: use PostgreSQL when configured; otherwise use the seeded in-memory store
// for local development and API integration tests.
builder.Services.AddSingleton<IPayLinkStore>(_ =>
    usePostgres ? new PostgresPayLinkStore(connectionString!) : new InMemoryPayLinkStore());

// Member 4: Fees and Commissions (Strategy pattern). The strategies are found by the interface, so a new fee model is one new class.
builder.Services.AddSingleton<IFeeStrategy, FixedFeeStrategy>();
builder.Services.AddSingleton<IFeeStrategy, PercentageWithMinFeeStrategy>();
builder.Services.AddSingleton<IFeeStrategy, TieredFeeStrategy>();
builder.Services.AddSingleton<IFeeStrategy, PromotionFeeStrategy>();
builder.Services.AddSingleton<FeeCalculator>();
builder.Services.AddScoped<IFeeService, FeeService>();

// Member 4: Notifications (Observer pattern) over a Redis Streams broker; see docs/architecture/ADR-004.
builder.Services.AddNotifications(builder.Configuration, usePostgres ? connectionString : null);

builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IAccountsAndWalletService, AccountsAndWalletService>();
builder.Services.AddScoped<IBillerCatalogService, BillerCatalogService>();
builder.Services.AddScoped<ISupportService, SupportService>();

// Integration: one store implements the payment workflow and every port Biller Integration needs.
builder.Services.AddSingleton(sp => (IPaymentRecordStore)sp.GetRequiredService<IPayLinkStore>());
builder.Services.AddSingleton<IPaymentWorkflowStore>(sp => sp.GetRequiredService<IPaymentRecordStore>());
builder.Services.AddSingleton<IUnknownPaymentStore>(sp => sp.GetRequiredService<IPaymentRecordStore>());
builder.Services.AddSingleton<IBillerCallbackLog>(sp => sp.GetRequiredService<IPaymentRecordStore>());
builder.Services.AddSingleton<IReconciliationPaymentReader>(sp => sp.GetRequiredService<IPaymentRecordStore>());
builder.Services.AddSingleton<IReconciliationStore>(sp => sp.GetRequiredService<IPaymentRecordStore>());
builder.Services.AddScoped<IPaymentOutcomeHandler, PaymentOutcomeHandler>();
builder.Services.AddSingleton(PayLinkFraudChecks.CreateDefaultChain());
builder.Services.AddScoped<PaymentProcessingService>();

// The notifications worker container sets BackgroundJobs__Biller=false so that only the API runs the re-query and reconciliation jobs.
if (builder.Configuration.GetValue("BackgroundJobs:Biller", true))
    builder.Services.AddBillerBackgroundJobs(builder.Configuration);

if (usePostgres)
{
    builder.Services.AddSingleton(sp => new DatabaseMigrator(
        connectionString!,
        sp.GetRequiredService<ILogger<DatabaseMigrator>>()));
}

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "PayLink API v1");
    c.RoutePrefix = "swagger";
});

// Apply the idempotent SQL migrations before accepting requests when PostgreSQL is configured.
if (usePostgres)
{
    await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync();
}

app.MapControllers();
app.MapAccountsAndWalletEndpoints();
app.MapBillerCatalogEndpoints();
app.MapSupportEndpoints();
app.MapAuditEndpoints();
app.MapPaymentEndpoints();
app.MapNotificationEndpoints();

// Liveness: the app is running.
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }))
   .WithTags("Health")
   .WithSummary("Liveness check");

// Readiness: check PostgreSQL when configured. Development without a connection string
// deliberately uses the seeded in-memory store instead.
app.MapGet("/health/db", async (IConfiguration config, IWebHostEnvironment environment) =>
{
    var configuredConnection = config.GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(configuredConnection) ||
        string.Equals(configuredConnection, "InMemory", StringComparison.OrdinalIgnoreCase))
    {
        return environment.IsDevelopment()
            ? Results.Ok(new { status = "Healthy", database = "in-memory" })
            : Results.Json(new { status = "Unhealthy", database = "not-configured" }, statusCode: 503);
    }

    try
    {
        await using var conn = new NpgsqlConnection(configuredConnection);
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

app.Run();
