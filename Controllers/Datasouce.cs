using LogiRoute.Algorithms;
using LogiRoute.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;

namespace LogiRoute.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class Datasouce : ControllerBase
    {
        [HttpPost]
        public IActionResult getdata([FromBody] GetData getdata)
        {
            try
            {
                DataTable dt = DbManagement.GetData(
                    getdata.tablename,
                    getdata.Whereclause
                );

                var result = dt.AsEnumerable()
                    .Select(row => dt.Columns.Cast<DataColumn>()
                        .ToDictionary(
                            col => col.ColumnName,
                            col => row[col] == DBNull.Value
                                ? null
                                : row[col]
                        ))
                    .ToList();

                return Ok(result);
            }
            catch (SqlException ex)
            {
                return StatusCode(500, new
                {
                    Message = "Database error occured",
                    Error = ex.Message
                });
            }
        }

        // ==========================================
        // ENDPOINT 1: CONTAINER OPTIMIZATION (KEPT INTACT)
        // ==========================================
        [HttpPost("Optimize")]
        public ActionResult<OptimizationResult> Optimize(
            [FromBody] OptimizationRequest request)
        {
            if (request == null)
            {
                return BadRequest(new
                {
                    Success = false,
                    Message = "Request body is required."
                });
            }

            if (request.Products == null || request.Trucks == null)
            {
                return BadRequest(new
                {
                    Success = false,
                    Message = "Products and Trucks are required."
                });
            }

            if (request.Warehouses == null || request.Warehouses.Count == 0)
            {
                return BadRequest(new
                {
                    Success = false,
                    Message = "At least one selected warehouse is required."
                });
            }

            var options = new ContainerOptimizer.OptimizerOptions
            {
                MaxStatesPerLayer =
                    request.Options?.MaxStatesPerLayer ?? 250000,

                MaxExecutionMilliseconds =
                    request.Options?.MaxExecutionMilliseconds ?? 30000
            };

            var optimizer = new ContainerOptimizer();

            OptimizationResult result = optimizer.Optimize(
                request.Products,
                request.Trucks,
                options
            );

            if (!result.Success)
            {
                return BadRequest(result);
            }

            result.Warehouses = request.Warehouses;

            return Ok(result);
        }

        // ==========================================
        // ENDPOINT 2: DP WAREHOUSE ALLOCATION + RELOCATION + FLOYD-WARSHALL
        // ==========================================
        [HttpPost("Warehouse")]
        public ActionResult<OptimizationResult> OptimizeWarehouse([FromBody] OptimizationResult request)
        {
            try
            {
                if (request == null)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Container optimization result is required."
                    });
                }

                if (!request.Success)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Container optimization was not successful."
                    });
                }

                if (request.Warehouses == null || request.Warehouses.Count == 0)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Selected warehouses are missing."
                    });
                }

                if (request.Trucks == null || request.Trucks.Count == 0)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Truck allocation data is missing."
                    });
                }

                var incomingProductDetails = request.Trucks
                    .Where(x => x.Products != null)
                    .SelectMany(x => x.Products)
                    .GroupBy(x => x.ProductID)
                    .ToDictionary(
                        g => g.Key,
                        g => g.First()
                    );

                if (incomingProductDetails.Count == 0)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "No incoming products were allocated to trucks."
                    });
                }

                var selectedWarehouseIDs = request.Warehouses
                    .Select(x => x.WarehouseID)
                    .ToHashSet();

                DataTable productTable = DbManagement.GetData("Products");

                var allProducts = productTable.AsEnumerable()
                    .Select(row => new Product
                    {
                        ProductID = Convert.ToInt32(row["ProductID"]),
                        CompanyID = Convert.ToInt32(row["CompanyID"]),
                        ProductName = Convert.ToString(row["ProductName"]) ?? "",
                        Value = Convert.ToDecimal(row["Price"]),
                        Weight = Convert.ToInt32(row["Weight"]),
                        Volume = Convert.ToInt32(row["Volume"]),
                        IsMandatory = false
                    })
                    .ToList();

                foreach (var product in allProducts)
                {
                    if (incomingProductDetails.TryGetValue(
                        product.ProductID, out var incoming))
                    {
                        product.IsMandatory = incoming.IsMandatory;
                    }
                }

                var databaseProductIDs = allProducts
                    .Select(x => x.ProductID)
                    .ToHashSet();

                var missingProducts = incomingProductDetails.Keys
                    .Where(id => !databaseProductIDs.Contains(id))
                    .ToList();

                if (missingProducts.Count > 0)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Some incoming products were not found in database.",
                        MissingProductIDs = missingProducts
                    });
                }

                DataTable inventoryTable = DbManagement.GetData("WarehouseProducts");

                var inventory = inventoryTable.AsEnumerable()
                    .Select(row => new WarehouseInventory
                    {
                        WarehouseID = Convert.ToInt32(row["WarehouseID"]),
                        ProductID = Convert.ToInt32(row["ProductID"]),
                        CompanyID = Convert.ToInt32(row["CompanyID"]),
                        Quantity = Convert.ToInt32(row["Quantity"])
                    })
                    .Where(x => selectedWarehouseIDs.Contains(x.WarehouseID))
                    .ToList();

                DataTable allocationTable = DbManagement.GetData("WarehouseCompanyAllocation");

                var companyAllocations = allocationTable.AsEnumerable()
                    .Select(row => new WarehouseCompanyAllocation
                    {
                        WarehouseID = Convert.ToInt32(row["WarehouseID"]),
                        CompanyID = Convert.ToInt32(row["CompanyID"]),
                        WeightAllocation = Convert.ToInt32(row["AllocatedWeight"]),
                        VolumeAllocation = Convert.ToInt32(row["AllocatedVolume"])
                    })
                    .Where(x => selectedWarehouseIDs.Contains(x.WarehouseID))
                    .ToList();

                // Load road distances table (RoadID, FromWarehouseID, ToWarehouseID, DistanceKM)
                DataTable roadsTable = DbManagement.GetData("WarehouseRoads");

                var edgeDistances = new Dictionary<(int FromWarehouseID, int ToWarehouseID), double>();

                foreach (DataRow row in roadsTable.Rows)
                {
                    int fromId = Convert.ToInt32(row["FromWarehouseID"]);
                    int toId = Convert.ToInt32(row["ToWarehouseID"]);
                    double distKm = Convert.ToDouble(row["DistanceKM"]);

                    if (!edgeDistances.TryGetValue((fromId, toId), out double existingFwd) || distKm < existingFwd)
                        edgeDistances[(fromId, toId)] = distKm;

                    if (!edgeDistances.ContainsKey((toId, fromId)))
                        edgeDistances[(toId, fromId)] = distKm;
                }

                var allocator = new GlobalWarehouseAllocator();

                var res = allocator.AllocateWithRelocationAndRouting(
                    request,
                    request.Warehouses,
                    companyAllocations,
                    inventory,
                    allProducts,
                    edgeDistances
                );

                if (!res.Success)
                {
                    request.Success = false;
                    request.Message = res.Message;
                    request.Status = "NoFeasibleAllocation";
                    return BadRequest(request);
                }

                request.ProductWarehouseMap = res.ProductWarehouseMap;
                request.UnallocatedProductIds = res.UnallocatedProductIds;
                request.Relocations = res.Relocations;
                request.ShortestDistances = res.ShortestDistances;
                request.GeneratedTransitions = res.GeneratedTransitions;
                request.MaxStatesInLayer = res.MaxStatesInLayer;
                request.WeightUtilizationPercent = res.WeightUtilizationPercent;
                request.VolumeUtilizationPercent = res.VolumeUtilizationPercent;
                request.BalancedUtilizationPercent = res.BalancedUtilizationPercent;
                request.Message = res.Message;
                request.Status = res.UnallocatedProductIds.Count == 0
                    ? "Completed"
                    : "PartiallyAllocated";

                request.WarehouseAllocations = res.ProductWarehouseMap
                    .Select(kv =>
                    {
                        var prod = allProducts.First(p => p.ProductID == kv.Key);
                        var wh = request.Warehouses.First(w => w.WarehouseID == kv.Value);
                        var inc = incomingProductDetails[kv.Key];

                        return new ProductWarehouseAssignment
                        {
                            ProductID = prod.ProductID,
                            ProductName = prod.ProductName,
                            CompanyID = prod.CompanyID,
                            WarehouseID = wh.WarehouseID,
                            WarehouseName = wh.WarehouseName,
                            Weight = prod.Weight,
                            Volume = prod.Volume,
                            Value = inc.Value,
                            IsMandatory = inc.IsMandatory
                        };
                    })
                    .ToList();

                foreach (var truck in request.Trucks)
                {
                    truck.TargetWarehouseIDs = res.TruckWarehouses.TryGetValue(truck.TruckID, out var whList)
                        ? whList
                        : new List<int>();

                    truck.TruckRelocations = res.TruckRelocations.TryGetValue(truck.TruckID, out var relList)
                        ? relList
                        : new List<RelocationDetail>();

                    if (res.TruckRoutes.TryGetValue(truck.TruckID, out var routeInfo))
                    {
                        truck.ShortestRouteWarehouseIDs = routeInfo.Route;
                        truck.ShortestRouteDistance = routeInfo.Distance;
                    }
                }

                return Ok(request);
            }
            catch (SqlException ex)
            {
                return StatusCode(500, new
                {
                    Success = false,
                    Message = "Database error during warehouse optimization.",
                    Error = ex.Message
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    Success = false,
                    Message = "Warehouse optimization failed.",
                    Error = ex.Message
                });
            }
        }

        // ==========================================
        // ENDPOINT 3: COMMIT ALLOCATIONS & RELOCATIONS TO DATABASE
        // ==========================================
        [HttpPost("Commit")]
        public IActionResult CommitWarehouseOperations([FromBody] OptimizationResult request)
        {
            try
            {
                if (request == null || !request.Success)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = "Valid warehouse optimization result is required to commit."
                    });
                }

                // 1. Apply relocations
                if (request.Relocations != null)
                {
                    foreach (var rel in request.Relocations)
                    {
                        if (rel.Quantity <= 0) continue;

                        DbManagement.ExecuteNonQuery(
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity - @Qty
                              WHERE WarehouseID = @SrcWh AND ProductID = @ProdId AND CompanyID = @CompId",
                            new SqlParameter("@Qty", rel.Quantity),
                            new SqlParameter("@SrcWh", rel.SourceWarehouseID),
                            new SqlParameter("@ProdId", rel.ProductID),
                            new SqlParameter("@CompId", rel.CompanyID)
                        );

                        DbManagement.ExecuteNonQuery(
                            @"DELETE FROM [WarehouseProducts]
                              WHERE WarehouseID = @SrcWh AND ProductID = @ProdId AND CompanyID = @CompId AND Quantity <= 0",
                            new SqlParameter("@SrcWh", rel.SourceWarehouseID),
                            new SqlParameter("@ProdId", rel.ProductID),
                            new SqlParameter("@CompId", rel.CompanyID)
                        );

                        int updatedDest = DbManagement.ExecuteNonQuery(
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity + @Qty
                              WHERE WarehouseID = @DestWh AND ProductID = @ProdId AND CompanyID = @CompId",
                            new SqlParameter("@Qty", rel.Quantity),
                            new SqlParameter("@DestWh", rel.DestinationWarehouseID),
                            new SqlParameter("@ProdId", rel.ProductID),
                            new SqlParameter("@CompId", rel.CompanyID)
                        );

                        if (updatedDest == 0)
                        {
                            DbManagement.ExecuteNonQuery(
                                @"INSERT INTO [WarehouseProducts] (WarehouseID, ProductID, CompanyID, Quantity)
                                  VALUES (@DestWh, @ProdId, @CompId, @Qty)",
                                new SqlParameter("@DestWh", rel.DestinationWarehouseID),
                                new SqlParameter("@ProdId", rel.ProductID),
                                new SqlParameter("@CompId", rel.CompanyID),
                                new SqlParameter("@Qty", rel.Quantity)
                            );
                        }
                    }
                }

                // 2. Add incoming allocated products into assigned warehouses
                if (request.WarehouseAllocations != null)
                {
                    foreach (var alloc in request.WarehouseAllocations)
                    {
                        int updated = DbManagement.ExecuteNonQuery(
                            @"UPDATE [WarehouseProducts]
                              SET Quantity = Quantity + 1
                              WHERE WarehouseID = @WhId AND ProductID = @ProdId AND CompanyID = @CompId",
                            new SqlParameter("@WhId", alloc.WarehouseID),
                            new SqlParameter("@ProdId", alloc.ProductID),
                            new SqlParameter("@CompId", alloc.CompanyID)
                        );

                        if (updated == 0)
                        {
                            DbManagement.ExecuteNonQuery(
                                @"INSERT INTO [WarehouseProducts] (WarehouseID, ProductID, CompanyID, Quantity)
                                  VALUES (@WhId, @ProdId, @CompId, 1)",
                                new SqlParameter("@WhId", alloc.WarehouseID),
                                new SqlParameter("@ProdId", alloc.ProductID),
                                new SqlParameter("@CompId", alloc.CompanyID)
                            );
                        }
                    }
                }

                request.IsCommitted = true;
                request.Status = "Committed";
                request.Message = "All warehouse allocations and relocations committed to database successfully.";

                return Ok(request);
            }
            catch (SqlException ex)
            {
                return StatusCode(500, new
                {
                    Success = false,
                    Message = "Database error while committing warehouse operations.",
                    Error = ex.Message
                });
            }
            catch (Exception ex)
            {
                return StatusCode(500, new
                {
                    Success = false,
                    Message = "Failed to commit warehouse operations.",
                    Error = ex.Message
                });
            }
        }
    }
}