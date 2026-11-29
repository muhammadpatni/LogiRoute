
using LogiRoute.Models;

namespace LogiRoute.Algorithms
{
    public class GlobalWarehouseAllocator
    {
        private class DPState
        {
            public long[] WarehouseUsage { get; set; } = Array.Empty<long>();
            public long[] CompanyUsage { get; set; } = Array.Empty<long>();
            public int[] Assignments { get; set; } = Array.Empty<int>();

            public int AllocatedCount { get; set; }
            public long TotalWeight { get; set; }
            public long TotalVolume { get; set; }
        }

        public (
            bool Success,
            string Message,
            Dictionary<int, int> ProductWarehouseMap,
            List<int> UnallocatedProductIds,
            long GeneratedTransitions,
            int MaxStatesInLayer,
            decimal WeightUtilizationPercent,
            decimal VolumeUtilizationPercent,
            decimal BalancedUtilizationPercent
        ) Allocate(
            OptimizationResult optimizationResult,
            List<LogiRoute.Models.Warehouse> warehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            List<WarehouseInventory> inventory,
            List<Product> allProducts,
            long maxStatesPerLayer = 250000)
        {
            if (optimizationResult == null || !optimizationResult.Success)
                return Failure("Container optimization was unsuccessful.");

            if (optimizationResult.Trucks == null)
                return Failure("Container optimizer returned no truck data.");

            if (warehouses == null || warehouses.Count == 0)
                return Failure("No selected warehouses were provided.");

            if (companyAllocations == null ||
                inventory == null ||
                allProducts == null)
            {
                return Failure("Required warehouse allocation data is missing.");
            }

            if (maxStatesPerLayer < 1)
                return Failure("MaxStatesPerLayer must be greater than zero.");

            if (warehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Failure("Warehouse capacity cannot be negative.");

            if (warehouses.Select(x => x.WarehouseID).Distinct().Count()
                != warehouses.Count)
                return Failure("Duplicate WarehouseID found.");

            var warehouseMap = warehouses.ToDictionary(x => x.WarehouseID);

            // Only selected warehouses will participate.
            companyAllocations = companyAllocations
                .Where(x => warehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            inventory = inventory
                .Where(x => warehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            if (allProducts.Select(x => x.ProductID).Distinct().Count()
                != allProducts.Count)
                return Failure("Duplicate ProductID found in Products data.");

            if (companyAllocations.Any(x =>
                x.WeightAllocation < 0 || x.VolumeAllocation < 0))
                return Failure("Company allocation capacity cannot be negative.");

            if (companyAllocations
                .Select(x => (x.WarehouseID, x.CompanyID))
                .Distinct().Count() != companyAllocations.Count)
                return Failure("Duplicate warehouse and company allocation found.");

            var productMap = allProducts.ToDictionary(x => x.ProductID);

            var allocationMap = companyAllocations.ToDictionary(
                x => (x.WarehouseID, x.CompanyID));

            // Validate company allocations against warehouse capacity.
            foreach (var warehouse in warehouses)
            {
                long allocatedWeight = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.WeightAllocation);

                long allocatedVolume = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.VolumeAllocation);

                if (allocatedWeight > warehouse.MaxWeight ||
                    allocatedVolume > warehouse.MaxVolume)
                {
                    return Failure(
                        $"Company allocations exceed Warehouse {warehouse.WarehouseID}'s total capacity.");
                }
            }

            // Warehouse indexes.
            var warehouseIndex = new Dictionary<int, int>();

            for (int i = 0; i < warehouses.Count; i++)
                warehouseIndex[warehouses[i].WarehouseID] = i;

            // Company allocation indexes.
            var allocationIndex =
                new Dictionary<(int WarehouseID, int CompanyID), int>();

            for (int i = 0; i < companyAllocations.Count; i++)
            {
                var allocation = companyAllocations[i];

                allocationIndex[
                    (allocation.WarehouseID, allocation.CompanyID)] = i;
            }

            // Initial existing inventory usage.
            long[] initialWarehouseUsage =
                new long[warehouses.Count * 2];

            long[] initialCompanyUsage =
                new long[companyAllocations.Count * 2];

            foreach (var item in inventory)
            {
                if (!productMap.TryGetValue(item.ProductID, out var product))
                    return Failure(
                        $"Inventory Product {item.ProductID} was not found.");

                if (item.Quantity <= 0)
                    return Failure(
                        $"Invalid inventory quantity for Product {item.ProductID}.");

                if (product.Weight < 0 || product.Volume < 0)
                    return Failure(
                        $"Invalid dimensions for Product {item.ProductID}.");

                // CompanyID comes directly from Product.
                int companyID = product.CompanyID;

                if (item.CompanyID != companyID)
                    return Failure(
                        $"Company mismatch for Product {item.ProductID}. Product belongs to Company {companyID}, but inventory contains Company {item.CompanyID}.");

                var allocationKey = (item.WarehouseID, companyID);

                if (!allocationIndex.TryGetValue(
                    allocationKey, out int cIndex))
                {
                    return Failure(
                        $"Company {companyID} has no allocation in Warehouse {item.WarehouseID}.");
                }

                int wIndex = warehouseIndex[item.WarehouseID];

                long weight = (long)product.Weight * item.Quantity;
                long volume = (long)product.Volume * item.Quantity;

                initialWarehouseUsage[wIndex * 2] += weight;
                initialWarehouseUsage[wIndex * 2 + 1] += volume;

                initialCompanyUsage[cIndex * 2] += weight;
                initialCompanyUsage[cIndex * 2 + 1] += volume;
            }

            // Validate existing company inventory.
            for (int i = 0; i < companyAllocations.Count; i++)
            {
                var allocation = companyAllocations[i];

                if (initialCompanyUsage[i * 2] > allocation.WeightAllocation ||
                    initialCompanyUsage[i * 2 + 1] > allocation.VolumeAllocation)
                {
                    return Failure(
                        $"Existing inventory exceeds Company {allocation.CompanyID}'s allocation in Warehouse {allocation.WarehouseID}. Relocation is required.");
                }
            }

            // Validate existing warehouse inventory.
            for (int i = 0; i < warehouses.Count; i++)
            {
                var warehouse = warehouses[i];

                if (initialWarehouseUsage[i * 2] > warehouse.MaxWeight ||
                    initialWarehouseUsage[i * 2 + 1] > warehouse.MaxVolume)
                {
                    return Failure(
                        $"Existing inventory exceeds Warehouse {warehouse.WarehouseID}'s total capacity. Relocation is required.");
                }
            }

            // Read only products allocated by ContainerOptimizer.
            var incomingProducts = optimizationResult.Trucks
                .Where(x => x.Products != null)
                .SelectMany(x => x.Products)
                .ToList();

            if (incomingProducts.Select(x => x.ProductID).Distinct().Count()
                != incomingProducts.Count)
            {
                return Failure(
                    "Duplicate ProductID found in ContainerOptimizer output.");
            }

            var incoming = new List<(
                int ProductID,
                int CompanyID,
                int Weight,
                int Volume)>();

            foreach (var allocatedProduct in incomingProducts)
            {
                if (!productMap.TryGetValue(
                    allocatedProduct.ProductID, out var product))
                {
                    return Failure(
                        $"Product {allocatedProduct.ProductID} was not found in Products data.");
                }

                // Direct CompanyID from Product model.
                int companyID = product.CompanyID;

                if (allocatedProduct.Weight != product.Weight ||
                    allocatedProduct.Volume != product.Volume)
                {
                    return Failure(
                        $"Weight or Volume mismatch for Product {product.ProductID}.");
                }

                if (product.Weight < 0 || product.Volume < 0)
                {
                    return Failure(
                        $"Invalid dimensions for Product {product.ProductID}.");
                }

                incoming.Add((
                    product.ProductID,
                    companyID,
                    product.Weight,
                    product.Volume
                ));
            }

            long totalWarehouseWeightCapacity =
                warehouses.Sum(x => (long)x.MaxWeight);

            long totalWarehouseVolumeCapacity =
                warehouses.Sum(x => (long)x.MaxVolume);

            // Calculate initial occupied capacity.
            long initialTotalWeight = 0;
            long initialTotalVolume = 0;

            for (int i = 0; i < warehouses.Count; i++)
            {
                initialTotalWeight += initialWarehouseUsage[i * 2];
                initialTotalVolume += initialWarehouseUsage[i * 2 + 1];
            }

            // Initial Bottom-Up DP state.
            var initialState = new DPState
            {
                WarehouseUsage = initialWarehouseUsage,
                CompanyUsage = initialCompanyUsage,
                Assignments = Array.Empty<int>(),
                AllocatedCount = 0,
                TotalWeight = initialTotalWeight,
                TotalVolume = initialTotalVolume
            };

            var currentLayer = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };

            long generatedTransitions = 0;
            int maxStatesInLayer = 1;

            // Bottom-Up Sparse Multi-Dimensional DP.
            for (int productIndex = 0;
                 productIndex < incoming.Count;
                 productIndex++)
            {
                var product = incoming[productIndex];

                var nextLayer = new Dictionary<string, DPState>();

                foreach (var state in currentLayer.Values)
                {
                    // Option 1: Leave product unallocated.
                    var skippedState = CreateNextState(
                        state,
                        -1,
                        product.Weight,
                        product.Volume,
                        false);

                    AddState(nextLayer, skippedState);
                    generatedTransitions++;

                    // Option 2: Assign product to a selected warehouse.
                    foreach (var warehouse in warehouses)
                    {
                        int wIndex = warehouseIndex[warehouse.WarehouseID];

                        var companyKey =
                            (warehouse.WarehouseID, product.CompanyID);

                        // Company must have allocation in this warehouse.
                        if (!allocationIndex.TryGetValue(
                            companyKey, out int cIndex))
                        {
                            continue;
                        }

                        var capacity = allocationMap[companyKey];

                        long newCompanyWeight =
                            state.CompanyUsage[cIndex * 2] + product.Weight;

                        long newCompanyVolume =
                            state.CompanyUsage[cIndex * 2 + 1] + product.Volume;

                        long newWarehouseWeight =
                            state.WarehouseUsage[wIndex * 2] + product.Weight;

                        long newWarehouseVolume =
                            state.WarehouseUsage[wIndex * 2 + 1] + product.Volume;

                        // Company capacity constraints.
                        if (newCompanyWeight > capacity.WeightAllocation ||
                            newCompanyVolume > capacity.VolumeAllocation)
                        {
                            continue;
                        }

                        // Total warehouse capacity constraints.
                        if (newWarehouseWeight > warehouse.MaxWeight ||
                            newWarehouseVolume > warehouse.MaxVolume)
                        {
                            continue;
                        }

                        var allocatedState = CreateNextState(
                            state,
                            warehouse.WarehouseID,
                            product.Weight,
                            product.Volume,
                            true);

                        allocatedState.WarehouseUsage[wIndex * 2] =
                            newWarehouseWeight;

                        allocatedState.WarehouseUsage[wIndex * 2 + 1] =
                            newWarehouseVolume;

                        allocatedState.CompanyUsage[cIndex * 2] =
                            newCompanyWeight;

                        allocatedState.CompanyUsage[cIndex * 2 + 1] =
                            newCompanyVolume;

                        AddState(nextLayer, allocatedState);
                        generatedTransitions++;
                    }
                }

                if (nextLayer.Count == 0)
                    return Failure(
                        "No valid DP states could be generated.");

                if (nextLayer.Count > maxStatesPerLayer)
                {
                    return Failure(
                        $"DP state limit exceeded at Product {product.ProductID}. States: {nextLayer.Count}, Limit: {maxStatesPerLayer}.");
                }

                currentLayer = nextLayer;

                maxStatesInLayer = Math.Max(
                    maxStatesInLayer,
                    currentLayer.Count);
            }

            // Find best final state.
            DPState? bestState = null;

            foreach (var state in currentLayer.Values)
            {
                if (bestState == null ||
                    IsBetterState(
                        state,
                        bestState,
                        totalWarehouseWeightCapacity,
                        totalWarehouseVolumeCapacity))
                {
                    bestState = state;
                }
            }

            if (bestState == null)
                return Failure("No final DP state was found.");

            var productWarehouseMap = new Dictionary<int, int>();
            var unallocatedProductIds = new List<int>();

            for (int i = 0; i < incoming.Count; i++)
            {
                int warehouseID = bestState.Assignments[i];

                if (warehouseID == -1)
                {
                    unallocatedProductIds.Add(incoming[i].ProductID);
                }
                else
                {
                    productWarehouseMap[incoming[i].ProductID] = warehouseID;
                }
            }

            decimal weightUtilization =
                totalWarehouseWeightCapacity == 0
                    ? 0
                    : (decimal)bestState.TotalWeight /
                      totalWarehouseWeightCapacity * 100;

            decimal volumeUtilization =
                totalWarehouseVolumeCapacity == 0
                    ? 0
                    : (decimal)bestState.TotalVolume /
                      totalWarehouseVolumeCapacity * 100;

            decimal balancedUtilization =
                Math.Min(weightUtilization, volumeUtilization);

            string message = unallocatedProductIds.Count == 0
                ? "All incoming products allocated successfully."
                : $"{productWarehouseMap.Count} products allocated. {unallocatedProductIds.Count} products could not fit in the selected warehouses.";

            return (
                true,
                message,
                productWarehouseMap,
                unallocatedProductIds,
                generatedTransitions,
                maxStatesInLayer,
                Math.Round(weightUtilization, 2),
                Math.Round(volumeUtilization, 2),
                Math.Round(balancedUtilization, 2)
            );
        }

