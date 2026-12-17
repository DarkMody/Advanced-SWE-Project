using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Models;
using TopUpNet.Mock.Services;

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
            var useful = messages.Where(m => !m.EndsWith(" field is required.")).ToList();
            var message = string.Join("; ", useful.Count > 0 ? useful : messages);
            return new BadRequestObjectResult(new ErrorResponse(ErrorCodes.InvalidRequest, message));
        };
    });

builder.Services.AddHttpClient();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new TopUpSettingsHolder(TopUpSettings.FromConfiguration(builder.Configuration)));
builder.Services.AddSingleton<TopUpStore>();
builder.Services.AddSingleton<TopUpBehavior>();
builder.Services.AddSingleton<ICallbackSender, HttpCallbackSender>();
builder.Services.AddSingleton<CallbackDispatcher>();

var app = builder.Build();

app.MapControllers();

app.Run();

public partial class Program;
