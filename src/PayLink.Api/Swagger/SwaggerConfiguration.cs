using System.Reflection;
using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace PayLink.Api.Swagger;

/// <summary>
/// Swagger / OpenAPI setup for PayLink. Every minimal-API endpoint and every controller is listed
/// automatically; this file only adds the request headers the API reads:
/// <list type="bullet">
/// <item><description><c>X-User-Id</c> is a Development-only demo identity header; roles are loaded from storage. Production requests require an authenticated principal.</description></item>
/// <item><description><c>Idempotency-Key</c>: a normal header field on <c>POST /api/v1/payments</c>.</description></item>
/// </list>
/// </summary>
public static class SwaggerConfiguration
{
    public const string UserIdScheme = "UserIdHeader";
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>Typing this as the Idempotency-Key makes Swagger UI send a new random key on every Execute.</summary>
    public const string AutoIdempotencyKey = "auto";

    public static IServiceCollection AddPayLinkSwagger(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "PayLink Bill-Payment & Wallet API",
                Version = "v1",
                Description =
                    "PayLink modular monolith API for Accounts & Wallet, Biller Catalog, Support Operations, Audit Logging, " +
                    "Payments, Fees, Notifications, and Biller Integration.\n\n" +
                    "**Development demo identity:** click **Authorize** and fill in `X-User-Id`. The role is loaded from the user record; `X-User-Role` is ignored. " +
                    "The user-ID header is accepted only in Development and is not a verified credential. Do not expose this demo identity mechanism to the public internet or use real customer data. " +
                    "Production must derive identity and roles from verified authentication claims. " +
                    "`POST /api/v1/payments` also needs an `Idempotency-Key` header, which has its own field on that endpoint."
            });

            options.AddSecurityDefinition(UserIdScheme, new OpenApiSecurityScheme
            {
                Name = "X-User-Id",
                Type = SecuritySchemeType.ApiKey,
                In = ParameterLocation.Header,
                Description = "Development only: caller user GUID. This header can be forged and is ignored outside Development; production must use verified authentication claims."
            });

            // Development-only demo identity. Production authentication is supplied by the deployment's verified claims middleware.
            options.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                { SchemeReference(UserIdScheme), Array.Empty<string>() }
            });

            options.OperationFilter<IdempotencyKeyHeaderOperationFilter>();

            var xmlPath = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
            if (File.Exists(xmlPath))
            {
                options.IncludeXmlComments(xmlPath);
            }
        });

        return services;
    }

    public static WebApplication UsePayLinkSwagger(this WebApplication app)
    {
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "PayLink API v1");
            c.RoutePrefix = "swagger";
            c.DocumentTitle = "PayLink API";
            c.EnableTryItOutByDefault();
            c.EnableDeepLinking();
            c.EnableFilter();
            c.DisplayRequestDuration();
            c.DocExpansion(DocExpansion.List);
            c.ConfigObject.PersistAuthorization = true;
            c.UseRequestInterceptor(RequestInterceptor);
        });

        // Opening the site root (and the browser launched by launchSettings.json) lands on the UI.
        app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

        return app;
    }

    private static OpenApiSecurityScheme SchemeReference(string id) => new()
    {
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = id }
    };

    // Runs in the browser before each "Execute": an Idempotency-Key of "auto" becomes a fresh UUID.
    // Swashbuckle embeds this inside JSON.parse('...'), so it MUST stay on one line and use only single quotes.
    private const string RequestInterceptor =
        "(req) => { var h = req.headers || {}; Object.keys(h).forEach(function (n) { " +
        "if (n.toLowerCase() === 'idempotency-key' && String(h[n]).trim().toLowerCase() === 'auto') { " +
        "h[n] = (window.crypto && window.crypto.randomUUID) ? window.crypto.randomUUID() : Date.now().toString(16) + Math.random().toString(16).slice(2); " +
        "} }); return req; }";
}

/// <summary>Adds the required Idempotency-Key header field to POST /api/v1/payments.</summary>
public sealed class IdempotencyKeyHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var api = context.ApiDescription;
        var path = "/" + (api.RelativePath ?? string.Empty).Split('?')[0].Trim('/');

        if (!string.Equals(api.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(path, "/api/v1/payments", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        operation.Parameters ??= new List<OpenApiParameter>();
        if (operation.Parameters.Any(p => p.In == ParameterLocation.Header &&
                                          string.Equals(p.Name, SwaggerConfiguration.IdempotencyKeyHeader, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        operation.Parameters.Add(new OpenApiParameter
        {
            Name = SwaggerConfiguration.IdempotencyKeyHeader,
            In = ParameterLocation.Header,
            Required = true,
            Description =
                "1 to 100 characters, unique per payment. Sending the same key with the same body returns the original result " +
                "instead of paying twice; the same key with a different body returns 409. " +
                $"Leave `{SwaggerConfiguration.AutoIdempotencyKey}` to get a new random key on every Execute, or type your own to test replays.",
            Schema = new OpenApiSchema { Type = "string", MinLength = 1, MaxLength = 100 },
            Example = new OpenApiString(SwaggerConfiguration.AutoIdempotencyKey)
        });
    }
}
