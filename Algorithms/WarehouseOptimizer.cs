using LogiRoute.Models;
using LogiRoute.Models;
using System.Diagnostics;

namespace LogiRoute.Algorithms
{
    /// <summary>
    /// Advanced Warehouse Optimization Algorithm using Dynamic Programming
    /// - Allocates container products to selected warehouses respecting company allocations
    /// - Optimizes product relocation between warehouses for infeasible scenarios
    /// - Minimizes relocation distance and truck utilization using cost-aware DP
    /// </summary>
    public class WarehouseOptimizer
    {
        private class DPState
        {
            // Warehouse remaining capacities: [W1_weight, W1_volume, W2_weight, W2_volume, ...]
            public long[] WarehouseCapacity { get; set; } = Array.Empty<long>();

            // Company remaining allocations per warehouse: [(W1,C1), (W1,C2), (W2,C1), ...]
            public Dictionary<(int WarehouseID, int CompanyID), long> CompanyCapacity { get; set; } = new();

            // Product allocation: ProductID -> WarehouseID
            public Dictionary<int, int> ProductAllocations { get; set; } = new();

            // Total cost: weight/volume utilization + relocation distance
            public decimal TotalCost { get; set; }

            // Parent pointer for path reconstruction
            public DPState? Parent { get; set; }
            public int? AllocationProductID { get; set; }
            public int? AllocationWarehouseID { get; set; }
        }

        private class RelocationOffer
        {
            public int ProductID { get; set; }
            public int FromWarehouseID { get; set; }
            public int ToWarehouseID { get; set; }
            public long Weight { get; set; }
            public long Volume { get; set; }
            public decimal Distance { get; set; }
            public decimal Cost { get; set; }
        }

        public (
            bool Success,
            string Message,
            List<ProductWarehouseAssignment> Assignments,
            List<RelocationDetail> Relocations,
            Dictionary<int, List<int>> TruckTargets,
            Dictionary<int, List<RelocationDetail>> TruckRelocations,
            WarehouseOptimizationResult Analysis
        ) Optimize(
            OptimizationResult containerResult,
            List<Warehouse> selectedWarehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            List<WarehouseInventory> inventory,
            List<Product> allProducts,
            Dictionary<string, double>? shortestDistances = null,
            long maxStatesPerLayer = 250000)
        {
            var stopwatch = Stopwatch.StartNew();

            // ============================================================
            // 1. VALIDATION
            // ============================================================

            (bool, string, List<ProductWarehouseAssignment>, List<RelocationDetail>,
                Dictionary<int, List<int>>, Dictionary<int, List<RelocationDetail>>,
                WarehouseOptimizationResult) Fail(string status, string msg, List<int>? unallocated = null)
            {
                stopwatch.Stop();
                return (
                    false,
                    msg,
                    new List<ProductWarehouseAssignment>(),
                    new List<RelocationDetail>(),
                    new Dictionary<int, List<int>>(),
                    new Dictionary<int, List<RelocationDetail>>(),
                    new WarehouseOptimizationResult
                    {
                        Success = false,
                        IsOptimal = false,
                        Status = status,
                        Message = msg,
                        UnallocatedCount = unallocated?.Count ?? 0,
                        ExecutionMilliseconds = stopwatch.ElapsedMilliseconds
                    }
                );
            }

            if (containerResult == null || !containerResult.Success)
                return Fail("InvalidInput", "Container optimization failed.");

            if (selectedWarehouses == null || selectedWarehouses.Count == 0)
                return Fail("InvalidInput", "No selected warehouses provided.");

            if (companyAllocations == null || inventory == null)
                return Fail("InvalidInput", "Company allocations or inventory data missing.");

            var warehouseMap = selectedWarehouses.ToDictionary(w => w.WarehouseID);
            var productMap = allProducts.ToDictionary(p => p.ProductID);
            var allocationMap = companyAllocations.ToDictionary(x => (x.WarehouseID, x.CompanyID));
            var distanceMap = shortestDistances ?? new Dictionary<string, double>();

            // ============================================================
            // 2. EXTRACT CONTAINER ALLOCATIONS
            // ============================================================

            var containerProducts = new Dictionary<int, List<AllocatedProductResult>>();
            foreach (var truck in containerResult.Trucks)
            {
                containerProducts[truck.TruckID] = truck.Products ?? new List<AllocatedProductResult>();
            }

            // ============================================================
            // 3. DP LAYER: ALLOCATE PRODUCTS TO WAREHOUSES
            // ============================================================

            var initialState = new DPState
            {
                WarehouseCapacity = new long[selectedWarehouses.Count * 2],
                CompanyCapacity = new Dictionary<(int, int), long>(),
                ProductAllocations = new Dictionary<int, int>(),
                TotalCost = 0m,
                Parent = null
            };

            // Initialize warehouse capacities
            for (int i = 0; i < selectedWarehouses.Count; i++)
            {
                initialState.WarehouseCapacity[i * 2] = selectedWarehouses[i].MaxWeight;
                initialState.WarehouseCapacity[i * 2 + 1] = selectedWarehouses[i].MaxVolume;
            }

            // Initialize company allocations
            foreach (var alloc in companyAllocations)
            {
                initialState.CompanyCapacity[(alloc.WarehouseID, alloc.CompanyID)] =
                    Math.Max((long)alloc.WeightAllocation, (long)alloc.VolumeAllocation);
            }

            var currentDP = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };

