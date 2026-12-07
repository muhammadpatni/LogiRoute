using LogiRoute.Models;
using LogiRoute.Algorithms;
using LogiRoute.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace LogiRoute.Controllers
{
    /// <summary>
    /// Complete 3-Tier Shipment Optimization:
    /// 1. Container Optimization (DP) - Products ? Trucks
    /// 2. Warehouse Optimization (DP) - Trucks ? Warehouses with Company Allocation & Relocation
    /// 3. Travel Optimization (Floyd-Warshall) - Warehouses ? Routes with Minimum Cost
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    public class ShipmentOptimizationController : ControllerBase
    {
        private readonly WarehouseDataService _dataService;
        private readonly ILogger<ShipmentOptimizationController> _logger;

        public ShipmentOptimizationController(
            WarehouseDataService dataService,
            ILogger<ShipmentOptimizationController> logger)
        {
            _dataService = dataService;
            _logger = logger;
        }

        /// <summary>
        /// Complete 3-Tier Optimization Pipeline
        /// Input: Products, Trucks, Warehouses, Company Allocations
        /// Output: Optimized Routes with Relocations & Travel Costs
        /// </summary>
        [HttpPost("optimize-shipment")]
        public async Task<ActionResult<ShipmentOptimizationResponse>> OptimizeShipment(
            [FromBody] ShipmentOptimizationRequest? request,
            CancellationToken cancellationToken)
        {
            if (request == null)
                return BadRequest(new { success = false, message = "Request body required" });

            try
            {
                _logger.LogInformation("Starting 3-tier shipment optimization for {ProductCount} products and {TruckCount} trucks",
                    request.Products?.Count ?? 0, request.Trucks?.Count ?? 0);

                // ============================================================
                // TIER 1: CONTAINER OPTIMIZATION (Dynamic Programming)
                // ============================================================
                _logger.LogInformation("TIER 1: Starting container optimization...");

                var containerOptimizer = new ContainerOptimizer();
                var containerOptions = new ContainerOptimizer.OptimizerOptions
                {
                    MaxStatesPerLayer = request.Options?.MaxStatesPerLayer ?? 120000,
                    MaxExecutionMilliseconds = request.Options?.MaxExecutionMilliseconds ?? 60000
                };

                var containerResult = containerOptimizer.Optimize(
                    request.Products ?? new List<Product>(),
                    request.Trucks ?? new List<Truck>(),
                    containerOptions);

                if (!containerResult.Success)
                {
                    _logger.LogWarning("Container optimization failed: {Message}", containerResult.Message);
                    return BadRequest(new { success = false, message = containerResult.Message, tier = "Container" });
                }

                _logger.LogInformation("TIER 1 ?: Container optimization completed in {Ms}ms", containerResult.ExecutionMilliseconds);

                // ============================================================
                // TIER 2: WAREHOUSE OPTIMIZATION (Dynamic Programming)
                // ============================================================
                _logger.LogInformation("TIER 2: Starting warehouse allocation with DP...");

                // Load warehouse and company data from database
                var allWarehouses = await _dataService.LoadAllWarehousesAsync(cancellationToken);
                var companyAllocations = await _dataService.LoadCompanyAllocationsAsync(null, cancellationToken);
                var inventory = await _dataService.LoadWarehouseInventoryAsync(null, cancellationToken);
                var allProducts = await _dataService.LoadAllProductsAsync(cancellationToken);
                var roadEdges = await _dataService.LoadRoadEdgesAsync(cancellationToken);

                var selectedWarehouseIds = request.WarehouseIDs?.ToHashSet() ?? new HashSet<int>();
                var selectedWarehouses = allWarehouses
                    .Where(w => selectedWarehouseIds.Contains(w.WarehouseID))
                    .ToList();

                if (selectedWarehouses.Count == 0)
                {
                    _logger.LogWarning("No selected warehouses found in request");
                    return BadRequest(new { success = false, message = "No selected warehouses provided", tier = "Warehouse" });
                }

                // Apply warehouse allocation optimization
                var warehouseOptimizer = new WarehouseOptimizer();
                var (warehouseSuccess, warehouseMessage, assignments, relocations, truckTargets, truckRelocations, warehouseAnalysis) =
                    warehouseOptimizer.Optimize(
                        containerResult,
                        selectedWarehouses,
                        companyAllocations.Where(c => selectedWarehouseIds.Contains(c.WarehouseID)).ToList(),
                        inventory.Where(i => selectedWarehouseIds.Contains(i.WarehouseID)).ToList(),
                        allProducts,
                        maxStatesPerLayer: containerOptions.MaxStatesPerLayer);

                if (!warehouseSuccess)
                {
                    _logger.LogWarning("Warehouse optimization failed: {Message}", warehouseMessage);
                    return BadRequest(new { success = false, message = warehouseMessage, tier = "Warehouse" });
                }

                _logger.LogInformation("TIER 2 ?: Warehouse optimization completed in {Ms}ms with {RelocationCount} relocations",
                    warehouseAnalysis.ExecutionMilliseconds, relocations.Count);

                // ============================================================
                // TIER 3: TRAVEL OPTIMIZATION (Floyd-Warshall)
                // ============================================================
                _logger.LogInformation("TIER 3: Starting travel optimization with Floyd-Warshall...");

                // Update container result with warehouse targets and relocations
                containerResult.Warehouses = selectedWarehouses;
                foreach (var truck in containerResult.Trucks)
                {
                    if (truckTargets.TryGetValue(truck.TruckID, out var targets))
                        truck.TargetWarehouseIDs = targets;

                    if (truckRelocations.TryGetValue(truck.TruckID, out var relos))
                        truck.TruckRelocations = relos.Cast<Models.RelocationDetail>().ToList();
                }

                containerResult.Relocations = relocations.Cast<Models.RelocationDetail>().ToList();

                // Compute all-pairs shortest paths and optimize routes
                var routeOptimizer = new AdvancedRouteOptimizer();
                var (routeSuccess, routeMessage, routingAnalysis) = routeOptimizer.OptimizeRoutes(
                    containerResult,
                    allWarehouses,
                    roadEdges,
                    relocations);

                if (!routeSuccess)
                {
                    _logger.LogWarning("Route optimization failed: {Message}", routeMessage);
                    return BadRequest(new { success = false, message = routeMessage, tier = "Routing" });
                }

                _logger.LogInformation("TIER 3 ?: Travel optimization completed in {Ms}ms with {VertexCount} vertices",
                    routingAnalysis.ExecutionMilliseconds, routingAnalysis.TotalVertices);

                // ============================================================
                // BUILD FINAL RESPONSE
                // ============================================================

                var response = new ShipmentOptimizationResponse
                {
                    Success = true,
                    Message = "Shipment fully optimized through all 3 tiers",
                    ShipmentID = Guid.NewGuid().ToString("D"),

                    // Tier 1 Results
                    ContainerOptimization = new TierResult
                    {
                        Success = containerResult.Success,
                        Status = containerResult.Status,
                        Message = containerResult.Message,
                        ExecutionMilliseconds = containerResult.ExecutionMilliseconds,
                        ProcessedItems = containerResult.ProcessedProducts,
                        GeneratedStates = containerResult.GeneratedTransitions
                    },

                    // Tier 2 Results
                    WarehouseOptimization = new TierResult
                    {
                        Success = warehouseSuccess,
                        Status = warehouseAnalysis.Status,
                        Message = warehouseAnalysis.Message,
                        ExecutionMilliseconds = warehouseAnalysis.ExecutionMilliseconds,
                        ProcessedItems = warehouseAnalysis.ProcessedProducts,
                        GeneratedStates = warehouseAnalysis.GeneratedTransitions
                    },

                    // Tier 3 Results
                    TravelOptimization = new TierResult
                    {
                        Success = routeSuccess,
                        Status = routingAnalysis.Status,
                        Message = routingAnalysis.Message,
                        ExecutionMilliseconds = routingAnalysis.ExecutionMilliseconds,
                        ProcessedItems = routingAnalysis.TotalVertices,
                        GeneratedStates = routingAnalysis.TotalEdges
                    },

                    // Allocations
                    ProductWarehouseAssignments = assignments,
                    Relocations = relocations,

                    // Trucks with optimized routes
                    Trucks = containerResult.Trucks.Select(t => new OptimizedTruckInfo
                    {
                        TruckID = t.TruckID,
                        TruckName = t.TruckName,
                        TotalValue = t.TotalValue,
                        WeightUtilization = t.WeightUtilizationPercent,
                        VolumeUtilization = t.VolumeUtilizationPercent,
                        ProductCount = t.Products?.Count ?? 0,
                        TargetWarehouses = t.TargetWarehouseIDs ?? new List<int>(),
                        RelocationCount = t.TruckRelocations?.Count ?? 0,
                        RouteDistance = t.ShortestRouteDistance,
                        RouteCost = t.EstimatedRouteCost,
                        RouteLegs = t.RouteLegs ?? new List<Models.RouteLeg>()
                    }).ToList(),

                    // Statistics
                    TotalShipmentValue = containerResult.TotalValue,
                    TotalWeightUtilization = containerResult.WeightUtilizationPercent,
                    TotalVolumeUtilization = containerResult.VolumeUtilizationPercent,
                    TotalDistanceKM = containerResult.Trucks.Sum(t => t.ShortestRouteDistance),
                    TotalRouteCost = containerResult.Trucks.Sum(t => t.EstimatedRouteCost),
                    TotalRelocationCost = (decimal)relocations.Sum(r => r.ShortestPathCost),
                    UnallocatedProductCount = warehouseAnalysis.UnallocatedCount
                };

                _logger.LogInformation("? Shipment optimization complete! ShipmentID: {ShipmentID}, " +
                    "Value: {Value:C}, Distance: {Distance:F2}km, Cost: {Cost:C}",
                    response.ShipmentID, response.TotalShipmentValue, response.TotalDistanceKM, response.TotalRouteCost);

                return Ok(response);
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Database error during shipment optimization");
                return StatusCode(500, new { success = false, message = "Database error occurred", error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during shipment optimization");
                return StatusCode(500, new { success = false, message = "Optimization failed", error = ex.Message });
            }
        }
    }

    // ============================================================
    // REQUEST/RESPONSE MODELS
    // ============================================================

    public class ShipmentOptimizationRequest
    {
        public List<Product>? Products { get; set; }
        public List<Truck>? Trucks { get; set; }
        public List<int>? WarehouseIDs { get; set; }
        public OptimizationOptions? Options { get; set; }
    }

    public class OptimizationOptions
    {
        public long MaxStatesPerLayer { get; set; } = 120000;
        public long MaxExecutionMilliseconds { get; set; } = 60000;
    }

    public class ShipmentOptimizationResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string ShipmentID { get; set; } = string.Empty;

        // Tier-by-tier results
        public TierResult? ContainerOptimization { get; set; }
        public TierResult? WarehouseOptimization { get; set; }
        public TierResult? TravelOptimization { get; set; }

        // Final allocations
        public List<Models.ProductWarehouseAssignment> ProductWarehouseAssignments { get; set; } = new();
        public List<Models.RelocationDetail> Relocations { get; set; } = new();

        // Optimized truck routes
        public List<OptimizedTruckInfo> Trucks { get; set; } = new();

        // Summary statistics
        public decimal TotalShipmentValue { get; set; }
        public decimal TotalWeightUtilization { get; set; }
        public decimal TotalVolumeUtilization { get; set; }
        public double TotalDistanceKM { get; set; }
        public decimal TotalRouteCost { get; set; }
        public decimal TotalRelocationCost { get; set; }
        public int UnallocatedProductCount { get; set; }
    }

    public class TierResult
    {
        public bool Success { get; set; }
        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public long ExecutionMilliseconds { get; set; }
        public long ProcessedItems { get; set; }
        public long GeneratedStates { get; set; }
    }

    public class OptimizedTruckInfo
    {
        public int TruckID { get; set; }
        public string TruckName { get; set; } = string.Empty;
        public decimal TotalValue { get; set; }
        public decimal WeightUtilization { get; set; }
        public decimal VolumeUtilization { get; set; }
        public int ProductCount { get; set; }
        public List<int> TargetWarehouses { get; set; } = new();
        public int RelocationCount { get; set; }
        public double RouteDistance { get; set; }
        public decimal RouteCost { get; set; }
        public List<Models.RouteLeg> RouteLegs { get; set; } = new();
    }
}
