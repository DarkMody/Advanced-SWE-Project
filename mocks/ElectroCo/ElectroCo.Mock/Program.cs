using System.Text.Json.Serialization;
using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port)) builder.WebHost.UseUrls($"http://+:{port}");
builder.Services.AddControllers().AddJsonOptions(options => { options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()); options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull; }).ConfigureApiBehaviorOptions(options => { options.InvalidModelStateResponseFactory = context => { var messages = context.ModelState.Values.SelectMany(v => v.Errors).Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid request body." : e.ErrorMessage).ToList(); var useful = messages.Where(m => !m.EndsWith(" field is required.")).ToList(); var message = string.Join("; ", useful.Count > 0 ? useful : messages); return new BadRequestObjectResult(new ErrorResponse(ErrorCodes.InvalidRequest, message)); }; });
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new MockSettingsHolder(MockSettings.FromConfiguration(builder.Configuration)));
builder.Services.AddSingleton<MockStore>();
builder.Services.AddSingleton<MockBehavior>();
var app = builder.Build(); app.MapControllers(); app.Run();
public partial class Program;