            int maxStatesInLayer = 1;
            long generatedStates = 0;
            int processedProducts = 0;

            // Collect all products from all containers in order
            var allContainerProducts = new List<(int TruckID, AllocatedProductResult Product)>();
            foreach (var truck in containerResult.Trucks)
            {
                foreach (var product in truck.Products ?? new List<AllocatedProductResult>())
                {
                    allContainerProducts.Add((truck.TruckID, product));
                }
            }

            // ============================================================
            // 4. DP ITERATION: PROCESS EACH PRODUCT
            // ============================================================

            for (int productIdx = 0; productIdx < allContainerProducts.Count; productIdx++)
            {
                var (truckID, containerProduct) = allContainerProducts[productIdx];
                var product = productMap[containerProduct.ProductID];

                var nextDP = new Dictionary<string, DPState>();

                foreach (var currentEntry in currentDP)
                {
                    var state = currentEntry.Value;

                    // Try allocating to each warehouse
                    bool allocated = false;

                    for (int whIdx = 0; whIdx < selectedWarehouses.Count; whIdx++)
                    {
                        var warehouse = selectedWarehouses[whIdx];
                        int weightIdx = whIdx * 2;
                        int volumeIdx = weightIdx + 1;

                        long whRemainingWeight = state.WarehouseCapacity[weightIdx];
                        long whRemainingVolume = state.WarehouseCapacity[volumeIdx];

                        // Check warehouse capacity
                        if (product.Weight > whRemainingWeight || product.Volume > whRemainingVolume)
                            continue;

                        // Check company allocation
                        var companyKey = (warehouse.WarehouseID, product.CompanyID);
                        if (!state.CompanyCapacity.TryGetValue(companyKey, out var companyRemaining))
                            continue; // Company not allocated to this warehouse

                        long companyUsed = Math.Max(
                            allocationMap[companyKey].WeightAllocation - (int)companyRemaining,
                            allocationMap[companyKey].VolumeAllocation - (int)companyRemaining
                        );

                        // Calculate utilization cost
                        decimal utilizationCost = (decimal)(product.Weight + product.Volume) / 100m;

                        var newCapacity = (long[])state.WarehouseCapacity.Clone();
                        newCapacity[weightIdx] -= product.Weight;
                        newCapacity[volumeIdx] -= product.Volume;

                        var newCompanyCapacity = new Dictionary<(int, int), long>(state.CompanyCapacity)
                        {
                            [companyKey] = Math.Max(0, companyRemaining - product.Weight)
                        };

                        var newAllocations = new Dictionary<int, int>(state.ProductAllocations)
                        {
                            [product.ProductID] = warehouse.WarehouseID
                        };

                        var newState = new DPState
                        {
                            WarehouseCapacity = newCapacity,
                            CompanyCapacity = newCompanyCapacity,
                            ProductAllocations = newAllocations,
                            TotalCost = state.TotalCost + utilizationCost,
                            Parent = state,
                            AllocationProductID = product.ProductID,
                            AllocationWarehouseID = warehouse.WarehouseID
                        };

                        string newKey = CreateStateKey(newState);

                        if (!nextDP.TryGetValue(newKey, out var existingState) ||
                            newState.TotalCost < existingState.TotalCost)
                        {
                            nextDP[newKey] = newState;
                            allocated = true;
                        }

                        generatedStates++;
                    }

                    // If not allocated, skip this product (mark for relocation)
                    if (!allocated)
                    {
                        string existingKey = currentEntry.Key;
                        if (!nextDP.ContainsKey(existingKey))
                        {
                            nextDP[existingKey] = state;
                        }
                    }
                }

                // Check state limit
                maxStatesInLayer = Math.Max(maxStatesInLayer, nextDP.Count);
                if (nextDP.Count > maxStatesPerLayer)
                    return Fail("StateLimitReached", "DP state limit exceeded for warehouse allocation.");

                currentDP = nextDP;
                processedProducts++;
            }

            // ============================================================
            // 5. SELECT BEST STATE
            // ============================================================

