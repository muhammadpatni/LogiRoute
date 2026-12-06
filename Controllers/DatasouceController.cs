using LogiRoute.Algorithms;
using LogiRoute.Models;
using LogiRoute.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace LogiRoute.Controllers
{
    [ApiController]
    [Route("Datasouce")]
    public class DatasouceController : ControllerBase
    {
        private readonly WarehouseDataService _dataService;
        private readonly ShipmentCommitService _commitService;
        private readonly ILogger<DatasouceController> _logger;

        public DatasouceController(
            WarehouseDataService dataService,
            ShipmentCommitService commitService,
            ILogger<DatasouceController> logger)
        {
            _dataService = dataService;
            _commitService = commitService;
            _logger = logger;
        }

        [HttpPost]
        public async Task<IActionResult> GetData([FromBody] GetDataRequest? request, CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "A data request is required." });
            if (!string.IsNullOrWhiteSpace(request.Whereclause))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Ad-hoc where clauses are not supported." });

            try
            {
                var result = await _dataService.GetTableRowsAsync(request.tablename, request.Whereclause, cancellationToken);
                return Ok(result);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = ex.Message });
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database error while returning table rows for {TableName}.", request.tablename);
                return StatusCode(500, new { Success = false, Status = "DatabaseError", Message = "Database error occurred." });
            }
            catch (InvalidOperationException ex) when (IsDatabaseConfigurationError(ex))
            {
                _logger.LogError(ex, "Database configuration is incomplete while returning table rows for {TableName}.", request.tablename);
                return StatusCode(500, new { Success = false, Status = "DatabaseConfigurationError", Message = "Set ConnectionStrings:DefaultConnection and SQL credentials (SqlServer:UserId and SqlServer:Password) in User Secrets or environment variables, then restart the backend." });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Database operation failed while returning table rows for {TableName}.", request.tablename);
                return StatusCode(500, new { Success = false, Status = "DatabaseError", Message = "The database operation could not be completed. Check server logs." });
            }
        }

        // ==========================================
        // ENDPOINT 1: CONTAINER OPTIMIZATION (DP)
        // ==========================================
        [HttpPost("Optimize")]
        public ActionResult<OptimizationResult> Optimize([FromBody] OptimizationRequest? request)
        {
            if (request == null)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Request body is required." });
            if (request.Products == null || request.Products.Count == 0 || request.Trucks == null || request.Trucks.Count == 0)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "At least one product and one truck are required." });
            if (request.Warehouses == null || request.Warehouses.Count == 0)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "At least one selected warehouse is required." });
            if (request.Products.Any(product => product == null) || request.Trucks.Any(truck => truck == null) || request.Warehouses.Any(warehouse => warehouse == null))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Products, trucks and warehouses cannot contain null entries." });
            if (request.Products.Any(product => product.ProductID <= 0 || product.CompanyID <= 0 || product.Weight < 0 || product.Volume < 0 || product.Value < 0))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Product IDs and company IDs must be positive; weight, volume and value cannot be negative." });
            if (request.Trucks.Any(truck => truck.TruckID <= 0 || truck.MaxWeight <= 0 || truck.MaxVolume <= 0))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Truck IDs and capacities must be positive." });
            if (request.Warehouses.Any(warehouse => warehouse.WarehouseID <= 0 || warehouse.MaxWeight <= 0 || warehouse.MaxVolume <= 0))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Warehouse IDs and capacities must be positive." });
            if (request.Products.Select(product => product.ProductID).Distinct().Count() != request.Products.Count ||
                request.Trucks.Select(truck => truck.TruckID).Distinct().Count() != request.Trucks.Count ||
                request.Warehouses.Select(warehouse => warehouse.WarehouseID).Distinct().Count() != request.Warehouses.Count)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "ProductID, TruckID and WarehouseID values must be unique." });
            if (request.Options != null &&
                (request.Options.MaxStatesPerLayer < 1 || request.Options.MaxStatesPerLayer > 250000 ||
                 request.Options.MaxExecutionMilliseconds < 1 || request.Options.MaxExecutionMilliseconds > 60000))
                return BadRequest(new { Success = false, Status = "InvalidOptions", Message = "Options must use MaxStatesPerLayer 1-250000 and MaxExecutionMilliseconds 1-60000." });

            var options = new ContainerOptimizer.OptimizerOptions
            {
                MaxStatesPerLayer = request.Options?.MaxStatesPerLayer ?? 120000,
                MaxExecutionMilliseconds = request.Options?.MaxExecutionMilliseconds ?? 60000
            };

            OptimizationResult result = new ContainerOptimizer().Optimize(request.Products, request.Trucks, options);
            if (!result.Success)
                return BadRequest(result);

            result.Warehouses = request.Warehouses;
            result.ShipmentID = Guid.NewGuid().ToString("D");
            return Ok(result);
        }

        // ==========================================
        // ENDPOINT 2: WAREHOUSE DP ALLOCATION + RELOCATION
        // ==========================================
        [HttpPost("Warehouse")]
        public async Task<ActionResult<OptimizationResult>> OptimizeWarehouse(
            [FromBody] OptimizationResult? request,
            CancellationToken cancellationToken)
        {
            if (request == null || !request.Success)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "A successful container optimization result is required." });
            if (request.Warehouses == null || request.Warehouses.Count == 0 || request.Trucks == null || request.Trucks.Count == 0 ||
                request.Warehouses.Any(warehouse => warehouse == null) || request.Trucks.Any(truck => truck == null))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "Selected warehouses and truck allocation data are required and cannot contain null entries." });
            if (!Guid.TryParse(request.ShipmentID, out _))
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "A valid ShipmentID from /Optimize is required." });

            var incomingProducts = request.Trucks
                .Where(truck => truck.Products != null)
                .SelectMany(truck => truck.Products)
                .ToList();
            var incomingProductDetails = incomingProducts
                .GroupBy(product => product.ProductID)
                .ToDictionary(group => group.Key, group => group.First());
            if (incomingProducts.Count != incomingProductDetails.Count)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "The container result contains duplicate product allocations." });

            var selectedWarehouseIDs = request.Warehouses.Select(warehouse => warehouse.WarehouseID).ToHashSet();
            try
            {
                Task<List<Truck>> containerMasterTask = _dataService.LoadAllTrucksAsync(cancellationToken);
                Task<List<Product>> productsTask = _dataService.LoadAllProductsAsync(cancellationToken);
                Task<List<WarehouseInventory>> inventoryTask = _dataService.LoadWarehouseInventoryAsync(null, cancellationToken);
                Task<List<WarehouseCompanyAllocation>> allocationsTask = _dataService.LoadCompanyAllocationsAsync(null, cancellationToken);
                Task<List<Warehouse>> warehousesTask = _dataService.LoadAllWarehousesAsync(cancellationToken);
                Task<List<RoadEdge>> roadsTask = _dataService.LoadRoadEdgesAsync(cancellationToken);
                await Task.WhenAll(containerMasterTask, productsTask, inventoryTask, allocationsTask, warehousesTask, roadsTask);

                var containerMaster = await containerMasterTask;
                var allProducts = await productsTask;
                var inventory = await inventoryTask;
                var companyAllocations = await allocationsTask;
                var allWarehouses = await warehousesTask;
                var roadEdges = await roadsTask;
                var productById = allProducts.ToDictionary(product => product.ProductID);
                var warehouseById = allWarehouses.ToDictionary(warehouse => warehouse.WarehouseID);
                var containerById = containerMaster.ToDictionary(container => container.TruckID);
                var missingWarehouses = selectedWarehouseIDs.Where(id => !warehouseById.ContainsKey(id)).OrderBy(id => id).ToList();
                if (missingWarehouses.Count > 0)
                    return BadRequest(new { Success = false, Status = "MissingWarehouse", Message = "Some selected warehouses were not found in the Warehouses master.", MissingWarehouseIDs = missingWarehouses });
                var missingTrucks = request.Trucks.Where(truck => !containerById.ContainsKey(truck.TruckID)).Select(truck => truck.TruckID).OrderBy(id => id).ToList();
                if (missingTrucks.Count > 0)
                    return BadRequest(new { Success = false, Status = "MissingTruck", Message = "Some selected trucks were not found in the Containers master.", MissingTruckIDs = missingTrucks });

                foreach (var warehouse in request.Warehouses)
                {
                    var master = warehouseById[warehouse.WarehouseID];
                    if (warehouse.MaxWeight != master.MaxWeight || warehouse.MaxVolume != master.MaxVolume)
                        return BadRequest(new { Success = false, Status = "WarehouseCapacityMismatch", Message = $"Selected capacity for warehouse {warehouse.WarehouseID} differs from the Warehouses master." });
                    warehouse.WarehouseName = master.WarehouseName;
                }

                foreach (var truck in request.Trucks)
                {
                    var master = containerById[truck.TruckID];
                    if (truck.MaxWeight != master.MaxWeight || truck.MaxVolume != master.MaxVolume)
                        return BadRequest(new { Success = false, Status = "TruckCapacityMismatch", Message = $"Selected capacity for truck {truck.TruckID} differs from the Containers master." });
                    truck.TruckName = master.TruckName;
                    if (truck.Products == null || truck.Products.Any(product => product == null))
                        return BadRequest(new { Success = false, Status = "InvalidInput", Message = $"Truck {truck.TruckID} has missing product data." });
                    long actualWeight = truck.Products.Sum(product => (long)product.Weight);
                    long actualVolume = truck.Products.Sum(product => (long)product.Volume);
                    decimal actualValue = truck.Products.Sum(product => product.Value);
                    if (actualWeight != truck.UsedWeight || actualVolume != truck.UsedVolume || actualValue != truck.TotalValue ||
                        actualWeight > master.MaxWeight || actualVolume > master.MaxVolume)
                        return BadRequest(new { Success = false, Status = "InvalidContainerResult", Message = $"Truck {truck.TruckID} used totals do not match its products or exceed master capacity." });
                }

                var missingProducts = incomingProductDetails.Keys.Where(id => !productById.ContainsKey(id)).OrderBy(id => id).ToList();
                if (missingProducts.Count > 0)
                {
                    request.Success = false;
                    request.Status = "MissingProduct";
                    request.Message = "Some incoming products were not found in the Products master.";
                    request.UnallocatedProductIds = missingProducts;
                    request.UnallocatedProductReasons = missingProducts.ToDictionary(id => id, _ => "ProductID is missing from Products master.");
                    return BadRequest(request);
                }

                var mismatchedProducts = incomingProducts
                    .Where(product =>
                    {
                        var master = productById[product.ProductID];
                        return product.CompanyID != master.CompanyID || product.Weight != master.Weight ||
                            product.Volume != master.Volume || product.Value != master.Value;
                    })
                    .Select(product => product.ProductID)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();
                if (mismatchedProducts.Count > 0)
                {
                    request.Success = false;
                    request.Status = "ProductMasterMismatch";
                    request.Message = "Incoming product company, weight, volume or value differs from the Products master.";
                    request.UnallocatedProductIds = mismatchedProducts;
                    request.UnallocatedProductReasons = mismatchedProducts.ToDictionary(id => id, _ => "Container result product metadata does not match Products master.");
                    return BadRequest(request);
                }
                foreach (var product in incomingProducts)
                    product.ProductName = productById[product.ProductID].ProductName;
                foreach (var product in allProducts)
                {
                    if (incomingProductDetails.TryGetValue(product.ProductID, out var incoming))
                        product.IsMandatory = incoming.IsMandatory;
                }

                var router = new FloydWarshallRouter();
                var routingSeed = new OptimizationResult
                {
                    Success = true,
                    Warehouses = request.Warehouses,
                    Trucks = request.Trucks.Select(truck => new TruckResult { TruckID = truck.TruckID }).ToList()
                };
                var preparedRouting = router.ComputeRoutes(routingSeed, allWarehouses, roadEdges);
                if (!preparedRouting.Success)
                {
                    request.Success = false;
                    request.Status = preparedRouting.Status;
                    request.Message = preparedRouting.Message;
                    request.RoutingAnalysis = preparedRouting;
                    return BadRequest(request);
                }
                request.ShortestDistances = routingSeed.ShortestDistances;

                var allocation = new GlobalWarehouseAllocator().Allocate(
                    request,
                    request.Warehouses,
                    companyAllocations,
                    inventory,
                    allProducts,
                    shortestDistances: request.ShortestDistances,
                    relocationWarehouses: allWarehouses);
                if (!allocation.Success)
                {
                    request.Success = false;
                    request.Status = allocation.Analysis.Status;
                    request.Message = allocation.Message;
                    request.WarehouseAnalysis = allocation.Analysis;
                    request.UnallocatedProductIds = allocation.UnallocatedProductIds;
                    request.UnallocatedProductReasons = allocation.Analysis.UnallocatedProductReasons;
                    request.WarehouseAllocations = new List<ProductWarehouseAssignment>();
                    request.Relocations = new List<RelocationDetail>();
                    request.ProductWarehouseMap = new Dictionary<int, int>();
                    request.RoutingAnalysis = preparedRouting;
                    return BadRequest(request);
                }

                request.ProductWarehouseMap = allocation.ProductWarehouseMap;
                request.WarehouseAllocations = allocation.WarehouseAllocations;
                request.UnallocatedProductIds = allocation.UnallocatedProductIds;
                request.UnallocatedProductReasons = new Dictionary<int, string>();
                request.Relocations = allocation.Relocations;
                request.WarehouseAnalysis = allocation.Analysis;
                request.Success = true;
                request.Status = "WarehouseAllocated";
                request.Message = allocation.Message;

                foreach (var truck in request.Trucks)
                {
                    truck.TargetWarehouseIDs = allocation.TruckWarehouses.TryGetValue(truck.TruckID, out var warehouseIds)
                        ? warehouseIds
                        : new List<int>();
                    truck.TruckRelocations = allocation.TruckRelocations.TryGetValue(truck.TruckID, out var relocations)
                        ? relocations
                        : new List<RelocationDetail>();
                }

                var routing = router.ComputeRoutes(request, allWarehouses, roadEdges);
                routing.ExecutionMilliseconds += preparedRouting.ExecutionMilliseconds;
                routing.TotalOperations += preparedRouting.TotalOperations;
                routing.GrowthFormula = $"{routing.TotalOperations:N0} finite Floyd-Warshall relaxations across route preparation and final routing.";
                request.RoutingAnalysis = routing;
                if (!routing.Success)
                {
                    request.Success = false;
                    request.Status = routing.Status;
                    request.Message = routing.Message;
                    request.ProductWarehouseMap = new Dictionary<int, int>();
                    request.WarehouseAllocations = new List<ProductWarehouseAssignment>();
                    request.Relocations = new List<RelocationDetail>();
                    if (request.WarehouseAnalysis != null)
                    {
                        request.WarehouseAnalysis.Success = false;
                        request.WarehouseAnalysis.Status = "RouteUnavailable";
                        request.WarehouseAnalysis.Message = routing.Message;
                    }
                    foreach (var truck in request.Trucks)
                    {
                        truck.TargetWarehouseIDs = new List<int>();
                        truck.TruckRelocations = new List<RelocationDetail>();
                        truck.ShortestRouteWarehouseIDs = new List<int>();
                        truck.RouteLegs = new List<RouteLeg>();
                        truck.ShortestRouteDistance = 0;
                        truck.EstimatedRouteCost = 0;
                    }
                    return BadRequest(request);
                }

                return Ok(request);
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database error during warehouse allocation for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseError", Message = "Database error during warehouse allocation." });
            }
            catch (ArgumentException ex)
            {
                _logger.LogError(ex, "Invalid warehouse allocation data for shipment {ShipmentID}.", request.ShipmentID);
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = ex.Message });
            }
            catch (InvalidOperationException ex) when (IsDatabaseConfigurationError(ex))
            {
                _logger.LogError(ex, "Database connection settings are incomplete for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseConfigurationError", Message = "Set ConnectionStrings:DefaultConnection and SQL credentials (SqlServer:UserId and SqlServer:Password) in User Secrets or environment variables, then restart the backend." });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Warehouse allocation could not be completed for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "WarehouseAllocationError", Message = "Warehouse allocation could not be completed. Check configured database schema and application logs." });
            }
            catch (FormatException ex)
            {
                _logger.LogError(ex, "Database values could not be mapped during warehouse allocation for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseSchemaError", Message = "Database data did not match the expected warehouse schema." });
            }
            catch (InvalidCastException ex)
            {
                _logger.LogError(ex, "Database types could not be mapped during warehouse allocation for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseSchemaError", Message = "Database data types did not match the expected warehouse schema." });
            }
            catch (IndexOutOfRangeException ex)
            {
                _logger.LogError(ex, "A required database column was missing during warehouse allocation for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseSchemaError", Message = "A required database column was missing from the warehouse schema." });
            }
        }

        // ==========================================
        // ENDPOINT 3: FLOYD-WARSHALL ROUTING + DB COMMIT
        // ==========================================
        [HttpPost("Commit")]
        [HttpPost("RouteAndCommit")]
        public async Task<ActionResult<OptimizationResult>> CommitAndRoute(
            [FromBody] OptimizationResult? request,
            CancellationToken cancellationToken)
        {
            if (request == null || !request.Success || request.WarehouseAnalysis?.Success != true || request.RoutingAnalysis?.Success != true)
                return BadRequest(new { Success = false, Status = "InvalidInput", Message = "A successful, routed warehouse result is required before commit." });

            try
            {
                ShipmentCommitResult commit = await _commitService.CommitToDatabaseAsync(request, cancellationToken);
                request.IsCommitted = true;
                request.Success = true;
                request.Status = "Committed";
                request.Message = commit.AlreadyCommitted
                    ? "This shipment was already committed; inventory was not changed again."
                    : "Warehouse allocations and relocations committed successfully.";
                var routingAnalysis = request.RoutingAnalysis!;
                routingAnalysis.IsCommitted = true;
                routingAnalysis.CommitMilliseconds = commit.ExecutionMilliseconds;
                routingAnalysis.Status = "Committed";
                routingAnalysis.Message = request.Message;
                return Ok(request);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { Success = false, Status = "InvalidCommit", Message = ex.Message });
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database error while committing shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseError", Message = "Database transaction failed; no inventory changes were committed." });
            }
            catch (InvalidOperationException ex) when (IsDatabaseConfigurationError(ex))
            {
                _logger.LogError(ex, "Database connection settings are incomplete for shipment {ShipmentID}.", request.ShipmentID);
                return StatusCode(500, new { Success = false, Status = "DatabaseConfigurationError", Message = "Set ConnectionStrings:DefaultConnection and SQL credentials (SqlServer:UserId and SqlServer:Password) in User Secrets or environment variables, then restart the backend." });
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogError(ex, "Commit preconditions failed for shipment {ShipmentID}.", request.ShipmentID);
                return Conflict(new { Success = false, Status = "CommitConflict", Message = "Inventory or commit state no longer matches this plan; the transaction was rolled back." });
            }
        }

        private static bool IsDatabaseConfigurationError(InvalidOperationException exception) =>
            exception.Message is
                "ConnectionStrings:DefaultConnection is not configured." or
                "Both SqlServer:UserId and SqlServer:Password must be configured." or
                "Configure SQL credentials in User Secrets or environment variables.";
    }
}
