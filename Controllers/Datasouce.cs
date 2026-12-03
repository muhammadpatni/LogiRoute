
using LogiRoute.Algorithms;
using LogiRoute.Algorithms.Warehouse;
using LogiRoute.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Linq;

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
        // API 2: WAREHOUSE OPTIMIZATION
        // ==========================================
        [HttpPost("Warehouse")]
        public IActionResult OptimizeWarehouse([FromBody] OptimizationResult request)
        {
            try
            {
                // 1. Validate API 1 result.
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

                if (request.Warehouses == null ||
                    request.Warehouses.Count == 0)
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

                // 2. Get incoming products from API 1 result.
                var incomingProductDetails = request.Trucks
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

                // 3. Selected warehouse IDs.
                var selectedWarehouseIDs = request.Warehouses
                    .Select(x => x.WarehouseID)
                    .ToHashSet();

                // 4. Load product details from database.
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

                // Preserve mandatory status from API 1 result.
                foreach (var product in allProducts)
                {
                    if (incomingProductDetails.TryGetValue(
                        product.ProductID, out var incoming))
                    {
                        product.IsMandatory = incoming.IsMandatory;
                    }
                }

                // Validate that all incoming products exist in DB.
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

                // 5. Load existing warehouse inventory.
                DataTable inventoryTable =
                    DbManagement.GetData("WarehouseProducts");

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

                // 6. Load company-wise warehouse allocations.
                DataTable allocationTable =
                    DbManagement.GetData("WarehouseCompanyAllocation");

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

                var GlobalWarehouseAllocator = new GlobalWarehouseAllocator();
                // 7. Run Global Warehouse Bottom-Up Sparse DP.
                var allocationResult = GlobalWarehouseAllocator.Allocate(
                    request,
                    request.Warehouses,
                    companyAllocations,
                    inventory,
                    allProducts
                );

                if (!allocationResult.Success)
                {
                    return BadRequest(new
                    {
                        Success = false,
                        Message = allocationResult.Message
                    });
                }

                // 8. Build incoming product allocation details.
                var allocatedProducts = allocationResult.ProductWarehouseMap
                    .Select(x =>
                    {
                        var product = allProducts.First(
                            p => p.ProductID == x.Key
                        );

                        var warehouse = request.Warehouses.First(
                            w => w.WarehouseID == x.Value
                        );

                        var incoming = incomingProductDetails[x.Key];

                        return new
                        {
                            ProductID = product.ProductID,
                            ProductName = product.ProductName,
                            CompanyID = product.CompanyID,

                            WarehouseID = warehouse.WarehouseID,
                            WarehouseName = warehouse.WarehouseName,

                            Value = incoming.Value,
                            Weight = product.Weight,
                            Volume = product.Volume,

                            IsMandatory = incoming.IsMandatory
                        };
                    })
                    .ToList();

                // 9. Build unallocated product details.
                var unallocatedProducts = allocationResult.UnallocatedProductIds
                    .Select(id =>
                    {
                        var product = allProducts.First(
                            p => p.ProductID == id
                        );

                        var incoming = incomingProductDetails[id];

                        return new
                        {
                            ProductID = product.ProductID,
                            ProductName = product.ProductName,
                            CompanyID = product.CompanyID,

                            Weight = product.Weight,
                            Volume = product.Volume,

                            IsMandatory = incoming.IsMandatory,

                            Reason = "No eligible warehouse has sufficient available capacity."
                        };
                    })
                    .ToList();

                // 10. Return warehouse DP result.
                return Ok(new
                {
                    Success = true,
                    IsOptimal = true,

                    Status = unallocatedProducts.Count == 0
                        ? "Completed"
                        : "PartiallyAllocated",

                    Message = unallocatedProducts.Count == 0
                        ? "All incoming products were allocated successfully."
                        : "Some incoming products could not be allocated.",

                    SelectedWarehouses = request.Warehouses,

                    Allocations = allocatedProducts,

                    UnallocatedProducts = unallocatedProducts,

                    DPStatistics = new
                    {
                        GeneratedTransitions =
                            allocationResult.GeneratedTransitions,

                        MaxStatesInLayer =
                            allocationResult.MaxStatesInLayer
                    },

                    Utilization = new
                    {
                        WeightUtilizationPercent =
                            allocationResult.WeightUtilizationPercent,

                        VolumeUtilizationPercent =
                            allocationResult.VolumeUtilizationPercent,

                        BalancedUtilizationPercent =
                            allocationResult.BalancedUtilizationPercent
                    }
                });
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
    }
}
