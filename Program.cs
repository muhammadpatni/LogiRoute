using LogiRoute.Algorithms;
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

app.UseCors("AllowFrontend");

app.UseAuthorization();

app.MapControllers();

app.Run();


// testing of container optimization
//List<Product> products = new List<Product>
//{
//    new Product
//    {
//        ProductID = 1,
//        ProductName = "Product A",
//        Value = 60,
//        Weight = 6,
//        Volume = 4,
//        IsMandatory = true
//    },

//    new Product
//    {
//        ProductID = 2,
//        ProductName = "Product B",
//        Value = 50,
//        Weight = 4,
//        Volume = 6,
//        IsMandatory = true
//    },

//    new Product
//    {
//        ProductID = 3,
//        ProductName = "Product C",
//        Value = 70,
//        Weight = 5,
//        Volume = 5,
//        IsMandatory = false
//    },

//    new Product
//    {
//        ProductID = 4,
//        ProductName = "Product D",
//        Value = 30,
//        Weight = 3,
//        Volume = 3,
//        IsMandatory = false
//    }
//};

//List<Truck> trucks = new List<Truck>
//{
//    new Truck
//    {
//        TruckID = 1,
//        TruckName = "Truck 1",
//        MaxWeight = 10,
//        MaxVolume = 10
//    },

//    new Truck
//    {
//        TruckID = 2,
//        TruckName = "Truck 2",
//        MaxWeight = 10,
//        MaxVolume = 10
//    }
//};

//ContainerOptimizer optimizer = new ContainerOptimizer();

//var options = new ContainerOptimizer.OptimizerOptions
//{
//    MaxStatesPerLayer = 250000,
//    MaxExecutionMilliseconds = 30000
//};

//OptimizationResult result = optimizer.Optimize(
//    products,
//    trucks,
//    options
//);

//Console.WriteLine(
//    System.Text.Json.JsonSerializer.Serialize(
//        result,
//        new System.Text.Json.JsonSerializerOptions
//        {
//            WriteIndented = true
//        }
//    )
//);




// WAREHOUSE ALLOCATION TEST

//var products = new List<Product>
//{
//    new Product
//    {
//        ProductID = 1,
//        ProductName = "Existing Product",
//        Value = 1000,
//        Weight = 100,
//        Volume = 10,
//        CompanyID = 1
//    },
//    new Product
//    {
//        ProductID = 2,
//        ProductName = "Incoming Product 1",
//        Value = 2000,
//        Weight = 200,
//        Volume = 20,
//        CompanyID = 1
//    },
//    new Product
//    {
//        ProductID = 3,
//        ProductName = "Incoming Product 2",
//        Value = 3000,
//        Weight = 150,
//        Volume = 15,
//        CompanyID = 2
//    }
//};

//var warehouses = new List<Warehouse>
//{
//    new Warehouse
//    {
//        WarehouseID = 1,
//        WarehouseName = "Warehouse A",
//        MaxWeight = 1000,
//        MaxVolume = 100
//    },
//    new Warehouse
//    {
//        WarehouseID = 2,
//        WarehouseName = "Warehouse B",
//        MaxWeight = 1000,
//        MaxVolume = 100
//    }
//};

//var companyAllocations = new List<WarehouseCompanyAllocation>
//{
//    new WarehouseCompanyAllocation
//    {
//        WarehouseID = 1,
//        CompanyID = 1,
//        WeightAllocation = 500,
//        VolumeAllocation = 50
//    },
//    new WarehouseCompanyAllocation
//    {
//        WarehouseID = 2,
//        CompanyID = 2,
//        WeightAllocation = 500,
//        VolumeAllocation = 50
//    }
//};

//var inventory = new List<WarehouseInventory>
//{
//    new WarehouseInventory
//    {
//        WarehouseID = 1,
//        ProductID = 1,
//        CompanyID = 1,
//        Quantity = 1
//    }
//};

//// Simulated ContainerOptimizer Output
//var optimizationResult = new OptimizationResult
//{
//    Success = true,
//    IsOptimal = true,
//    Status = "Optimal",
//    Message = "Container allocation successful.",

//    Trucks = new List<TruckResult>
//    {
//        new TruckResult
//        {
//            TruckID = 5,
//            TruckName = "Cargo Container 05",
//            MaxWeight = 1200,
//            MaxVolume = 40,
//            UsedWeight = 200,
//            UsedVolume = 20,
//            RemainingWeight = 1000,
//            RemainingVolume = 20,

//            Products = new List<AllocatedProductResult>
//            {
//                new AllocatedProductResult
//                {
//                    ProductID = 2,
//                    ProductName = "Incoming Product 1",
//                    Value = 2000,
//                    Weight = 200,
//                    Volume = 20
//                }
//            }
//        },
//        new TruckResult
//        {
//            TruckID = 6,
//            TruckName = "Cargo Container 06",
//            MaxWeight = 1350,
//            MaxVolume = 40,
//            UsedWeight = 150,
//            UsedVolume = 15,
//            RemainingWeight = 1200,
//            RemainingVolume = 25,

//            Products = new List<AllocatedProductResult>
//            {
//                new AllocatedProductResult
//                {
//                    ProductID = 3,
//                    ProductName = "Incoming Product 2",
//                    Value = 3000,
//                    Weight = 150,
//                    Volume = 15
//                }
//            }
//        }
//    }
//};

//GlobalWarehouseAllocator globalWarehouseAllocator = new GlobalWarehouseAllocator();
//// Run Warehouse DP
//var warehouseResult = globalWarehouseAllocator.Allocate(
//    optimizationResult,
//    warehouses,
//    companyAllocations,
//    inventory,
//    products
//);

//// Print Result
//Console.WriteLine("\n========== WAREHOUSE OPTIMIZATION RESULT ==========");

//Console.WriteLine($"Success: {warehouseResult.Success}");
//Console.WriteLine($"Message: {warehouseResult.Message}");

//Console.WriteLine("\n--- Product Warehouse Allocation ---");

//foreach (var allocation in warehouseResult.ProductWarehouseMap)
//{
//    var warehouse = warehouses.FirstOrDefault(
//        x => x.WarehouseID == allocation.Value
//    );

//    var product = products.FirstOrDefault(
//        x => x.ProductID == allocation.Key
//    );

//    Console.WriteLine(
//        $"Product: {product?.ProductName} | Warehouse: {warehouse?.WarehouseName}"
//    );
//}

//Console.WriteLine("\n--- Unallocated Products ---");

//foreach (var productId in warehouseResult.UnallocatedProductIds)
//{
//    Console.WriteLine($"Product ID: {productId}");
//}

//Console.WriteLine("\n--- DP Statistics ---");

//Console.WriteLine($"Generated Transitions: {warehouseResult.GeneratedTransitions}");
//Console.WriteLine($"Maximum States: {warehouseResult.MaxStatesInLayer}");

//Console.WriteLine($"Weight Utilization: {warehouseResult.WeightUtilizationPercent}%");
//Console.WriteLine($"Volume Utilization: {warehouseResult.VolumeUtilizationPercent}%");
//Console.WriteLine($"Balanced Utilization: {warehouseResult.BalancedUtilizationPercent}%");

//Console.WriteLine("====================================================");    