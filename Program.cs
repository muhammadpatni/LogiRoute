using LogiRoute.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod());
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

//app.UseHttpsRedirection();

app.UseCors("AllowFrontend");   // <-- ye line add karein

app.UseAuthorization();

app.MapControllers();

app.Run();


List<Product> products = new List<Product>
{
    new Product
    {
        ProductID = 1,
        ProductName = "Product A",
        Value = 60,
        Weight = 6,
        Volume = 4,
        IsMandatory = true
    },

    new Product
    {
        ProductID = 2,
        ProductName = "Product B",
        Value = 50,
        Weight = 4,
        Volume = 6,
        IsMandatory = true
    },

    new Product
    {
        ProductID = 3,
        ProductName = "Product C",
        Value = 70,
        Weight = 5,
        Volume = 5,
        IsMandatory = false
    },

    new Product
    {
        ProductID = 4,
        ProductName = "Product D",
        Value = 30,
        Weight = 3,
        Volume = 3,
        IsMandatory = false
    }
};

List<Truck> trucks = new List<Truck>
{
    new Truck
    {
        TruckID = 1,
        TruckName = "Truck 1",
        MaxWeight = 10,
        MaxVolume = 10
    },

    new Truck
    {
        TruckID = 2,
        TruckName = "Truck 2",
        MaxWeight = 10,
        MaxVolume = 10
    }
};

ContainerOptimizer optimizer = new ContainerOptimizer();

var options = new ContainerOptimizer.OptimizerOptions
{
    MaxStatesPerLayer = 250000,
    MaxExecutionMilliseconds = 30000
};

OptimizationResult result = optimizer.Optimize(
    products,
    trucks,
    options
);

Console.WriteLine(
    System.Text.Json.JsonSerializer.Serialize(
        result,
        new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        }
    )
);