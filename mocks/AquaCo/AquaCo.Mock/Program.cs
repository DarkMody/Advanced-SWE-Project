using System.Text.Json.Serialization;
using AquaCo.Mock.Dtos;
using AquaCo.Mock.Models;
using AquaCo.Mock.Services;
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
        options.InvalidModelStateResponseFactory = context =>
        {
            var messages = context.ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid request body." : e.ErrorMessage)
                .ToList();
            // MVC also adds "The request field is required." for a bad body: keep it only if nothing more useful exists.
            var useful = messages.Where(m => !m.EndsWith(" field is required.")).ToList();
            var message = string.Join("; ", useful.Count > 0 ? useful : messages);
            return new BadRequestObjectResult(new ErrorResponse("INVALID_REQUEST", message));
        };
    });

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new AquaSettingsHolder(AquaSettings.FromConfiguration(builder.Configuration)));
builder.Services.AddSingleton<AquaService>();
builder.Services.AddSingleton<AquaBehavior>();

var app = builder.Build();

app.MapControllers();

app.Run();

// Makes Program visible to WebApplicationFactory in the test project.
public partial class Program;