        private static DPState CreateNextState(
            DPState previous,
            int warehouseID,
            int weight,
            int volume,
            bool allocated)
        {
            var assignments =
                new int[previous.Assignments.Length + 1];

            Array.Copy(
                previous.Assignments,
                assignments,
                previous.Assignments.Length);

            assignments[^1] = warehouseID;

            return new DPState
            {
                WarehouseUsage =
                    (long[])previous.WarehouseUsage.Clone(),

                CompanyUsage =
                    (long[])previous.CompanyUsage.Clone(),

                Assignments = assignments,

                AllocatedCount = previous.AllocatedCount +
                    (allocated ? 1 : 0),

                TotalWeight = previous.TotalWeight +
                    (allocated ? weight : 0),

                TotalVolume = previous.TotalVolume +
                    (allocated ? volume : 0)
            };
        }

        private static void AddState(
            Dictionary<string, DPState> layer,
            DPState state)
        {
            string key = CreateStateKey(state);

            if (!layer.TryGetValue(key, out var existing))
            {
                layer.Add(key, state);
                return;
            }

            if (state.AllocatedCount > existing.AllocatedCount)
                layer[key] = state;
        }

        private static string CreateStateKey(DPState state)
        {
            return string.Join(",", state.WarehouseUsage)
                + "|"
                + string.Join(",", state.CompanyUsage);
        }

