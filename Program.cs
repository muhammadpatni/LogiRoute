using LogiRoute.Config;
using LogiRoute.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;

var builder = WebApplication.CreateBuilder(args);

SqlServerConfig.Configure(
    builder.Configuration.GetConnectionString("DefaultConnection"),
    builder.Configuration["SqlServer:UserId"],
    builder.Configuration["SqlServer:Password"]);
builder.Services.AddScoped<WarehouseDataService>();
builder.Services.AddScoped<ShipmentCommitService>();

builder.Services.AddControllers(options =>
{
    var jsonInputFormatter = options.InputFormatters
        .OfType<SystemTextJsonInputFormatter>()
        .FirstOrDefault();

    if (jsonInputFormatter != null && !jsonInputFormatter.SupportedMediaTypes.Contains("text/plain"))
    {
        jsonInputFormatter.SupportedMediaTypes.Add("text/plain");
    }
}).AddJsonOptions(options =>
{
    options.JsonSerializerOptions.PropertyNamingPolicy = null;
    options.JsonSerializerOptions.PropertyNameCaseInsensitive = true;
}).ConfigureApiBehaviorOptions(options =>
{
    options.InvalidModelStateResponseFactory = context => new BadRequestObjectResult(new
    {
        Success = false,
        Status = "InvalidInput",
        Message = "The request body contains invalid or missing values.",
        Errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .Select(entry => new
            {
                Field = entry.Key,
                Errors = entry.Value!.Errors.Select(error => error.ErrorMessage).ToArray()
            })
            .ToArray()
    });
});

builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod()
              .SetPreflightMaxAge(TimeSpan.FromHours(24)));
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors("AllowFrontend");
app.UseAuthorization();
app.MapControllers();

app.Run();