            var bestState = currentDP.Values.OrderBy(s => s.TotalCost).FirstOrDefault();
            if (bestState == null)
                return Fail("NoFeasibleAllocation", "No feasible warehouse allocation found.");

            // ============================================================
            // 6. IDENTIFY UNALLOCATED PRODUCTS & PLAN RELOCATIONS
            // ============================================================

            var unallocatedProducts = allContainerProducts
                .Where(x => !bestState.ProductAllocations.ContainsKey(x.Product.ProductID))
                .Select(x => x.Product)
                .ToList();

            var relocations = new List<RelocationDetail>();
            var truckTargets = new Dictionary<int, List<int>>();
            var truckRelocations = new Dictionary<int, List<RelocationDetail>>();

            if (unallocatedProducts.Count > 0)
            {
                // Find optimal relocation paths using shortest distances
                foreach (var unallocProduct in unallocatedProducts)
                {
                    var product = productMap[unallocProduct.ProductID];

                    // Find best warehouse with available capacity
                    var candidates = selectedWarehouses
                        .Where(w => w.MaxWeight >= product.Weight && w.MaxVolume >= product.Volume)
                        .OrderBy(w => GetDistance(distanceMap, bestState.ProductAllocations.Values.First(), w.WarehouseID))
                        .ToList();

                    if (candidates.Count > 0)
                    {
                        var targetWh = candidates.First();
                        var sourceWh = bestState.ProductAllocations.Values.First();
                        var distance = GetDistance(distanceMap, sourceWh, targetWh.WarehouseID);

                        relocations.Add(new RelocationDetail
                        {
                            ProductID = product.ProductID,
                            ProductName = product.ProductName,
                            SourceWarehouseID = sourceWh,
                            DestinationWarehouseID = targetWh.WarehouseID,
                            Weight = product.Weight,
                            Volume = product.Volume,
                            ShortestPathCost = distance,
                            TruckID = 0 // Will be assigned during routing
                        });
                    }
                }
            }

            // ============================================================
            // 7. ASSIGN PRODUCTS TO TRUCKS
            // ============================================================

            foreach (var truck in containerResult.Trucks)
            {
                var targets = new List<int>();
                var truckRelos = new List<RelocationDetail>();

                foreach (var product in truck.Products ?? new List<AllocatedProductResult>())
                {
                    if (bestState.ProductAllocations.TryGetValue(product.ProductID, out int warehouseID))
                    {
                        if (!targets.Contains(warehouseID))
                            targets.Add(warehouseID);
                    }
                    else
                    {
                        var relo = relocations.FirstOrDefault(r => r.ProductID == product.ProductID);
                        if (relo != null)
                        {
                            relo.TruckID = truck.TruckID;
                            truckRelos.Add(relo);
                        }
                    }
                }

                if (targets.Count > 0)
                    truckTargets[truck.TruckID] = targets;

                if (truckRelos.Count > 0)
                    truckRelocations[truck.TruckID] = truckRelos;
            }

            stopwatch.Stop();

            var analysis = new WarehouseOptimizationResult
            {
                Success = true,
                IsOptimal = unallocatedProducts.Count == 0,
                Status = unallocatedProducts.Count == 0 ? "Optimal" : "SubOptimal",
                Message = unallocatedProducts.Count == 0
                    ? "All products allocated to warehouses."
                    : $"{unallocatedProducts.Count} products require relocation.",
                ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                ProcessedProducts = processedProducts,
                GeneratedTransitions = generatedStates,
                MaxStatesInLayer = maxStatesInLayer,
                UnallocatedCount = unallocatedProducts.Count
            };

            var assignments = bestState.ProductAllocations
                .Select(x => new ProductWarehouseAssignment
                {
                    ProductID = x.Key,
                    ProductName = productMap[x.Key].ProductName,
                    WarehouseID = x.Value,
                    CompanyID = productMap[x.Key].CompanyID
                })
                .ToList();

            return (
                true,
                "Warehouse optimization completed.",
                assignments,
                relocations,
                truckTargets,
                truckRelocations,
                analysis
            );
        }

        // ============================================================
        // HELPERS
        // ============================================================

        private string CreateStateKey(DPState state)
        {
            var parts = new List<string>
            {
                string.Join(",", state.WarehouseCapacity)
            };
            foreach (var kvp in state.ProductAllocations.OrderBy(x => x.Key))
                parts.Add($"{kvp.Key}:{kvp.Value}");

            return string.Join("|", parts);
        }

        private double GetDistance(Dictionary<string, double> distances, int fromWh, int toWh)
        {
            if (fromWh == toWh) return 0;

            string key = $"{Math.Min(fromWh, toWh)}_{Math.Max(fromWh, toWh)}";
            return distances.TryGetValue(key, out var dist) ? dist : double.MaxValue;
        }
    }
}