        private static bool IsBetterState(
            DPState candidate,
            DPState current,
            long totalWeightCapacity,
            long totalVolumeCapacity)
        {
            // Priority 1: Maximum allocated product count.
            if (candidate.AllocatedCount != current.AllocatedCount)
                return candidate.AllocatedCount > current.AllocatedCount;

            decimal candidateWeight =
                totalWeightCapacity == 0
                    ? 0
                    : (decimal)candidate.TotalWeight / totalWeightCapacity;

            decimal candidateVolume =
                totalVolumeCapacity == 0
                    ? 0
                    : (decimal)candidate.TotalVolume / totalVolumeCapacity;

            decimal currentWeight =
                totalWeightCapacity == 0
                    ? 0
                    : (decimal)current.TotalWeight / totalWeightCapacity;

            decimal currentVolume =
                totalVolumeCapacity == 0
                    ? 0
                    : (decimal)current.TotalVolume / totalVolumeCapacity;

            // Priority 2: Balanced utilization.
            decimal candidateBalanced =
                Math.Min(candidateWeight, candidateVolume);

            decimal currentBalanced =
                Math.Min(currentWeight, currentVolume);

            if (candidateBalanced != currentBalanced)
                return candidateBalanced > currentBalanced;

            // Priority 3: Combined utilization.
            decimal candidateCombined =
                candidateWeight + candidateVolume;

            decimal currentCombined =
                currentWeight + currentVolume;

            if (candidateCombined != currentCombined)
                return candidateCombined > currentCombined;

            if (candidate.TotalWeight != current.TotalWeight)
                return candidate.TotalWeight > current.TotalWeight;

            return candidate.TotalVolume > current.TotalVolume;
        }

        private static (
            bool Success,
            string Message,
            Dictionary<int, int> ProductWarehouseMap,
            List<int> UnallocatedProductIds,
            long GeneratedTransitions,
            int MaxStatesInLayer,
            decimal WeightUtilizationPercent,
            decimal VolumeUtilizationPercent,
            decimal BalancedUtilizationPercent
        ) Failure(string message)
        {
            return (
                false,
                message,
                new Dictionary<int, int>(),
                new List<int>(),
                0,
                0,
                0,
                0,
                0
            );
        }
    }
}
