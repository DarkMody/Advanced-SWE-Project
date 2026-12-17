using System.Text.Json.Serialization;
using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Port comes from the PORT env var (the Dockerfile sets 8080).
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
{
    builder.WebHost.UseUrls($"http://+:{port}");
}

builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // Malformed bodies get the same { errorCode, message } shape as every other error.
        options.InvalidModelStateResponseFactory = context =>
        {
            var messages = context.ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid request body." : e.ErrorMessage)
                .ToList();
            var useful = messages.Where(m => !m.EndsWith(" field is required.")).ToList();
            var message = string.Join("; ", useful.Count > 0 ? useful : messages);
            return new BadRequestObjectResult(new ErrorResponse(ErrorCodes.InvalidRequest, message));
        };
    });

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new MockSettingsHolder(MockSettings.FromConfiguration(builder.Configuration)));
builder.Services.AddSingleton<MockStore>();
builder.Services.AddSingleton<MockBehavior>();
builder.Services.AddSingleton(new SigningOptions(builder.Configuration["ELECTROCO_SIGNING_KEY"] is { Length: > 0 } key ? key : SigningOptions.DevelopmentKey));
builder.Services.AddSingleton<RequestSigner>();

var app = builder.Build();

app.MapControllers();

app.Run();

// Makes Program visible to WebApplicationFactory in the test project.
public partial class Program;