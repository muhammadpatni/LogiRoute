using LogiRoute.Models;
using System.Diagnostics;
using System.Globalization;

namespace LogiRoute.Algorithms
{
    public class GlobalWarehouseAllocator
    {
        private const decimal CostPerKm = 150m;
        private const int MaxRelocationSearchNodes = 40000;
        private const int MaxCandidateDpPlans = 12;

        private sealed class DPState
        {
            public long[] WarehouseUsage { get; set; } = Array.Empty<long>();
            public long[] CompanyUsage { get; set; } = Array.Empty<long>();
            public int[] Assignments { get; set; } = Array.Empty<int>();
            public int AllocatedCount { get; set; }
            public int SelectedWarehouseCount { get; set; }
            public double FallbackDistance { get; set; }
            public double EstimatedRelocationPenalty { get; set; }
            public int StrictQuotaCount { get; set; }
            public long TotalWeight { get; set; }
            public long TotalVolume { get; set; }
        }

        private sealed record IncomingCargo(
            int ProductID,
            string ProductName,
            int CompanyID,
            int Weight,
            int Volume,
            int TruckID,
            bool IsMandatory,
            decimal Value);

        private sealed class WarehouseDeficit
        {
            public long PhysicalWeight { get; set; }
            public long PhysicalVolume { get; set; }
            public Dictionary<int, long> CompanyWeight { get; } = new();
            public Dictionary<int, long> CompanyVolume { get; } = new();

            public bool IsSatisfied =>
                PhysicalWeight <= 0 &&
                PhysicalVolume <= 0 &&
                CompanyWeight.Values.All(v => v <= 0) &&
                CompanyVolume.Values.All(v => v <= 0);

            public long TotalRemainingUnits =>
                Math.Max(0, PhysicalWeight) +
                Math.Max(0, PhysicalVolume) +
                CompanyWeight.Values.Where(v => v > 0).Sum() +
                CompanyVolume.Values.Where(v => v > 0).Sum();
        }

        private sealed record RelocationMove(
            int InventoryIndex,
            int ProductID,
            string ProductName,
            int CompanyID,
            int UnitWeight,
            int UnitVolume,
            decimal UnitValue,
            int DestinationWarehouseID,
            string DestinationWarehouseName,
            int TruckID,
            int Quantity,
            double LegDistance,
            decimal IncrementalCost,
            bool IsNewWarehouse,
            List<int> PossibleDestinationWarehouseIDs);

        private sealed class RelocationPlanResult
        {
            public bool Success { get; set; }
            public List<RelocationDetail> Relocations { get; set; } = new();
            public List<WarehouseInventory> UpdatedInventory { get; set; } = new();
            public Dictionary<int, (long Weight, long Volume)> UpdatedTruckRemaining { get; set; } = new();
            public decimal TotalCost { get; set; }
            public double TotalDistanceKm { get; set; }
            public int DistinctTrips { get; set; }
        }

        private sealed class GlobalAllocationPlan
        {
            public int[] Assignments { get; set; } = Array.Empty<int>();
            public List<RelocationDetail> Relocations { get; set; } = new();
            public List<WarehouseInventory> FinalInventory { get; set; } = new();
            public Dictionary<int, (long Weight, long Volume)> TruckRemaining { get; set; } = new();
            public decimal TotalRelocationCost { get; set; }
            public double TotalRelocationDistanceKm { get; set; }
            public int DistinctTrips { get; set; }
            public int NonSelectedDestinationCount { get; set; }
            public long GeneratedTransitions { get; set; }
            public int MaxStatesInLayer { get; set; }
            public int FinalStateCount { get; set; }
            public bool WasPruned { get; set; }
        }

        public (
            bool Success,
            string Message,
            Dictionary<int, int> ProductWarehouseMap,
            List<ProductWarehouseAssignment> WarehouseAllocations,
            List<int> UnallocatedProductIds,
            List<RelocationDetail> Relocations,
            Dictionary<int, List<int>> TruckWarehouses,
            Dictionary<int, List<RelocationDetail>> TruckRelocations,
            WarehouseOptimizationResult Analysis
        ) Allocate(
            OptimizationResult optimizationResult,
            List<Warehouse> warehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            List<WarehouseInventory> inventory,
            List<Product> allProducts,
            long maxStatesPerLayer = 250000,
            Dictionary<string, double>? shortestDistances = null,
            List<Warehouse>? relocationWarehouses = null)
        {
            var stopwatch = Stopwatch.StartNew();

            var emptyTruckWarehouses = new Dictionary<int, List<int>>();
            var emptyTruckRelocations = new Dictionary<int, List<RelocationDetail>>();

            (bool, string, Dictionary<int, int>, List<ProductWarehouseAssignment>, List<int>,
                List<RelocationDetail>, Dictionary<int, List<int>>, Dictionary<int, List<RelocationDetail>>,
                WarehouseOptimizationResult) Fail(
                    string status,
                    string msg,
                    List<int>? unallocated = null,
                    Dictionary<int, string>? reasons = null)
            {
                stopwatch.Stop();
                return (
                    false,
                    msg,
                    new Dictionary<int, int>(),
                    new List<ProductWarehouseAssignment>(),
                    unallocated ?? new List<int>(),
                    new List<RelocationDetail>(),
                    emptyTruckWarehouses,
                    emptyTruckRelocations,
                    new WarehouseOptimizationResult
                    {
                        Success = false,
                        IsOptimal = false,
                        Status = status,
                        Message = msg,
                        UnallocatedCount = unallocated?.Count ?? 0,
                        UnallocatedProductReasons = reasons ?? new Dictionary<int, string>(),
                        ExecutionMilliseconds = stopwatch.ElapsedMilliseconds
                    }
                );
            }

            if (optimizationResult == null || !optimizationResult.Success)
                return Fail("InvalidInput", "Container optimization was unsuccessful.");

            if (optimizationResult.Trucks == null || optimizationResult.Trucks.Count == 0)
                return Fail("InvalidInput", "Container optimizer returned no truck data.");

            if (warehouses == null || warehouses.Count == 0)
                return Fail("InvalidInput", "No selected warehouses were provided.");

            if (companyAllocations == null || inventory == null || allProducts == null)
                return Fail("InvalidInput", "Required warehouse allocation data is missing.");

            if (maxStatesPerLayer < 1)
                return Fail("InvalidOptions", "MaxStatesPerLayer must be greater than zero.");

            if (warehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Fail("InvalidInput", "Warehouse capacity cannot be negative.");

            if (warehouses.Select(x => x.WarehouseID).Distinct().Count() != warehouses.Count)
                return Fail("InvalidInput", "Duplicate WarehouseID found.");

            if (allProducts.Select(x => x.ProductID).Distinct().Count() != allProducts.Count)
                return Fail("InvalidInput", "Duplicate ProductID found in Products data.");

            relocationWarehouses ??= warehouses;
            if (relocationWarehouses.Any(x => x.MaxWeight < 0 || x.MaxVolume < 0))
                return Fail("InvalidInput", "Relocation warehouse capacity cannot be negative.");
            if (relocationWarehouses.Select(x => x.WarehouseID).Distinct().Count() != relocationWarehouses.Count)
                return Fail("InvalidInput", "Duplicate WarehouseID found in relocation warehouse data.");

            var selectedWarehouseIds = warehouses.Select(x => x.WarehouseID).ToHashSet();
            var allCandidateWarehouses = warehouses
                .Concat(relocationWarehouses.Where(w => !selectedWarehouseIds.Contains(w.WarehouseID)))
                .ToList();

            var allCandidateWarehouseMap = allCandidateWarehouses.ToDictionary(x => x.WarehouseID);
            var productMap = allProducts.ToDictionary(x => x.ProductID);

            if (allProducts.Any(product => product.ProductID <= 0 || product.CompanyID <= 0 || product.Weight < 0 || product.Volume < 0))
                return Fail("InvalidProduct", "Product master IDs, companies and dimensions must be valid and dimensions cannot be negative.");
            if (inventory.Any(x => x.Quantity < 0))
                return Fail("InvalidInventory", "Warehouse inventory quantities cannot be negative.");

            var unknownInventoryProducts = inventory
                .Where(x => x.Quantity > 0 && !productMap.ContainsKey(x.ProductID))
                .Select(x => x.ProductID)
                .Distinct()
                .OrderBy(x => x)
                .ToList();
            if (unknownInventoryProducts.Count > 0)
                return Fail("MissingProduct", $"Inventory references products missing from Products master: {string.Join(", ", unknownInventoryProducts)}.");
            if (inventory.Any(x => x.Quantity > 0 && productMap[x.ProductID].CompanyID != x.CompanyID))
                return Fail("InvalidInventory", "Warehouse inventory company does not match the product master company.");

            companyAllocations = companyAllocations
                .Where(x => allCandidateWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            inventory = inventory
                .Where(x => allCandidateWarehouseMap.ContainsKey(x.WarehouseID))
                .ToList();

            if (companyAllocations.Any(x => x.WeightAllocation < 0 || x.VolumeAllocation < 0))
                return Fail("InvalidInput", "Company allocation capacity cannot be negative.");

            if (companyAllocations.Select(x => (x.WarehouseID, x.CompanyID)).Distinct().Count() != companyAllocations.Count)
                return Fail("InvalidInput", "Duplicate warehouse and company allocation found.");

            var allocationMap = companyAllocations.ToDictionary(x => (x.WarehouseID, x.CompanyID));

            foreach (var warehouse in allCandidateWarehouses)
            {
                long allocatedWeight = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.WeightAllocation);
                long allocatedVolume = companyAllocations
                    .Where(x => x.WarehouseID == warehouse.WarehouseID)
                    .Sum(x => (long)x.VolumeAllocation);

                if (allocatedWeight > warehouse.MaxWeight || allocatedVolume > warehouse.MaxVolume)
                    return Fail("CapacityExceeded", $"Company allocations exceed Warehouse {warehouse.WarehouseID}'s total capacity.");
            }

            var initialInventory = CloneInventory(inventory);
            // Relocation happens AFTER incoming cargo is unloaded at the selected warehouse.
            // The same truck can then pick existing stock using its full empty capacity, not leftover packing slots.
            var initialTruckRemaining = CreateFullTruckCapacity(optimizationResult.Trucks);

            var incomingList = new List<IncomingCargo>();
            foreach (var truck in optimizationResult.Trucks)
            {
                if (truck.Products == null) continue;
                foreach (var p in truck.Products)
                {
                    if (!productMap.TryGetValue(p.ProductID, out var masterProd))
                        return Fail("MissingProduct", $"Product {p.ProductID} was not found in Products data.");
                    if (masterProd.Weight < 0 || masterProd.Volume < 0)
                        return Fail("InvalidProduct", $"Invalid dimensions for Product {p.ProductID}.");

                    incomingList.Add(new IncomingCargo(
                        masterProd.ProductID,
                        string.IsNullOrWhiteSpace(masterProd.ProductName) ? p.ProductName : masterProd.ProductName,
                        masterProd.CompanyID,
                        masterProd.Weight,
                        masterProd.Volume,
                        truck.TruckID,
                        p.IsMandatory,
                        p.Value > 0 ? p.Value : masterProd.Value));
                }
            }

            incomingList = incomingList
                .OrderByDescending(x => x.IsMandatory)
                .ThenBy(x => x.ProductID)
                .ToList();

            // =========================================================================
            // PRE-CHECK: incoming products whose company has NO allocation in any selected warehouse.
            // Existing-stock relocation only frees space for a company that already has a quota there,
            // so these can never be placed. Mandatory -> fail with exact reason; optional -> skip + report.
            // Everything else (quota exists but is full) continues to the relocation logic below.
            // =========================================================================
            var noQuotaIncoming = incomingList
                .Where(x => !warehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, x.CompanyID))))
                .ToList();

            var skippedIds = new List<int>();
            var skippedReasons = new Dictionary<int, string>();

            if (noQuotaIncoming.Count > 0)
            {
                var mandatoryNoQuota = noQuotaIncoming.Where(x => x.IsMandatory).ToList();
                if (mandatoryNoQuota.Count > 0)
                {
                    var mReasons = mandatoryNoQuota.ToDictionary(
                        x => x.ProductID,
                        x => $"No WarehouseCompanyAllocation exists for company {x.CompanyID} in the selected warehouse(s); relocation cannot create quota for this company (DB constraint).");
                    return Fail(
                        "NoFeasibleAllocation",
                        $"Mandatory product(s) {string.Join(", ", mandatoryNoQuota.Select(x => $"{x.ProductName} (#{x.ProductID})"))} have no company allocation in the selected warehouse(s).",
                        mandatoryNoQuota.Select(x => x.ProductID).ToList(),
                        mReasons);
                }

                foreach (var skippedItem in noQuotaIncoming)
                {
                    skippedIds.Add(skippedItem.ProductID);
                    skippedReasons[skippedItem.ProductID] =
                        $"Skipped: company {skippedItem.CompanyID} has no allocation in the selected warehouse(s).";
                }

                var skippedSet = skippedIds.ToHashSet();
                incomingList = incomingList.Where(x => !skippedSet.Contains(x.ProductID)).ToList();
            }

            var (beforeWhUsage, beforeCompUsage) = ComputeAllUsage(initialInventory, allCandidateWarehouses, companyAllocations, productMap);

            // =========================================================================
            // STAGE 1: DIRECT ALLOCATION DP (0 RELOCATIONS WHEN SPACE IS AVAILABLE)
            // =========================================================================
            var directDp = RunWarehouseDP(
                incomingList,
                warehouses,
                companyAllocations,
                allocationMap,
                beforeWhUsage,
                beforeCompUsage,
                relaxExistingInventory: false,
                minRelocPenaltyPerWh: null,
                maxStatesPerLayer);

            GlobalAllocationPlan? winningPlan = null;

            if (directDp.Success && directDp.BestStates.Count > 0)
            {
                var bestDirect = directDp.BestStates[0];
                if (bestDirect.AllocatedCount == incomingList.Count)
                {
                    winningPlan = new GlobalAllocationPlan
                    {
                        Assignments = bestDirect.Assignments,
                        Relocations = new List<RelocationDetail>(),
                        FinalInventory = CloneInventory(initialInventory),
                        TruckRemaining = new Dictionary<int, (long Weight, long Volume)>(initialTruckRemaining),
                        TotalRelocationCost = 0m,
                        TotalRelocationDistanceKm = 0d,
                        DistinctTrips = 0,
                        NonSelectedDestinationCount = 0,
                        GeneratedTransitions = directDp.GeneratedTransitions,
                        MaxStatesInLayer = directDp.MaxStatesInLayer,
                        FinalStateCount = directDp.FinalStateCount,
                        WasPruned = directDp.WasPruned
                    };
                }
            }

            // =========================================================================
            // STAGE 2: RELOCATION-AWARE GLOBAL ALLOCATION + MINIMUM-COST RELOCATION
            // =========================================================================
            if (winningPlan == null)
            {
                var candidatePlans = new List<GlobalAllocationPlan>();

                var minRelocPenaltyPerWh = ComputeMinRelocationDistances(
                    warehouses,
                    allCandidateWarehouses,
                    shortestDistances);

                // 2A. Relaxed-inventory DP finds global incoming assignments within warehouse/company limits
                var relaxedDp = RunWarehouseDP(
                    incomingList,
                    warehouses,
                    companyAllocations,
                    allocationMap,
                    beforeWhUsage,
                    beforeCompUsage,
                    relaxExistingInventory: true,
                    minRelocPenaltyPerWh: minRelocPenaltyPerWh,
                    maxStatesPerLayer);

                if (relaxedDp.Success)
                {
                    foreach (var candidateState in relaxedDp.BestStates.Take(MaxCandidateDpPlans))
                    {
                        var relocPlan = TryPlanRelocationsForAssignment(
                            incomingList,
                            candidateState.Assignments,
                            warehouses,
                            allCandidateWarehouses,
                            selectedWarehouseIds,
                            companyAllocations,
                            allocationMap,
                            initialInventory,
                            initialTruckRemaining,
                            optimizationResult.Trucks,
                            productMap,
                            shortestDistances);

                        if (relocPlan != null && relocPlan.Success)
                        {
                            candidatePlans.Add(new GlobalAllocationPlan
                            {
                                Assignments = candidateState.Assignments,
                                Relocations = relocPlan.Relocations,
                                FinalInventory = relocPlan.UpdatedInventory,
                                TruckRemaining = relocPlan.UpdatedTruckRemaining,
                                TotalRelocationCost = relocPlan.TotalCost,
                                TotalRelocationDistanceKm = relocPlan.TotalDistanceKm,
                                DistinctTrips = relocPlan.DistinctTrips,
                                NonSelectedDestinationCount = relocPlan.Relocations.Count(r => !selectedWarehouseIds.Contains(r.DestinationWarehouseID)),
                                GeneratedTransitions = directDp.GeneratedTransitions + relaxedDp.GeneratedTransitions,
                                MaxStatesInLayer = Math.Max(directDp.MaxStatesInLayer, relaxedDp.MaxStatesInLayer),
                                FinalStateCount = relaxedDp.FinalStateCount,
                                WasPruned = relaxedDp.WasPruned
                            });
                        }
                    }
                }

                // 2B. MRV Sequential Placement + Branch-and-Bound Relocation (handles tight truck-fit constraints)
                var mrvPlan = TryPlanMrvSequentialWithRelocation(
                    incomingList,
                    warehouses,
                    allCandidateWarehouses,
                    selectedWarehouseIds,
                    companyAllocations,
                    allocationMap,
                    initialInventory,
                    initialTruckRemaining,
                    optimizationResult.Trucks,
                    productMap,
                    shortestDistances,
                    directDp.GeneratedTransitions + relaxedDp.GeneratedTransitions,
                    Math.Max(directDp.MaxStatesInLayer, relaxedDp.MaxStatesInLayer),
                    Math.Max(1, relaxedDp.FinalStateCount),
                    relaxedDp.WasPruned);

                if (mrvPlan != null)
                {
                    candidatePlans.Add(mrvPlan);
                }

                if (candidatePlans.Count > 0)
                {
                    winningPlan = candidatePlans
                        .OrderBy(p => p.TotalRelocationCost)
                        .ThenBy(p => p.DistinctTrips)
                        .ThenBy(p => p.TotalRelocationDistanceKm)
                        .ThenByDescending(p => p.NonSelectedDestinationCount)
                        .ThenBy(p => string.Join(",", p.Assignments))
                        .First();
                }
                else
                {
                    // Diagnose exact failure reason using the most informative failed product
                    var failedProduct = FindFirstInfeasibleIncomingProduct(
                        incomingList,
                        warehouses,
                        allCandidateWarehouses,
                        companyAllocations,
                        allocationMap,
                        initialInventory,
                        initialTruckRemaining,
                        optimizationResult.Trucks,
                        productMap,
                        shortestDistances);

                    string reason = BuildFailureReason(
                        failedProduct,
                        warehouses,
                        allCandidateWarehouses,
                        allocationMap,
                        beforeWhUsage,
                        beforeCompUsage,
                        initialInventory,
                        initialTruckRemaining,
                        productMap,
                        shortestDistances);

                    return Fail(
                        "NoFeasibleAllocation",
                        $"Product {failedProduct.ProductName} (#{failedProduct.ProductID}) cannot be placed in the selected warehouse(s). {reason}",
                        new List<int> { failedProduct.ProductID },
                        new Dictionary<int, string> { [failedProduct.ProductID] = reason });
                }
            }

            // =========================================================================
            // FINALIZE ALLOCATIONS, TRUCK RELOCATIONS & CAPACITY BREAKDOWN
            // =========================================================================
            var dpWarehouseMap = allCandidateWarehouseMap;
            var (finalWhUsage, finalCompUsage) = ComputeAllUsage(winningPlan.FinalInventory, allCandidateWarehouses, companyAllocations, productMap);

            var overCapacityWarehouse = warehouses.FirstOrDefault(warehouse =>
                finalWhUsage[warehouse.WarehouseID].W > warehouse.MaxWeight ||
                finalWhUsage[warehouse.WarehouseID].V > warehouse.MaxVolume);
            if (overCapacityWarehouse != null)
            {
                return Fail(
                    "ExistingInventoryExceedsCapacity",
                    $"Existing inventory at warehouse {overCapacityWarehouse.WarehouseID} exceeds its physical weight or volume capacity after legal relocation planning.");
            }

            var productWarehouseMap = new Dictionary<int, int>();
            var warehouseAllocations = new List<ProductWarehouseAssignment>();
            var truckWarehouses = optimizationResult.Trucks.ToDictionary(t => t.TruckID, _ => new List<int>());

            for (int i = 0; i < incomingList.Count; i++)
            {
                var inc = incomingList[i];
                int whId = winningPlan.Assignments[i];
                var wh = dpWarehouseMap[whId];

                productWarehouseMap[inc.ProductID] = whId;
                warehouseAllocations.Add(new ProductWarehouseAssignment
                {
                    ProductID = inc.ProductID,
                    ProductName = inc.ProductName,
                    CompanyID = inc.CompanyID,
                    WarehouseID = wh.WarehouseID,
                    WarehouseName = wh.WarehouseName,
                    TruckID = inc.TruckID,
                    Weight = inc.Weight,
                    Volume = inc.Volume,
                    Value = inc.Value,
                    IsMandatory = inc.IsMandatory,
                    IsFallbackRelocation = false,
                    RedirectedFromWarehouseID = null,
                    RedirectedFromWarehouseName = string.Empty
                });

                if (!truckWarehouses[inc.TruckID].Contains(whId))
                    truckWarehouses[inc.TruckID].Add(whId);
            }

            var relocations = winningPlan.Relocations;

            foreach (var truck in optimizationResult.Trucks)
            {
                truck.RemainingWeight = (int)Math.Max(0, (long)truck.MaxWeight - truck.UsedWeight);
                truck.RemainingVolume = (int)Math.Max(0, (long)truck.MaxVolume - truck.UsedVolume);
            }

            var truckRelocations = relocations
                .GroupBy(r => r.TruckID)
                .ToDictionary(g => g.Key, g => g.ToList());

            var relocatedDestIds = relocations
                .Select(r => r.DestinationWarehouseID)
                .Where(id => !selectedWarehouseIds.Contains(id))
                .ToHashSet();

            var reportedWarehouses = allCandidateWarehouses
                .Where(w => selectedWarehouseIds.Contains(w.WarehouseID) || relocatedDestIds.Contains(w.WarehouseID))
                .ToList();

            var incomingByWh = warehouseAllocations
                .GroupBy(a => a.WarehouseID)
                .ToDictionary(
                    g => g.Key,
                    g => (W: g.Sum(a => (long)a.Weight), V: g.Sum(a => (long)a.Volume), Count: g.Count()));

            var warehouseCapacities = new List<WarehouseCapacityBreakdown>();
            long reportedWeightCap = 0;
            long reportedVolumeCap = 0;
            long reportedAfterWeight = 0;
            long reportedAfterVolume = 0;

            foreach (var wh in reportedWarehouses)
            {
                var before = beforeWhUsage[wh.WarehouseID];
                var afterExisting = finalWhUsage[wh.WarehouseID];
                incomingByWh.TryGetValue(wh.WarehouseID, out var incTotals);

                long afterW = afterExisting.W + incTotals.W;
                long afterV = afterExisting.V + incTotals.V;

                reportedWeightCap += wh.MaxWeight;
                reportedVolumeCap += wh.MaxVolume;
                reportedAfterWeight += afterW;
                reportedAfterVolume += afterV;

                decimal wUtilWh = wh.MaxWeight == 0 ? 0 : Math.Round((decimal)afterW / wh.MaxWeight * 100, 2);
                decimal vUtilWh = wh.MaxVolume == 0 ? 0 : Math.Round((decimal)afterV / wh.MaxVolume * 100, 2);

                warehouseCapacities.Add(new WarehouseCapacityBreakdown
                {
                    WarehouseID = wh.WarehouseID,
                    WarehouseName = wh.WarehouseName,
                    MaxWeight = wh.MaxWeight,
                    MaxVolume = wh.MaxVolume,
                    BeforeWeight = before.W,
                    BeforeVolume = before.V,
                    AfterWeight = afterW,
                    AfterVolume = afterV,
                    RemainingWeight = Math.Max(0, wh.MaxWeight - afterW),
                    RemainingVolume = Math.Max(0, wh.MaxVolume - afterV),
                    WeightUtilizationPercent = wUtilWh,
                    VolumeUtilizationPercent = vUtilWh,
                    IncomingAssignedCount = incTotals.Count,
                    RelocatedOutCount = relocations.Count(r => r.SourceWarehouseID == wh.WarehouseID),
                    RelocatedInCount = relocations.Count(r => r.DestinationWarehouseID == wh.WarehouseID)
                });
            }

            decimal weightUtil = reportedWeightCap == 0 ? 0 : Math.Round((decimal)reportedAfterWeight / reportedWeightCap * 100, 2);
            decimal volumeUtil = reportedVolumeCap == 0 ? 0 : Math.Round((decimal)reportedAfterVolume / reportedVolumeCap * 100, 2);
            decimal balancedUtil = Math.Round(Math.Min(weightUtil, volumeUtil), 2);

            string status = winningPlan.WasPruned ? "NearOptimal" : "Optimal";
            string msg = relocations.Count > 0
                ? $"All {productWarehouseMap.Count} incoming products allocated to selected warehouses after relocating {relocations.Sum(r => r.Quantity)} existing unit(s) across {relocations.Count} lowest-cost transfer(s)."
                : winningPlan.WasPruned
                    ? $"All {productWarehouseMap.Count} incoming products were allocated within capacity after bounded state pruning."
                    : $"All {productWarehouseMap.Count} incoming products allocated within company and warehouse capacity limits.";

            if (skippedIds.Count > 0)
                msg += $" {skippedIds.Count} optional product(s) skipped (no company quota in selected warehouses): {string.Join(", ", skippedIds)}.";

            stopwatch.Stop();

            var analysis = new WarehouseOptimizationResult
            {
                Success = true,
                IsOptimal = !winningPlan.WasPruned,
                Status = status,
                Message = msg,
                ExecutionMilliseconds = stopwatch.ElapsedMilliseconds,
                TotalIncomingProducts = incomingList.Count,
                TotalWarehouses = reportedWarehouses.Count,
                TotalCompanies = incomingList.Select(x => x.CompanyID).Distinct().Count(),
                AllocatedCount = productWarehouseMap.Count,
                UnallocatedCount = skippedIds.Count,
                UnallocatedProductReasons = skippedReasons,
                RelocationCount = relocations.Count,
                WeightUtilizationPercent = weightUtil,
                VolumeUtilizationPercent = volumeUtil,
                BalancedUtilizationPercent = balancedUtil,
                WarehouseCapacities = warehouseCapacities
            };

            SetComplexityInfo(analysis, incomingList.Count, warehouses);

            return (
                true,
                msg,
                productWarehouseMap,
                warehouseAllocations,
                skippedIds,
                relocations,
                truckWarehouses,
                truckRelocations,
                analysis
            );
        }

        // =========================================================================
        // COMPLEXITY INFO (4 outputs only)
        // =========================================================================

        private static double Log10Add(double a, double b)   // log10(10^a + 10^b)
        {
            if (double.IsNegativeInfinity(a)) return b;
            if (double.IsNegativeInfinity(b)) return a;
            double hi = Math.Max(a, b), lo = Math.Min(a, b);
            return hi + Math.Log10(1 + Math.Pow(10, lo - hi));
        }

        private static string FormatLog10(double log10)
        {
            if (double.IsNegativeInfinity(log10)) return "0";

            if (log10 < 6)
                return Math.Round(Math.Pow(10, log10)).ToString("N0", CultureInfo.InvariantCulture);

            int e = (int)Math.Floor(log10);
            double m = Math.Pow(10, log10 - e);
            return $"≈ {m.ToString("F2", CultureInfo.InvariantCulture)} × 10^{e}";
        }

        // internal so the older WarehouseOptimizer can reuse it
        internal static void SetComplexityInfo(
            WarehouseOptimizationResult analysis,
            int incomingCount,
            List<Warehouse> warehouses)
        {
            int p = incomingCount;
            int w = warehouses.Count;

            // Capacity state space: Π (MaxWeight+1)(MaxVolume+1) over selected warehouses
            double log10Cap = warehouses.Sum(x => Math.Log10(x.MaxWeight + 1.0) + Math.Log10(x.MaxVolume + 1.0));
            double log10W = w > 0 ? Math.Log10(w) : 0;

            // f(P,W) = Σ |S_(i-1)| × W,  |S_i| <= min(capacity space, W^i)
            double log10Transitions = double.NegativeInfinity;
            for (int i = 1; i <= p; i++)
            {
                double log10Prev = Math.Min(log10Cap, (i - 1) * log10W);
                log10Transitions = Log10Add(log10Transitions, log10Prev + log10W);
            }

            analysis.GrowthFormula =
                "f(P,W) = Σ_(i=1..P) |S_(i-1)| × W\n" +
                "|S_i| ≤ min( Π_w (MaxWeight_w+1)(MaxVolume_w+1) , W^i )";

            analysis.GrowthCalculation =
                $"P = {p} incoming products, W = {w} warehouses\n" +
                $"Total assignments = W^P = {w}^{p} = {FormatLog10(p * log10W)}\n" +
                $"Capacity state space = 10^{log10Cap.ToString("F2", CultureInfo.InvariantCulture)}\n" +
                $"f(P,W) = Σ ... = {FormatLog10(log10Transitions)} transitions (worst case)\n" +
                $"Relocation search: branch-and-bound capped at {MaxRelocationSearchNodes:N0} nodes";

            analysis.AlgorithmUsed =
                "Layered Dynamic Programming over incoming products (sparse warehouse + company-quota states), " +
                "then minimum-cost relocation of existing stock using greedy + branch-and-bound";

            analysis.ComplexityClass =
                "NP-hard (strongly NP-hard). Assignment with capacity and company quotas generalizes " +
                "Multiple Knapsack / Bin Packing. The DP is pseudo-polynomial only for a fixed number of " +
                "warehouses; relocation search is exponential in the worst case.";
        }

        private static (
            bool Success,
            List<DPState> BestStates,
            long GeneratedTransitions,
            int MaxStatesInLayer,
            int FinalStateCount,
            bool WasPruned
        ) RunWarehouseDP(
            List<IncomingCargo> incomingList,
            List<Warehouse> dpWarehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            Dictionary<int, (long W, long V)> existingWhUsage,
            Dictionary<(int WId, int CId), (long W, long V)> existingCompUsage,
            bool relaxExistingInventory,
            Dictionary<int, double>? minRelocPenaltyPerWh,
            long maxStatesPerLayer)
        {
            var dpWarehouseIds = dpWarehouses.Select(w => w.WarehouseID).ToHashSet();
            var incomingCompanyIds = incomingList.Select(x => x.CompanyID).Distinct().ToHashSet();
            var dpCompanyAllocations = companyAllocations
                .Where(a => dpWarehouseIds.Contains(a.WarehouseID) && incomingCompanyIds.Contains(a.CompanyID))
                .ToList();

            var wIndexMap = new Dictionary<int, int>();
            for (int i = 0; i < dpWarehouses.Count; i++)
                wIndexMap[dpWarehouses[i].WarehouseID] = i;

            var cIndexMap = new Dictionary<(int, int), int>();
            for (int i = 0; i < dpCompanyAllocations.Count; i++)
                cIndexMap[(dpCompanyAllocations[i].WarehouseID, dpCompanyAllocations[i].CompanyID)] = i;

            long[] initWhArr = new long[dpWarehouses.Count * 2];
            long initTotalW = 0, initTotalV = 0;
            for (int i = 0; i < dpWarehouses.Count; i++)
            {
                int whId = dpWarehouses[i].WarehouseID;
                var u = relaxExistingInventory ? (W: 0L, V: 0L) : existingWhUsage[whId];
                initWhArr[i * 2] = u.W;
                initWhArr[i * 2 + 1] = u.V;
                initTotalW += u.W;
                initTotalV += u.V;
            }

            if (!relaxExistingInventory)
            {
                for (int i = 0; i < dpWarehouses.Count; i++)
                {
                    if (initWhArr[i * 2] > dpWarehouses[i].MaxWeight || initWhArr[i * 2 + 1] > dpWarehouses[i].MaxVolume)
                    {
                        return (false, new List<DPState>(), 0, 0, 0, false);
                    }
                }
            }

            long[] initCompArr = new long[dpCompanyAllocations.Count * 2];
            for (int i = 0; i < dpCompanyAllocations.Count; i++)
            {
                var a = dpCompanyAllocations[i];
                var u = relaxExistingInventory ? (W: 0L, V: 0L) : existingCompUsage[(a.WarehouseID, a.CompanyID)];
                initCompArr[i * 2] = u.W;
                initCompArr[i * 2 + 1] = u.V;
            }

            var initialState = new DPState
            {
                WarehouseUsage = initWhArr,
                CompanyUsage = initCompArr,
                Assignments = Array.Empty<int>(),
                AllocatedCount = 0,
                SelectedWarehouseCount = 0,
                FallbackDistance = 0,
                EstimatedRelocationPenalty = 0,
                StrictQuotaCount = 0,
                TotalWeight = initTotalW,
                TotalVolume = initTotalV
            };

            var currentLayer = new Dictionary<string, DPState>
            {
                [CreateStateKey(initialState)] = initialState
            };

            long totalWhWeightCap = dpWarehouses.Sum(x => (long)x.MaxWeight);
            long totalWhVolumeCap = dpWarehouses.Sum(x => (long)x.MaxVolume);

            long generatedTransitions = 0;
            int maxStatesInLayer = 1;
            bool wasPruned = false;

            for (int idx = 0; idx < incomingList.Count; idx++)
            {
                var prod = incomingList[idx];
                var nextLayer = new Dictionary<string, DPState>();

                foreach (var state in currentLayer.Values)
                {
                    foreach (var wh in dpWarehouses)
                    {
                        int wIdx = wIndexMap[wh.WarehouseID];
                        long newWW = state.WarehouseUsage[wIdx * 2] + prod.Weight;
                        long newWV = state.WarehouseUsage[wIdx * 2 + 1] + prod.Volume;
                        var compKey = (wh.WarehouseID, prod.CompanyID);

                        if (newWW > wh.MaxWeight || newWV > wh.MaxVolume || !cIndexMap.TryGetValue(compKey, out int cIdx))
                            continue;

                        var alloc = allocationMap[compKey];
                        long newCW = state.CompanyUsage[cIdx * 2] + prod.Weight;
                        long newCV = state.CompanyUsage[cIdx * 2 + 1] + prod.Volume;
                        if (newCW > alloc.WeightAllocation || newCV > alloc.VolumeAllocation)
                            continue;

                        double addedRelocPenalty = 0;
                        if (relaxExistingInventory)
                        {
                            long prevWhW = state.WarehouseUsage[wIdx * 2];
                            long prevWhV = state.WarehouseUsage[wIdx * 2 + 1];
                            long freeWhW = Math.Max(0, wh.MaxWeight - existingWhUsage[wh.WarehouseID].W);
                            long freeWhV = Math.Max(0, wh.MaxVolume - existingWhUsage[wh.WarehouseID].V);
                            long prevWhOver = Math.Max(0, prevWhW - freeWhW) + Math.Max(0, prevWhV - freeWhV);
                            long newWhOver = Math.Max(0, newWW - freeWhW) + Math.Max(0, newWV - freeWhV);

                            var existComp = existingCompUsage[compKey];
                            long prevCompW = state.CompanyUsage[cIdx * 2];
                            long prevCompV = state.CompanyUsage[cIdx * 2 + 1];
                            long freeCompW = Math.Max(0, alloc.WeightAllocation - existComp.W);
                            long freeCompV = Math.Max(0, alloc.VolumeAllocation - existComp.V);
                            long prevCompOver = Math.Max(0, prevCompW - freeCompW) + Math.Max(0, prevCompV - freeCompV);
                            long newCompOver = Math.Max(0, newCW - freeCompW) + Math.Max(0, newCV - freeCompV);

                            long deltaOver = Math.Max(newWhOver - prevWhOver, newCompOver - prevCompOver);
                            if (deltaOver > 0)
                            {
                                double distFactor = minRelocPenaltyPerWh != null &&
                                                    minRelocPenaltyPerWh.TryGetValue(wh.WarehouseID, out double d) &&
                                                    double.IsFinite(d)
                                    ? Math.Max(1.0, d)
                                    : 10000.0;
                                addedRelocPenalty = deltaOver * distFactor;
                            }
                        }

                        var allocState = CreateNextState(
                            state,
                            wh.WarehouseID,
                            prod.Weight,
                            prod.Volume,
                            allocated: true,
                            strictQuota: true,
                            isSelectedWarehouse: true,
                            fallbackDistance: 0,
                            estimatedRelocPenalty: addedRelocPenalty);

                        allocState.WarehouseUsage[wIdx * 2] = newWW;
                        allocState.WarehouseUsage[wIdx * 2 + 1] = newWV;
                        allocState.CompanyUsage[cIdx * 2] = newCW;
                        allocState.CompanyUsage[cIdx * 2 + 1] = newCV;

                        AddState(nextLayer, allocState);
                        generatedTransitions++;
                    }
                }

                if (nextLayer.Count == 0)
                    return (false, new List<DPState>(), generatedTransitions, maxStatesInLayer, 0, wasPruned);

                maxStatesInLayer = Math.Max(maxStatesInLayer, nextLayer.Count);
                long whBeam = dpWarehouses.Count >= 4 ? 12000L : 30000L;
                long stateLimit = Math.Min(maxStatesPerLayer, whBeam);

                if (nextLayer.Count > stateLimit)
                {
                    wasPruned = true;
                    currentLayer = nextLayer.Values
                        .OrderByDescending(s => s.AllocatedCount)
                        .ThenBy(s => s.EstimatedRelocationPenalty)
                        .ThenByDescending(s => StateBalancedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                        .ThenByDescending(s => StateCombinedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                        .ThenBy(s => string.Join(",", s.Assignments))
                        .Take((int)stateLimit)
                        .ToDictionary(CreateStateKey);
                }
                else
                {
                    currentLayer = nextLayer;
                }
            }

            var orderedStates = currentLayer.Values
                .OrderByDescending(s => s.AllocatedCount)
                .ThenBy(s => s.EstimatedRelocationPenalty)
                .ThenByDescending(s => StateBalancedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                .ThenByDescending(s => StateCombinedUtilization(s, totalWhWeightCap, totalWhVolumeCap))
                .ThenBy(s => string.Join(",", s.Assignments))
                .ToList();

            return (orderedStates.Count > 0, orderedStates, generatedTransitions, maxStatesInLayer, currentLayer.Count, wasPruned);
        }

        private static RelocationPlanResult? TryPlanRelocationsForAssignment(
            List<IncomingCargo> incomingList,
            int[] assignments,
            List<Warehouse> selectedWarehouses,
            List<Warehouse> allCandidateWarehouses,
            HashSet<int> selectedWarehouseIds,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> initialInventory,
            Dictionary<int, (long Weight, long Volume)> initialTruckRemaining,
            List<TruckResult> trucks,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            var workingInventory = CloneInventory(initialInventory);
            var allRelocations = new List<RelocationDetail>();

            var reservedWh = allCandidateWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
            var reservedComp = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));
            var deliveringTrucksByWh = selectedWarehouses.ToDictionary(w => w.WarehouseID, _ => new HashSet<int>());
            var truckStops = trucks.ToDictionary(t => t.TruckID, _ => new HashSet<int>());

            for (int i = 0; i < incomingList.Count; i++)
            {
                var inc = incomingList[i];
                int whId = assignments[i];
                reservedWh[whId] = (reservedWh[whId].W + inc.Weight, reservedWh[whId].V + inc.Volume);
                var cKey = (whId, inc.CompanyID);
                if (reservedComp.ContainsKey(cKey))
                    reservedComp[cKey] = (reservedComp[cKey].W + inc.Weight, reservedComp[cKey].V + inc.Volume);
                deliveringTrucksByWh[whId].Add(inc.TruckID);
                truckStops[inc.TruckID].Add(whId);
            }

            var (curW, curC) = ComputeAllUsage(workingInventory, allCandidateWarehouses, companyAllocations, productMap);

            // Compute deficits for every selected warehouse
            var overloadedWarehouses = new List<(Warehouse Warehouse, WarehouseDeficit Deficit)>();
            foreach (var wh in selectedWarehouses)
            {
                var deficit = ComputeWarehouseDeficit(
                    wh,
                    curW[wh.WarehouseID],
                    reservedWh[wh.WarehouseID],
                    curC,
                    reservedComp,
                    companyAllocations,
                    allocationMap);

                if (!deficit.IsSatisfied)
                    overloadedWarehouses.Add((wh, deficit));
            }

            // Solve tightest/largest deficit warehouses first
            overloadedWarehouses = overloadedWarehouses
                .OrderByDescending(x => x.Deficit.TotalRemainingUnits)
                .ThenBy(x => x.Warehouse.WarehouseID)
                .ToList();

            decimal totalCost = 0m;
            double totalDist = 0d;
            int totalTrips = 0;

            foreach (var (sourceWh, _) in overloadedWarehouses)
            {
                var (uW, uC) = ComputeAllUsage(workingInventory, allCandidateWarehouses, companyAllocations, productMap);
                var currentDeficit = ComputeWarehouseDeficit(
                    sourceWh,
                    uW[sourceWh.WarehouseID],
                    reservedWh[sourceWh.WarehouseID],
                    uC,
                    reservedComp,
                    companyAllocations,
                    allocationMap);

                if (currentDeficit.IsSatisfied)
                    continue;

                var truckCap = CreateTruckCapacityAfterUnload(trucks, incomingList, assignments, sourceWh.WarehouseID);
                var whResult = SolveWarehouseRelocation(
                    sourceWh,
                    currentDeficit,
                    allCandidateWarehouses,
                    selectedWarehouseIds,
                    companyAllocations,
                    allocationMap,
                    workingInventory,
                    truckCap,
                    reservedWh,
                    reservedComp,
                    trucks,
                    deliveringTrucksByWh[sourceWh.WarehouseID],
                    truckStops,
                    productMap,
                    shortestDistances);

                if (whResult == null || !whResult.Success)
                    return null;

                workingInventory = whResult.UpdatedInventory;
                allRelocations.AddRange(whResult.Relocations);
                totalCost += whResult.TotalCost;
                totalDist += whResult.TotalDistanceKm;
                totalTrips += whResult.DistinctTrips;

                foreach (var rel in whResult.Relocations)
                {
                    if (truckStops.TryGetValue(rel.TruckID, out var stops))
                    {
                        stops.Add(rel.SourceWarehouseID);
                        stops.Add(rel.DestinationWarehouseID);
                    }
                }
            }

            return new RelocationPlanResult
            {
                Success = true,
                Relocations = MergeRelocations(allRelocations),
                UpdatedInventory = workingInventory,
                UpdatedTruckRemaining = SubtractRelocationFromCapacity(
                    CreateFullTruckCapacity(trucks),
                    allRelocations),
                TotalCost = totalCost,
                TotalDistanceKm = totalDist,
                DistinctTrips = totalTrips
            };
        }

        private static GlobalAllocationPlan? TryPlanMrvSequentialWithRelocation(
            List<IncomingCargo> incomingList,
            List<Warehouse> selectedWarehouses,
            List<Warehouse> allCandidateWarehouses,
            HashSet<int> selectedWarehouseIds,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> initialInventory,
            Dictionary<int, (long Weight, long Volume)> initialTruckRemaining,
            List<TruckResult> trucks,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances,
            long generatedTransitions,
            int maxStatesInLayer,
            int finalStateCount,
            bool wasPruned)
        {
            var workingInventory = CloneInventory(initialInventory);
            var reservedWh = allCandidateWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
            var reservedComp = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));
            var truckStops = trucks.ToDictionary(t => t.TruckID, _ => new HashSet<int>());
            var deliveringTrucksByWh = selectedWarehouses.ToDictionary(w => w.WarehouseID, _ => new HashSet<int>());
            var allRelocations = new List<RelocationDetail>();

            decimal totalCost = 0m;
            double totalDist = 0d;
            int totalTrips = 0;

            // Map original index to preserve output order in Assignments[]
            var indexedIncoming = incomingList
                .Select((item, idx) => (Item: item, Index: idx))
                .OrderByDescending(x => x.Item.IsMandatory)
                .ThenBy(x => selectedWarehouses.Count(w =>
                    allocationMap.TryGetValue((w.WarehouseID, x.Item.CompanyID), out var alloc) &&
                    alloc.WeightAllocation >= x.Item.Weight &&
                    alloc.VolumeAllocation >= x.Item.Volume &&
                    w.MaxWeight >= x.Item.Weight &&
                    w.MaxVolume >= x.Item.Volume))
                .ThenByDescending(x => x.Item.Weight + x.Item.Volume)
                .ThenBy(x => x.Item.ProductID)
                .ToList();

            int[] assignments = new int[incomingList.Count];

            for (int step = 0; step < indexedIncoming.Count; step++)
            {
                var (inc, origIdx) = indexedIncoming[step];
                var (wU, cU) = ComputeAllUsage(workingInventory, allCandidateWarehouses, companyAllocations, productMap);

                // Look for direct fit in selected warehouses first (0 relocation cost)
                var directCandidates = selectedWarehouses
                    .Where(w =>
                    {
                        var key = (w.WarehouseID, inc.CompanyID);
                        if (!allocationMap.TryGetValue(key, out var alloc)) return false;
                        return cU[key].W + reservedComp[key].W + inc.Weight <= alloc.WeightAllocation &&
                               cU[key].V + reservedComp[key].V + inc.Volume <= alloc.VolumeAllocation &&
                               wU[w.WarehouseID].W + reservedWh[w.WarehouseID].W + inc.Weight <= w.MaxWeight &&
                               wU[w.WarehouseID].V + reservedWh[w.WarehouseID].V + inc.Volume <= w.MaxVolume;
                    })
                    .OrderByDescending(w => truckStops[inc.TruckID].Contains(w.WarehouseID) ? 1 : 0)
                    .ThenBy(w =>
                    {
                        long remW = w.MaxWeight - wU[w.WarehouseID].W - reservedWh[w.WarehouseID].W - inc.Weight;
                        long remV = w.MaxVolume - wU[w.WarehouseID].V - reservedWh[w.WarehouseID].V - inc.Volume;
                        return remW + remV;
                    })
                    .ThenBy(w => w.WarehouseID)
                    .ToList();

                if (directCandidates.Count > 0)
                {
                    var chosen = directCandidates[0];
                    assignments[origIdx] = chosen.WarehouseID;
                    reservedWh[chosen.WarehouseID] = (reservedWh[chosen.WarehouseID].W + inc.Weight, reservedWh[chosen.WarehouseID].V + inc.Volume);
                    var key = (chosen.WarehouseID, inc.CompanyID);
                    reservedComp[key] = (reservedComp[key].W + inc.Weight, reservedComp[key].V + inc.Volume);
                    truckStops[inc.TruckID].Add(chosen.WarehouseID);
                    deliveringTrucksByWh[chosen.WarehouseID].Add(inc.TruckID);
                    continue;
                }

                // No direct fit: try each eligible selected warehouse via minimum-cost existing stock relocation
                var eligibleWhs = selectedWarehouses
                    .Where(w =>
                        allocationMap.TryGetValue((w.WarehouseID, inc.CompanyID), out var alloc) &&
                        alloc.WeightAllocation >= inc.Weight &&
                        alloc.VolumeAllocation >= inc.Volume &&
                        w.MaxWeight >= inc.Weight &&
                        w.MaxVolume >= inc.Volume)
                    .OrderByDescending(w => truckStops[inc.TruckID].Contains(w.WarehouseID) ? 1 : 0)
                    .ThenBy(w => w.WarehouseID)
                    .ToList();

                Warehouse? bestWh = null;
                RelocationPlanResult? bestReloc = null;

                foreach (var wh in eligibleWhs)
                {
                    var snapInv = CloneInventory(workingInventory);
                    var snapResWh = new Dictionary<int, (long W, long V)>(reservedWh);
                    var snapResComp = new Dictionary<(int, int), (long W, long V)>(reservedComp);

                    snapResWh[wh.WarehouseID] = (snapResWh[wh.WarehouseID].W + inc.Weight, snapResWh[wh.WarehouseID].V + inc.Volume);
                    var compKey = (wh.WarehouseID, inc.CompanyID);
                    snapResComp[compKey] = (snapResComp[compKey].W + inc.Weight, snapResComp[compKey].V + inc.Volume);

                    var trialAssignments = (int[])assignments.Clone();
                    trialAssignments[origIdx] = wh.WarehouseID;
                    var snapTrucks = CreateTruckCapacityAfterUnload(trucks, incomingList, trialAssignments, wh.WarehouseID);

                    var deficit = ComputeWarehouseDeficit(
                        wh,
                        wU[wh.WarehouseID],
                        snapResWh[wh.WarehouseID],
                        cU,
                        snapResComp,
                        companyAllocations,
                        allocationMap);

                    var delivTrucks = new HashSet<int>(deliveringTrucksByWh[wh.WarehouseID]) { inc.TruckID };

                    var candidateResult = SolveWarehouseRelocation(
                        wh,
                        deficit,
                        allCandidateWarehouses,
                        selectedWarehouseIds,
                        companyAllocations,
                        allocationMap,
                        snapInv,
                        snapTrucks,
                        snapResWh,
                        snapResComp,
                        trucks,
                        delivTrucks,
                        truckStops,
                        productMap,
                        shortestDistances);

                    if (candidateResult == null || !candidateResult.Success)
                        continue;

                    if (bestReloc == null ||
                        candidateResult.TotalCost < bestReloc.TotalCost ||
                        (candidateResult.TotalCost == bestReloc.TotalCost && candidateResult.DistinctTrips < bestReloc.DistinctTrips) ||
                        (candidateResult.TotalCost == bestReloc.TotalCost && candidateResult.DistinctTrips == bestReloc.DistinctTrips && candidateResult.TotalDistanceKm < bestReloc.TotalDistanceKm))
                    {
                        bestReloc = candidateResult;
                        bestWh = wh;
                    }
                }

                if (bestWh == null || bestReloc == null)
                    return null;

                assignments[origIdx] = bestWh.WarehouseID;
                workingInventory = bestReloc.UpdatedInventory;
                reservedWh[bestWh.WarehouseID] = (reservedWh[bestWh.WarehouseID].W + inc.Weight, reservedWh[bestWh.WarehouseID].V + inc.Volume);
                var winCompKey = (bestWh.WarehouseID, inc.CompanyID);
                reservedComp[winCompKey] = (reservedComp[winCompKey].W + inc.Weight, reservedComp[winCompKey].V + inc.Volume);
                truckStops[inc.TruckID].Add(bestWh.WarehouseID);
                deliveringTrucksByWh[bestWh.WarehouseID].Add(inc.TruckID);
                allRelocations.AddRange(bestReloc.Relocations);
                totalCost += bestReloc.TotalCost;
                totalDist += bestReloc.TotalDistanceKm;
                totalTrips += bestReloc.DistinctTrips;

                foreach (var rel in bestReloc.Relocations)
                {
                    truckStops[rel.TruckID].Add(rel.SourceWarehouseID);
                    truckStops[rel.TruckID].Add(rel.DestinationWarehouseID);
                }
            }

            var merged = MergeRelocations(allRelocations);
            return new GlobalAllocationPlan
            {
                Assignments = assignments,
                Relocations = merged,
                FinalInventory = workingInventory,
                TruckRemaining = SubtractRelocationFromCapacity(CreateFullTruckCapacity(trucks), merged),
                TotalRelocationCost = totalCost,
                TotalRelocationDistanceKm = totalDist,
                DistinctTrips = totalTrips,
                NonSelectedDestinationCount = merged.Count(r => !selectedWarehouseIds.Contains(r.DestinationWarehouseID)),
                GeneratedTransitions = generatedTransitions,
                MaxStatesInLayer = maxStatesInLayer,
                FinalStateCount = finalStateCount,
                WasPruned = wasPruned
            };
        }

        private static RelocationPlanResult? SolveWarehouseRelocation(
            Warehouse sourceWh,
            WarehouseDeficit initialDeficit,
            List<Warehouse> allCandidateWarehouses,
            HashSet<int> selectedWarehouseIds,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> workingInventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            Dictionary<int, (long W, long V)> reservedWh,
            Dictionary<(int WarehouseID, int CompanyID), (long W, long V)> reservedComp,
            List<TruckResult> trucks,
            HashSet<int> deliveringTruckIds,
            Dictionary<int, HashSet<int>> truckStops,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            var greedy = SolveWarehouseRelocationGreedy(
                sourceWh,
                initialDeficit,
                allCandidateWarehouses,
                selectedWarehouseIds,
                companyAllocations,
                allocationMap,
                workingInventory,
                truckRemaining,
                reservedWh,
                reservedComp,
                trucks,
                deliveringTruckIds,
                truckStops,
                productMap,
                shortestDistances);
            if (greedy != null && greedy.Success)
                return greedy;

            return SolveWarehouseRelocationBranchAndBound(
                sourceWh,
                initialDeficit,
                allCandidateWarehouses,
                selectedWarehouseIds,
                companyAllocations,
                allocationMap,
                workingInventory,
                truckRemaining,
                reservedWh,
                reservedComp,
                trucks,
                deliveringTruckIds,
                truckStops,
                productMap,
                shortestDistances);
        }

        private static RelocationPlanResult? SolveWarehouseRelocationGreedy(
            Warehouse sourceWh,
            WarehouseDeficit initialDeficit,
            List<Warehouse> allCandidateWarehouses,
            HashSet<int> selectedWarehouseIds,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> workingInventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            Dictionary<int, (long W, long V)> reservedWh,
            Dictionary<(int WarehouseID, int CompanyID), (long W, long V)> reservedComp,
            List<TruckResult> trucks,
            HashSet<int> deliveringTruckIds,
            Dictionary<int, HashSet<int>> truckStops,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            if (initialDeficit.IsSatisfied)
            {
                return new RelocationPlanResult
                {
                    Success = true,
                    UpdatedInventory = CloneInventory(workingInventory),
                    UpdatedTruckRemaining = new Dictionary<int, (long Weight, long Volume)>(truckRemaining)
                };
            }

            if (shortestDistances == null)
                return null;

            var def = CloneDeficit(initialDeficit);
            var qtyLeft = workingInventory.Select(i => i.Quantity).ToArray();
            var truckRem = new Dictionary<int, (long Weight, long Volume)>(truckRemaining);
            var (initDestW, initDestC) = ComputeAllUsage(workingInventory, allCandidateWarehouses, companyAllocations, productMap);
            var destWhRem = BuildDestinationFreePhysical(sourceWh, allCandidateWarehouses, reservedWh, initDestW);
            var destCompRem = BuildDestinationFreeCompany(sourceWh, companyAllocations, reservedComp, initDestC);
            var moves = new List<RelocationMove>();
            var activeTrips = new HashSet<(int TruckId, int DestId)>();
            var usedDetour = new HashSet<int>();
            decimal totalCost = 0m;
            double totalDist = 0d;

            int safety = 0;
            while (!def.IsSatisfied && safety++ < 5000)
            {
                RelocationMove? best = null;
                double bestScore = double.PositiveInfinity;
                int bestInvIdx = -1;
                TruckResult? bestTruck = null;
                Warehouse? bestDest = null;
                double bestLeg = 0;
                double bestDetour = 0;
                List<int> bestPossible = new();

                for (int invIdx = 0; invIdx < workingInventory.Count; invIdx++)
                {
                    if (qtyLeft[invIdx] <= 0) continue;
                    var item = workingInventory[invIdx];
                    if (item.WarehouseID != sourceWh.WarehouseID) continue;
                    if (!productMap.TryGetValue(item.ProductID, out var prod)) continue;
                    if (prod.Weight <= 0 && prod.Volume <= 0) continue;
                    if (!ItemReducesDeficit(def, item.CompanyID, prod.Weight, prod.Volume)) continue;

                    var dests = new List<(Warehouse Dest, double Dist)>();
                    foreach (var dest in allCandidateWarehouses)
                    {
                        if (dest.WarehouseID == sourceWh.WarehouseID) continue;
                        if (!destWhRem.TryGetValue(dest.WarehouseID, out var whFree)) continue;
                        if (!shortestDistances.TryGetValue($"{sourceWh.WarehouseID}->{dest.WarehouseID}", out double dist) || !double.IsFinite(dist))
                            continue;
                        if (whFree.W < prod.Weight || whFree.V < prod.Volume) continue;
                        // Legal relocation: destination must have a company allocation with enough room
                        if (!destCompRem.TryGetValue((dest.WarehouseID, item.CompanyID), out var cFree) ||
                            cFree.W < prod.Weight || cFree.V < prod.Volume)
                            continue;
                        dests.Add((dest, dist));
                    }

                    if (dests.Count == 0) continue;
                    dests = dests
                        .OrderBy(x => x.Dist)
                        .ThenBy(x => selectedWarehouseIds.Contains(x.Dest.WarehouseID) ? 1 : 0)
                        .ThenBy(x => x.Dest.WarehouseID)
                        .ToList();

                    foreach (var (dest, legDist) in dests)
                    {
                        foreach (var truck in trucks)
                        {
                            if (!truckRem.TryGetValue(truck.TruckID, out var tRem) ||
                                tRem.Weight < prod.Weight || tRem.Volume < prod.Volume)
                                continue;

                            double detour = GetTruckDetourDistance(truck.TruckID, sourceWh.WarehouseID, deliveringTruckIds, truckStops, shortestDistances);
                            double score = legDist + detour;
                            bool sameCompanyHelp =
                                (def.CompanyWeight.TryGetValue(item.CompanyID, out long cw) && cw > 0) ||
                                (def.CompanyVolume.TryGetValue(item.CompanyID, out long cv) && cv > 0);
                            if (!sameCompanyHelp && (def.PhysicalWeight > 0 || def.PhysicalVolume > 0))
                                score += 0.0001;
                            if (deliveringTruckIds.Contains(truck.TruckID))
                                score -= 0.01;

                            if (score < bestScore ||
                                (Math.Abs(score - bestScore) < 1e-9 && (best == null || prod.Weight + prod.Volume > best.UnitWeight + best.UnitVolume)))
                            {
                                bestScore = score;
                                bestInvIdx = invIdx;
                                bestTruck = truck;
                                bestDest = dest;
                                bestLeg = legDist;
                                bestDetour = detour;
                                bestPossible = dests.Select(d => d.Dest.WarehouseID).ToList();
                                best = new RelocationMove(
                                    invIdx,
                                    prod.ProductID,
                                    prod.ProductName,
                                    item.CompanyID,
                                    prod.Weight,
                                    prod.Volume,
                                    prod.Value,
                                    dest.WarehouseID,
                                    dest.WarehouseName,
                                    truck.TruckID,
                                    1,
                                    legDist,
                                    0m,
                                    !selectedWarehouseIds.Contains(dest.WarehouseID),
                                    bestPossible);
                            }
                        }
                    }
                }

                if (best == null || bestTruck == null || bestDest == null || bestInvIdx < 0)
                    return null;

                var invItem = workingInventory[bestInvIdx];
                var p = productMap[invItem.ProductID];
                def.CompanyWeight.TryGetValue(invItem.CompanyID, out long needCW);
                def.CompanyVolume.TryGetValue(invItem.CompanyID, out long needCV);
                long needW = Math.Max(def.PhysicalWeight, needCW);
                long needV = Math.Max(def.PhysicalVolume, needCV);

                var tLeft = truckRem[bestTruck.TruckID];
                var dWh = destWhRem[bestDest.WarehouseID];
                destCompRem.TryGetValue((bestDest.WarehouseID, invItem.CompanyID), out var dComp);
                bool hasCompCap = destCompRem.ContainsKey((bestDest.WarehouseID, invItem.CompanyID));

                int maxByTruckW = p.Weight > 0 ? (int)(tLeft.Weight / p.Weight) : qtyLeft[bestInvIdx];
                int maxByTruckV = p.Volume > 0 ? (int)(tLeft.Volume / p.Volume) : qtyLeft[bestInvIdx];
                int maxByDestW = p.Weight > 0 ? (int)(dWh.W / p.Weight) : qtyLeft[bestInvIdx];
                int maxByDestV = p.Volume > 0 ? (int)(dWh.V / p.Volume) : qtyLeft[bestInvIdx];
                if (hasCompCap && p.Weight > 0) maxByDestW = Math.Min(maxByDestW, (int)(dComp.W / p.Weight));
                if (hasCompCap && p.Volume > 0) maxByDestV = Math.Min(maxByDestV, (int)(dComp.V / p.Volume));

                int maxMoveable = Math.Min(qtyLeft[bestInvIdx], Math.Min(Math.Min(maxByTruckW, maxByTruckV), Math.Min(maxByDestW, maxByDestV)));
                if (maxMoveable <= 0) return null;

                int neededUnits = 1;
                if (p.Weight > 0 && needW > 0)
                    neededUnits = Math.Max(neededUnits, (int)((needW + p.Weight - 1) / p.Weight));
                if (p.Volume > 0 && needV > 0)
                    neededUnits = Math.Max(neededUnits, (int)((needV + p.Volume - 1) / p.Volume));
                int qty = Math.Min(maxMoveable, neededUnits);

                long moveW = (long)p.Weight * qty;
                long moveV = (long)p.Volume * qty;
                qtyLeft[bestInvIdx] -= qty;
                truckRem[bestTruck.TruckID] = (tLeft.Weight - moveW, tLeft.Volume - moveV);
                destWhRem[bestDest.WarehouseID] = (dWh.W - moveW, dWh.V - moveV);
                if (hasCompCap)
                    destCompRem[(bestDest.WarehouseID, invItem.CompanyID)] = (dComp.W - moveW, dComp.V - moveV);

                def.PhysicalWeight -= moveW;
                def.PhysicalVolume -= moveV;
                if (def.CompanyWeight.ContainsKey(invItem.CompanyID))
                    def.CompanyWeight[invItem.CompanyID] -= moveW;
                if (def.CompanyVolume.ContainsKey(invItem.CompanyID))
                    def.CompanyVolume[invItem.CompanyID] -= moveV;

                var tripKey = (bestTruck.TruckID, bestDest.WarehouseID);
                decimal added = 0m;
                if (activeTrips.Add(tripKey))
                {
                    added += Math.Round((decimal)bestLeg * CostPerKm, 2);
                    totalDist += bestLeg;
                }
                if (bestDetour > 0 && usedDetour.Add(bestTruck.TruckID))
                {
                    added += Math.Round((decimal)bestDetour * CostPerKm, 2);
                    totalDist += bestDetour;
                }
                totalCost += added;

                moves.Add(best with { Quantity = qty, IncrementalCost = added, PossibleDestinationWarehouseIDs = bestPossible });
            }

            if (!def.IsSatisfied)
                return null;

            return BuildRelocationResult(sourceWh, workingInventory, truckRemaining, moves, totalCost, totalDist, activeTrips.Count, productMap);
        }

        private static RelocationPlanResult? SolveWarehouseRelocationBranchAndBound(
            Warehouse sourceWh,
            WarehouseDeficit initialDeficit,
            List<Warehouse> allCandidateWarehouses,
            HashSet<int> selectedWarehouseIds,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> workingInventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            Dictionary<int, (long W, long V)> reservedWh,
            Dictionary<(int WarehouseID, int CompanyID), (long W, long V)> reservedComp,
            List<TruckResult> trucks,
            HashSet<int> deliveringTruckIds,
            Dictionary<int, HashSet<int>> truckStops,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            if (initialDeficit.IsSatisfied)
            {
                return new RelocationPlanResult
                {
                    Success = true,
                    UpdatedInventory = CloneInventory(workingInventory),
                    UpdatedTruckRemaining = new Dictionary<int, (long Weight, long Volume)>(truckRemaining)
                };
            }

            if (shortestDistances == null)
                return null;

            var (initDestW, initDestC) = ComputeAllUsage(workingInventory, allCandidateWarehouses, companyAllocations, productMap);
            var destFreeWh = BuildDestinationFreePhysical(sourceWh, allCandidateWarehouses, reservedWh, initDestW);
            var destFreeComp = BuildDestinationFreeCompany(sourceWh, companyAllocations, reservedComp, initDestC);

            double GetDetourDistance(int truckId) =>
                GetTruckDetourDistance(truckId, sourceWh.WarehouseID, deliveringTruckIds, truckStops, shortestDistances);

            var sourceItemIndices = new List<int>();
            for (int idx = 0; idx < workingInventory.Count; idx++)
            {
                var item = workingInventory[idx];
                if (item.WarehouseID != sourceWh.WarehouseID || item.Quantity <= 0) continue;
                var p = productMap[item.ProductID];
                if (p.Weight <= 0 && p.Volume <= 0) continue;

                // Item can only help if either its company has a quota deficit OR physical capacity has a deficit
                bool helpsCompany =
                    (initialDeficit.CompanyWeight.TryGetValue(item.CompanyID, out long cw) && cw > 0) ||
                    (initialDeficit.CompanyVolume.TryGetValue(item.CompanyID, out long cv) && cv > 0);
                bool helpsPhysical = initialDeficit.PhysicalWeight > 0 || initialDeficit.PhysicalVolume > 0;
                if (!helpsCompany && !helpsPhysical) continue;

                // Must fit in at least one truck's remaining container capacity (1 unit)
                bool fitsAnyTruck = trucks.Any(t =>
                    truckRemaining.TryGetValue(t.TruckID, out var rem) &&
                    rem.Weight >= p.Weight &&
                    rem.Volume >= p.Volume);
                if (!fitsAnyTruck) continue;

                sourceItemIndices.Add(idx);
            }

            if (sourceItemIndices.Count == 0)
                return null;

            // Build possible destination warehouses per inventory item
            var possibleDestsByInvIdx = new Dictionary<int, List<(Warehouse Dest, double Dist)>>();
            foreach (int invIdx in sourceItemIndices)
            {
                var item = workingInventory[invIdx];
                var p = productMap[item.ProductID];
                var dests = new List<(Warehouse Dest, double Dist)>();

                foreach (var dest in allCandidateWarehouses)
                {
                    if (dest.WarehouseID == sourceWh.WarehouseID) continue;
                    if (!destFreeWh.TryGetValue(dest.WarehouseID, out var whFree)) continue;
                    if (!shortestDistances.TryGetValue($"{sourceWh.WarehouseID}->{dest.WarehouseID}", out double dist) || !double.IsFinite(dist))
                        continue;
                    if (whFree.W < p.Weight || whFree.V < p.Volume) continue;
                    // Legal relocation: destination must have a company allocation with enough room
                    if (!destFreeComp.TryGetValue((dest.WarehouseID, item.CompanyID), out var compFree) ||
                        compFree.W < p.Weight || compFree.V < p.Volume)
                        continue;
                    dests.Add((dest, dist));
                }

                dests = dests
                    .OrderBy(x => x.Dist)
                    .ThenBy(x => selectedWarehouseIds.Contains(x.Dest.WarehouseID) ? 1 : 0)
                    .ThenByDescending(x => destFreeWh[x.Dest.WarehouseID].W + destFreeWh[x.Dest.WarehouseID].V)
                    .ThenBy(x => x.Dest.WarehouseID)
                    .ToList();

                if (dests.Count > 0)
                    possibleDestsByInvIdx[invIdx] = dests;
            }

            // Build sorted candidate options (InventoryIndex, DestWarehouse, Truck, LegDistance, DetourDist)
            var candidateOptions = new List<(int InvIdx, Warehouse Dest, TruckResult Truck, double LegDist, double DetourDist, bool IsNewWh)>();
            foreach (var kvp in possibleDestsByInvIdx)
            {
                int invIdx = kvp.Key;
                var item = workingInventory[invIdx];
                var p = productMap[item.ProductID];

                foreach (var (dest, legDist) in kvp.Value)
                {
                    foreach (var truck in trucks)
                    {
                        var rem = truckRemaining[truck.TruckID];
                        if (rem.Weight < p.Weight || rem.Volume < p.Volume) continue;

                        double detour = GetDetourDistance(truck.TruckID);
                        candidateOptions.Add((
                            invIdx,
                            dest,
                            truck,
                            legDist,
                            detour,
                            !selectedWarehouseIds.Contains(dest.WarehouseID)));
                    }
                }
            }

            if (candidateOptions.Count == 0)
                return null;

            // Sort options by lowest cost (legDist + detour), preferring same truck and non-selected new warehouses
            candidateOptions = candidateOptions
                .OrderBy(o => o.LegDist + o.DetourDist)
                .ThenBy(o => o.DetourDist)
                .ThenBy(o => o.IsNewWh ? 0 : 1)
                .ThenByDescending(o =>
                {
                    var p = productMap[workingInventory[o.InvIdx].ProductID];
                    bool sameCo = (initialDeficit.CompanyWeight.TryGetValue(p.CompanyID, out long cw) && cw > 0) ||
                                  (initialDeficit.CompanyVolume.TryGetValue(p.CompanyID, out long cv) && cv > 0);
                    return (sameCo ? 1_000_000L : 0L) + p.Weight + p.Volume;
                })
                .ThenBy(o => o.Truck.TruckID)
                .ThenBy(o => o.Dest.WarehouseID)
                .ThenBy(o => workingInventory[o.InvIdx].ProductID)
                .ToList();

            // State arrays for branch-and-bound
            var itemQtyLeft = workingInventory.Select(i => i.Quantity).ToArray();
            var truckRemCur = new Dictionary<int, (long W, long V)>(
                truckRemaining.ToDictionary(k => k.Key, v => (v.Value.Weight, v.Value.Volume)));
            var destWhRemCur = new Dictionary<int, (long W, long V)>(destFreeWh);
            var destCompRemCur = new Dictionary<(int, int), (long W, long V)>(destFreeComp);
            var activeTrips = new Dictionary<(int TruckId, int DestId), int>();
            var truckDetourUsed = new Dictionary<int, int>();

            var currentMoves = new List<RelocationMove>();
            List<RelocationMove>? bestMoves = null;
            decimal bestCost = decimal.MaxValue;
            double bestDist = double.MaxValue;
            int bestTrips = int.MaxValue;
            int visitedNodes = 0;

            decimal ComputePlanCost(out double totalDistanceKm, out int tripCount)
            {
                decimal cost = 0m;
                totalDistanceKm = 0d;
                tripCount = activeTrips.Count(kv => kv.Value > 0);

                foreach (var kv in activeTrips)
                {
                    if (kv.Value <= 0) continue;
                    double legDist = shortestDistances[$"{sourceWh.WarehouseID}->{kv.Key.DestId}"];
                    cost += Math.Round((decimal)legDist * CostPerKm, 2);
                    totalDistanceKm += legDist;
                }

                foreach (var kv in truckDetourUsed)
                {
                    if (kv.Value <= 0) continue;
                    double detour = GetDetourDistance(kv.Key);
                    if (detour > 0)
                    {
                        cost += Math.Round((decimal)detour * CostPerKm, 2);
                        totalDistanceKm += detour;
                    }
                }

                // Tiny tie-breaker per unit moved so minimal disruption wins on equal route cost
                cost += currentMoves.Sum(m => m.Quantity) * 0.001m;
                return cost;
            }

            void Search(int startOptIdx, WarehouseDeficit def)
            {
                if (visitedNodes >= MaxRelocationSearchNodes)
                    return;
                visitedNodes++;

                if (def.IsSatisfied)
                {
                    decimal planCost = ComputePlanCost(out double planDist, out int trips);
                    if (planCost < bestCost ||
                        (planCost == bestCost && trips < bestTrips) ||
                        (planCost == bestCost && trips == bestTrips && planDist < bestDist))
                    {
                        bestCost = planCost;
                        bestDist = planDist;
                        bestTrips = trips;
                        bestMoves = new List<RelocationMove>(currentMoves);
                    }
                    return;
                }

                decimal currentCost = ComputePlanCost(out _, out _);
                if (currentCost >= bestCost)
                    return;

                // Lower bound: if no trips exist yet, at least cheapest remaining option's leg distance must be paid
                for (int i = startOptIdx; i < candidateOptions.Count; i++)
                {
                    if (visitedNodes >= MaxRelocationSearchNodes)
                        return;

                    var opt = candidateOptions[i];
                    if (itemQtyLeft[opt.InvIdx] <= 0) continue;

                    var invItem = workingInventory[opt.InvIdx];
                    var prod = productMap[invItem.ProductID];

                    // Skip if this item does not reduce any remaining deficit
                    def.CompanyWeight.TryGetValue(invItem.CompanyID, out long needCW);
                    def.CompanyVolume.TryGetValue(invItem.CompanyID, out long needCV);
                    long needW = Math.Max(def.PhysicalWeight, needCW);
                    long needV = Math.Max(def.PhysicalVolume, needCV);
                    if (needW <= 0 && needV <= 0) continue;

                    var tRem = truckRemCur[opt.Truck.TruckID];
                    var dWhRem = destWhRemCur[opt.Dest.WarehouseID];
                    bool hasCompCap = destCompRemCur.TryGetValue((opt.Dest.WarehouseID, invItem.CompanyID), out var dCompRem);

                    int maxByTruckW = prod.Weight > 0 ? (int)(tRem.W / prod.Weight) : itemQtyLeft[opt.InvIdx];
                    int maxByTruckV = prod.Volume > 0 ? (int)(tRem.V / prod.Volume) : itemQtyLeft[opt.InvIdx];
                    int maxByDestW = prod.Weight > 0 ? (int)(dWhRem.W / prod.Weight) : itemQtyLeft[opt.InvIdx];
                    int maxByDestV = prod.Volume > 0 ? (int)(dWhRem.V / prod.Volume) : itemQtyLeft[opt.InvIdx];
                    if (hasCompCap && prod.Weight > 0) maxByDestW = Math.Min(maxByDestW, (int)(dCompRem.W / prod.Weight));
                    if (hasCompCap && prod.Volume > 0) maxByDestV = Math.Min(maxByDestV, (int)(dCompRem.V / prod.Volume));

                    int maxMoveable = Math.Min(
                        itemQtyLeft[opt.InvIdx],
                        Math.Min(Math.Min(maxByTruckW, maxByTruckV), Math.Min(maxByDestW, maxByDestV)));

                    if (maxMoveable <= 0) continue;

                    // Compute incremental trip cost if this (truck, dest) pair isn't active yet
                    var tripKey = (opt.Truck.TruckID, opt.Dest.WarehouseID);
                    bool isNewTrip = !activeTrips.TryGetValue(tripKey, out int activeCnt) || activeCnt == 0;
                    bool isNewDetour = opt.DetourDist > 0 && (!truckDetourUsed.TryGetValue(opt.Truck.TruckID, out int dtCnt) || dtCnt == 0);
                    decimal addedCost = (isNewTrip ? Math.Round((decimal)opt.LegDist * CostPerKm, 2) : 0m) +
                                        (isNewDetour ? Math.Round((decimal)opt.DetourDist * CostPerKm, 2) : 0m);

                    if (currentCost + addedCost >= bestCost)
                        continue;

                    int neededUnits = 1;
                    if (prod.Weight > 0 && needW > 0)
                        neededUnits = Math.Max(neededUnits, (int)((needW + prod.Weight - 1) / prod.Weight));
                    if (prod.Volume > 0 && needV > 0)
                        neededUnits = Math.Max(neededUnits, (int)((needV + prod.Volume - 1) / prod.Volume));

                    var quantitiesToTry = new List<int>();
                    int targetQ = Math.Min(maxMoveable, neededUnits);
                    quantitiesToTry.Add(targetQ);
                    if (maxMoveable != targetQ) quantitiesToTry.Add(maxMoveable);
                    if (targetQ > 1) quantitiesToTry.Add(1);

                    foreach (int qty in quantitiesToTry)
                    {
                        long moveW = (long)prod.Weight * qty;
                        long moveV = (long)prod.Volume * qty;

                        // Apply state
                        itemQtyLeft[opt.InvIdx] -= qty;
                        truckRemCur[opt.Truck.TruckID] = (tRem.W - moveW, tRem.V - moveV);
                        destWhRemCur[opt.Dest.WarehouseID] = (dWhRem.W - moveW, dWhRem.V - moveV);
                        if (hasCompCap)
                            destCompRemCur[(opt.Dest.WarehouseID, invItem.CompanyID)] = (dCompRem.W - moveW, dCompRem.V - moveV);

                        activeTrips[tripKey] = activeCnt + 1;
                        if (opt.DetourDist > 0)
                            truckDetourUsed[opt.Truck.TruckID] = (truckDetourUsed.TryGetValue(opt.Truck.TruckID, out int prevDt) ? prevDt : 0) + 1;

                        def.PhysicalWeight -= moveW;
                        def.PhysicalVolume -= moveV;
                        if (def.CompanyWeight.ContainsKey(invItem.CompanyID))
                            def.CompanyWeight[invItem.CompanyID] -= moveW;
                        if (def.CompanyVolume.ContainsKey(invItem.CompanyID))
                            def.CompanyVolume[invItem.CompanyID] -= moveV;

                        var possibleIds = possibleDestsByInvIdx[opt.InvIdx]
                            .Select(d => d.Dest.WarehouseID)
                            .ToList();

                        currentMoves.Add(new RelocationMove(
                            opt.InvIdx,
                            prod.ProductID,
                            prod.ProductName,
                            invItem.CompanyID,
                            prod.Weight,
                            prod.Volume,
                            prod.Value,
                            opt.Dest.WarehouseID,
                            opt.Dest.WarehouseName,
                            opt.Truck.TruckID,
                            qty,
                            opt.LegDist,
                            addedCost,
                            opt.IsNewWh,
                            possibleIds));

                        Search(i + 1, def);

                        // Undo state
                        currentMoves.RemoveAt(currentMoves.Count - 1);
                        def.PhysicalWeight += moveW;
                        def.PhysicalVolume += moveV;
                        if (def.CompanyWeight.ContainsKey(invItem.CompanyID))
                            def.CompanyWeight[invItem.CompanyID] += moveW;
                        if (def.CompanyVolume.ContainsKey(invItem.CompanyID))
                            def.CompanyVolume[invItem.CompanyID] += moveV;

                        if (opt.DetourDist > 0)
                            truckDetourUsed[opt.Truck.TruckID]--;
                        activeTrips[tripKey] = activeCnt;

                        if (hasCompCap)
                            destCompRemCur[(opt.Dest.WarehouseID, invItem.CompanyID)] = dCompRem;
                        destWhRemCur[opt.Dest.WarehouseID] = dWhRem;
                        truckRemCur[opt.Truck.TruckID] = tRem;
                        itemQtyLeft[opt.InvIdx] += qty;
                    }
                }
            }

            Search(0, CloneDeficit(initialDeficit));

            if (bestMoves == null)
                return null;

            // Apply winning moves to cloned inventory and truckRemaining
            var resultInventory = CloneInventory(workingInventory);
            var resultTrucks = new Dictionary<int, (long Weight, long Volume)>(truckRemaining);
            var relocationDetails = new List<RelocationDetail>();

            foreach (var move in bestMoves)
            {
                var srcItem = resultInventory[move.InventoryIndex];
                srcItem.Quantity -= move.Quantity;

                var destItem = resultInventory.FirstOrDefault(x =>
                    x.WarehouseID == move.DestinationWarehouseID &&
                    x.ProductID == move.ProductID &&
                    x.CompanyID == move.CompanyID);

                if (destItem == null)
                {
                    resultInventory.Add(new WarehouseInventory
                    {
                        WarehouseID = move.DestinationWarehouseID,
                        ProductID = move.ProductID,
                        CompanyID = move.CompanyID,
                        Quantity = move.Quantity
                    });
                }
                else
                {
                    destItem.Quantity += move.Quantity;
                }

                var tRem = resultTrucks[move.TruckID];
                resultTrucks[move.TruckID] = (
                    tRem.Weight - (long)move.UnitWeight * move.Quantity,
                    tRem.Volume - (long)move.UnitVolume * move.Quantity);

                relocationDetails.Add(new RelocationDetail
                {
                    ProductID = move.ProductID,
                    ProductName = move.ProductName,
                    CompanyID = move.CompanyID,
                    Weight = move.UnitWeight,
                    Volume = move.UnitVolume,
                    Value = move.UnitValue,
                    Quantity = move.Quantity,
                    SourceWarehouseID = sourceWh.WarehouseID,
                    SourceWarehouseName = sourceWh.WarehouseName,
                    DestinationWarehouseID = move.DestinationWarehouseID,
                    DestinationWarehouseName = move.DestinationWarehouseName,
                    PossibleDestinationWarehouseIDs = move.PossibleDestinationWarehouseIDs,
                    TruckID = move.TruckID,
                    ShortestPathCost = Math.Round(move.LegDistance, 2),
                    PathWarehouseIDs = new List<int> { sourceWh.WarehouseID, move.DestinationWarehouseID }
                });
            }

            return new RelocationPlanResult
            {
                Success = true,
                Relocations = MergeRelocations(relocationDetails),
                UpdatedInventory = resultInventory,
                UpdatedTruckRemaining = resultTrucks,
                TotalCost = bestCost,
                TotalDistanceKm = bestDist,
                DistinctTrips = bestTrips
            };
        }

        private static List<RelocationDetail> MergeRelocations(List<RelocationDetail> relocations)
        {
            return relocations
                .GroupBy(r => (r.ProductID, r.CompanyID, r.SourceWarehouseID, r.DestinationWarehouseID, r.TruckID))
                .Select(g =>
                {
                    var first = g.First();
                    return new RelocationDetail
                    {
                        ProductID = first.ProductID,
                        ProductName = first.ProductName,
                        CompanyID = first.CompanyID,
                        Weight = first.Weight,
                        Volume = first.Volume,
                        Value = first.Value,
                        Quantity = g.Sum(x => x.Quantity),
                        SourceWarehouseID = first.SourceWarehouseID,
                        SourceWarehouseName = first.SourceWarehouseName,
                        DestinationWarehouseID = first.DestinationWarehouseID,
                        DestinationWarehouseName = first.DestinationWarehouseName,
                        PossibleDestinationWarehouseIDs = first.PossibleDestinationWarehouseIDs,
                        TruckID = first.TruckID,
                        ShortestPathCost = first.ShortestPathCost,
                        PathWarehouseIDs = first.PathWarehouseIDs
                    };
                })
                .OrderBy(r => r.SourceWarehouseID)
                .ThenBy(r => r.DestinationWarehouseID)
                .ThenBy(r => r.TruckID)
                .ThenBy(r => r.ProductID)
                .ToList();
        }

        private static Dictionary<int, (long Weight, long Volume)> CreateFullTruckCapacity(List<TruckResult> trucks) =>
            trucks.ToDictionary(
                t => t.TruckID,
                t => ((long)Math.Max(0, t.MaxWeight), (long)Math.Max(0, t.MaxVolume)));

        private static Dictionary<int, (long Weight, long Volume)> CreateTruckCapacityAfterUnload(
            List<TruckResult> trucks,
            List<IncomingCargo> incomingList,
            int[] assignments,
            int sourceWarehouseId)
        {
            var cap = CreateFullTruckCapacity(trucks);
            for (int i = 0; i < incomingList.Count; i++)
            {
                if (i >= assignments.Length) continue;
                int dest = assignments[i];
                if (dest <= 0 || dest == sourceWarehouseId) continue;
                var inc = incomingList[i];
                var cur = cap[inc.TruckID];
                cap[inc.TruckID] = (
                    Math.Max(0, cur.Weight - inc.Weight),
                    Math.Max(0, cur.Volume - inc.Volume));
            }
            return cap;
        }

        private static Dictionary<int, (long Weight, long Volume)> SubtractRelocationFromCapacity(
            Dictionary<int, (long Weight, long Volume)> capacity,
            List<RelocationDetail> relocations)
        {
            var result = new Dictionary<int, (long Weight, long Volume)>(capacity);
            foreach (var rel in relocations)
            {
                if (!result.TryGetValue(rel.TruckID, out var rem)) continue;
                result[rel.TruckID] = (
                    Math.Max(0, rem.Weight - (long)rel.Weight * rel.Quantity),
                    Math.Max(0, rem.Volume - (long)rel.Volume * rel.Quantity));
            }
            return result;
        }

        private static Dictionary<int, (long W, long V)> BuildDestinationFreePhysical(
            Warehouse sourceWh,
            List<Warehouse> allCandidateWarehouses,
            Dictionary<int, (long W, long V)> reservedWh,
            Dictionary<int, (long W, long V)> initDestW)
        {
            var destFreeWh = new Dictionary<int, (long W, long V)>();
            foreach (var dest in allCandidateWarehouses)
            {
                if (dest.WarehouseID == sourceWh.WarehouseID) continue;
                var dW = initDestW[dest.WarehouseID];
                reservedWh.TryGetValue(dest.WarehouseID, out var rW);
                destFreeWh[dest.WarehouseID] = (
                    Math.Max(0, dest.MaxWeight - dW.W - rW.W),
                    Math.Max(0, dest.MaxVolume - dW.V - rW.V));
            }
            return destFreeWh;
        }

        private static Dictionary<(int WhId, int CoId), (long W, long V)> BuildDestinationFreeCompany(
            Warehouse sourceWh,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), (long W, long V)> reservedComp,
            Dictionary<(int WId, int CId), (long W, long V)> initDestC)
        {
            var destFreeComp = new Dictionary<(int WhId, int CoId), (long W, long V)>();
            foreach (var alloc in companyAllocations)
            {
                if (alloc.WarehouseID == sourceWh.WarehouseID) continue;
                var key = (alloc.WarehouseID, alloc.CompanyID);
                var dC = initDestC.TryGetValue(key, out var c1) ? c1 : (W: 0L, V: 0L);
                reservedComp.TryGetValue(key, out var rC);
                destFreeComp[key] = (
                    Math.Max(0, alloc.WeightAllocation - dC.W - rC.W),
                    Math.Max(0, alloc.VolumeAllocation - dC.V - rC.V));
            }
            return destFreeComp;
        }

        private static bool ItemReducesDeficit(WarehouseDeficit def, int companyId, int unitWeight, int unitVolume)
        {
            bool helpsCompany =
                (def.CompanyWeight.TryGetValue(companyId, out long cw) && cw > 0) ||
                (def.CompanyVolume.TryGetValue(companyId, out long cv) && cv > 0);
            bool helpsPhysical = def.PhysicalWeight > 0 || def.PhysicalVolume > 0;
            return helpsCompany || helpsPhysical;
        }

        private static double GetTruckDetourDistance(
            int truckId,
            int sourceWarehouseId,
            HashSet<int> deliveringTruckIds,
            Dictionary<int, HashSet<int>> truckStops,
            Dictionary<string, double>? shortestDistances)
        {
            if (deliveringTruckIds.Contains(truckId))
                return 0d;
            if (shortestDistances == null)
                return 100000d;
            if (!truckStops.TryGetValue(truckId, out var stops) || stops.Count == 0)
                return 0d;

            double minDetour = double.PositiveInfinity;
            foreach (int stopId in stops)
            {
                if (stopId == sourceWarehouseId) return 0d;
                if (shortestDistances.TryGetValue($"{stopId}->{sourceWarehouseId}", out double d) && double.IsFinite(d))
                    minDetour = Math.Min(minDetour, d);
            }
            return double.IsFinite(minDetour) ? minDetour : 100000d;
        }

        private static RelocationPlanResult BuildRelocationResult(
            Warehouse sourceWh,
            List<WarehouseInventory> workingInventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            List<RelocationMove> moves,
            decimal totalCost,
            double totalDist,
            int tripCount,
            Dictionary<int, Product> productMap)
        {
            var resultInventory = CloneInventory(workingInventory);
            var resultTrucks = new Dictionary<int, (long Weight, long Volume)>(truckRemaining);
            var relocationDetails = new List<RelocationDetail>();

            foreach (var move in moves)
            {
                var srcItem = resultInventory[move.InventoryIndex];
                srcItem.Quantity -= move.Quantity;

                var destItem = resultInventory.FirstOrDefault(x =>
                    x.WarehouseID == move.DestinationWarehouseID &&
                    x.ProductID == move.ProductID &&
                    x.CompanyID == move.CompanyID);

                if (destItem == null)
                {
                    resultInventory.Add(new WarehouseInventory
                    {
                        WarehouseID = move.DestinationWarehouseID,
                        ProductID = move.ProductID,
                        CompanyID = move.CompanyID,
                        Quantity = move.Quantity
                    });
                }
                else
                {
                    destItem.Quantity += move.Quantity;
                }

                var tRem = resultTrucks[move.TruckID];
                resultTrucks[move.TruckID] = (
                    tRem.Weight - (long)move.UnitWeight * move.Quantity,
                    tRem.Volume - (long)move.UnitVolume * move.Quantity);

                relocationDetails.Add(new RelocationDetail
                {
                    ProductID = move.ProductID,
                    ProductName = move.ProductName,
                    CompanyID = move.CompanyID,
                    Weight = move.UnitWeight,
                    Volume = move.UnitVolume,
                    Value = move.UnitValue,
                    Quantity = move.Quantity,
                    SourceWarehouseID = sourceWh.WarehouseID,
                    SourceWarehouseName = sourceWh.WarehouseName,
                    DestinationWarehouseID = move.DestinationWarehouseID,
                    DestinationWarehouseName = move.DestinationWarehouseName,
                    PossibleDestinationWarehouseIDs = move.PossibleDestinationWarehouseIDs,
                    TruckID = move.TruckID,
                    ShortestPathCost = Math.Round(move.LegDistance, 2),
                    PathWarehouseIDs = new List<int> { sourceWh.WarehouseID, move.DestinationWarehouseID }
                });
            }

            return new RelocationPlanResult
            {
                Success = true,
                Relocations = MergeRelocations(relocationDetails),
                UpdatedInventory = resultInventory,
                UpdatedTruckRemaining = resultTrucks,
                TotalCost = totalCost,
                TotalDistanceKm = totalDist,
                DistinctTrips = tripCount
            };
        }

        private static WarehouseDeficit ComputeWarehouseDeficit(
            Warehouse wh,
            (long W, long V) curWhUsage,
            (long W, long V) resWhUsage,
            Dictionary<(int WId, int CId), (long W, long V)> curCompUsage,
            Dictionary<(int WId, int CId), (long W, long V)> resCompUsage,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap)
        {
            var deficit = new WarehouseDeficit
            {
                PhysicalWeight = Math.Max(0, curWhUsage.W + resWhUsage.W - wh.MaxWeight),
                PhysicalVolume = Math.Max(0, curWhUsage.V + resWhUsage.V - wh.MaxVolume)
            };

            foreach (var alloc in companyAllocations)
            {
                if (alloc.WarehouseID != wh.WarehouseID) continue;
                var key = (wh.WarehouseID, alloc.CompanyID);
                var cCur = curCompUsage.TryGetValue(key, out var c1) ? c1 : (W: 0L, V: 0L);
                var cRes = resCompUsage.TryGetValue(key, out var c2) ? c2 : (W: 0L, V: 0L);

                long overW = Math.Max(0, cCur.W + cRes.W - alloc.WeightAllocation);
                long overV = Math.Max(0, cCur.V + cRes.V - alloc.VolumeAllocation);
                if (overW > 0) deficit.CompanyWeight[alloc.CompanyID] = overW;
                if (overV > 0) deficit.CompanyVolume[alloc.CompanyID] = overV;
            }

            return deficit;
        }

        private static WarehouseDeficit CloneDeficit(WarehouseDeficit d)
        {
            var clone = new WarehouseDeficit
            {
                PhysicalWeight = d.PhysicalWeight,
                PhysicalVolume = d.PhysicalVolume
            };
            foreach (var kv in d.CompanyWeight) clone.CompanyWeight[kv.Key] = kv.Value;
            foreach (var kv in d.CompanyVolume) clone.CompanyVolume[kv.Key] = kv.Value;
            return clone;
        }

        private static Dictionary<int, double> ComputeMinRelocationDistances(
            List<Warehouse> selectedWarehouses,
            List<Warehouse> allCandidateWarehouses,
            Dictionary<string, double>? shortestDistances)
        {
            var map = new Dictionary<int, double>();
            foreach (var sw in selectedWarehouses)
            {
                double best = double.PositiveInfinity;
                if (shortestDistances != null)
                {
                    foreach (var dw in allCandidateWarehouses)
                    {
                        if (dw.WarehouseID == sw.WarehouseID) continue;
                        if (shortestDistances.TryGetValue($"{sw.WarehouseID}->{dw.WarehouseID}", out double d) && double.IsFinite(d))
                            best = Math.Min(best, d);
                    }
                }
                map[sw.WarehouseID] = best;
            }
            return map;
        }

        private static IncomingCargo FindFirstInfeasibleIncomingProduct(
            List<IncomingCargo> incomingList,
            List<Warehouse> selectedWarehouses,
            List<Warehouse> allCandidateWarehouses,
            List<WarehouseCompanyAllocation> companyAllocations,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            List<WarehouseInventory> inventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            List<TruckResult> trucks,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            var (wU, cU) = ComputeAllUsage(inventory, allCandidateWarehouses, companyAllocations, productMap);

            // Pass 1: hard blockers (no quota / product bigger than quota) can never be fixed by relocation, report them first.
            foreach (var inc in incomingList)
            {
                bool hardOk = selectedWarehouses.Any(w =>
                    allocationMap.TryGetValue((w.WarehouseID, inc.CompanyID), out var a) &&
                    a.WeightAllocation >= inc.Weight &&
                    a.VolumeAllocation >= inc.Volume &&
                    w.MaxWeight >= inc.Weight &&
                    w.MaxVolume >= inc.Volume);
                if (!hardOk) return inc;
            }

            // Pass 2: products that do not fit directly (these need relocation).
            foreach (var inc in incomingList)
            {
                bool hasAlloc = selectedWarehouses.Any(w =>
                    allocationMap.TryGetValue((w.WarehouseID, inc.CompanyID), out var alloc) &&
                    alloc.WeightAllocation >= inc.Weight &&
                    alloc.VolumeAllocation >= inc.Volume &&
                    w.MaxWeight >= inc.Weight &&
                    w.MaxVolume >= inc.Volume);
                if (!hasAlloc) return inc;

                bool fitsDirectly = selectedWarehouses.Any(w =>
                {
                    var key = (w.WarehouseID, inc.CompanyID);
                    if (!allocationMap.TryGetValue(key, out var alloc)) return false;
                    return cU[key].W + inc.Weight <= alloc.WeightAllocation &&
                           cU[key].V + inc.Volume <= alloc.VolumeAllocation &&
                           wU[w.WarehouseID].W + inc.Weight <= w.MaxWeight &&
                           wU[w.WarehouseID].V + inc.Volume <= w.MaxVolume;
                });
                if (!fitsDirectly) return inc;
            }
            return incomingList[0];
        }

        private static string BuildFailureReason(
            IncomingCargo prod,
            List<Warehouse> selectedWarehouses,
            List<Warehouse> allCandidateWarehouses,
            Dictionary<(int WarehouseID, int CompanyID), WarehouseCompanyAllocation> allocationMap,
            Dictionary<int, (long W, long V)> beforeWhUsage,
            Dictionary<(int WId, int CId), (long W, long V)> beforeCompUsage,
            List<WarehouseInventory> inventory,
            Dictionary<int, (long Weight, long Volume)> truckRemaining,
            Dictionary<int, Product> productMap,
            Dictionary<string, double>? shortestDistances)
        {
            bool anySelectedQuota = selectedWarehouses.Any(w => allocationMap.ContainsKey((w.WarehouseID, prod.CompanyID)));
            var validWhNames = allCandidateWarehouses
                .Where(w => allocationMap.ContainsKey((w.WarehouseID, prod.CompanyID)))
                .Select(w => $"{w.WarehouseName} (#{w.WarehouseID})")
                .ToList();

            string validText = validWhNames.Count > 0
                ? $" Warehouses with allocation for company {prod.CompanyID}: {string.Join(", ", validWhNames)}."
                : string.Empty;

            if (!anySelectedQuota)
            {
                return $"No WarehouseCompanyAllocation exists for company {prod.CompanyID} in the selected warehouse(s), so existing-stock relocation cannot make it legal for this warehouse (DB constraint).{validText}";
            }

            bool fitsAnyMax = selectedWarehouses.Any(w =>
                allocationMap.TryGetValue((w.WarehouseID, prod.CompanyID), out var alloc) &&
                alloc.WeightAllocation >= prod.Weight &&
                alloc.VolumeAllocation >= prod.Volume &&
                w.MaxWeight >= prod.Weight &&
                w.MaxVolume >= prod.Volume);

            if (!fitsAnyMax)
            {
                return $"Product dimensions ({prod.Weight} kg, {prod.Volume} m³) exceed the selected warehouse(s)' physical capacity or company allocation limit.";
            }

            bool anyRelocatableUnitFitsTruck = inventory.Any(inv =>
                selectedWarehouses.Any(w => w.WarehouseID == inv.WarehouseID) &&
                inv.Quantity > 0 &&
                productMap.TryGetValue(inv.ProductID, out var ep) &&
                truckRemaining.Values.Any(tr => tr.Weight >= ep.Weight && tr.Volume >= ep.Volume));

            if (!anyRelocatableUnitFitsTruck)
            {
                return "Selected warehouse(s) are full and even after unloading incoming cargo the selected truck(s) cannot carry any existing warehouse product for relocation.";
            }

            return "Selected warehouse(s) lack sufficient company quota or remaining capacity for this loaded product even after legal existing-stock relocation on the shortest reachable routes (including non-selected warehouses).";
        }

        private static (Dictionary<int, (long W, long V)> whUsage, Dictionary<(int WId, int CId), (long W, long V)> compUsage)
            ComputeAllUsage(
                List<WarehouseInventory> inv,
                List<Warehouse> allCandidateWarehouses,
                List<WarehouseCompanyAllocation> companyAllocations,
                Dictionary<int, Product> productMap)
        {
            var wU = allCandidateWarehouses.ToDictionary(w => w.WarehouseID, _ => (W: 0L, V: 0L));
            var cU = companyAllocations.ToDictionary(a => (a.WarehouseID, a.CompanyID), _ => (W: 0L, V: 0L));

            foreach (var item in inv)
            {
                if (item.Quantity <= 0 || !productMap.TryGetValue(item.ProductID, out var prod)) continue;
                long wt = (long)prod.Weight * item.Quantity;
                long vol = (long)prod.Volume * item.Quantity;

                if (wU.ContainsKey(item.WarehouseID))
                    wU[item.WarehouseID] = (wU[item.WarehouseID].W + wt, wU[item.WarehouseID].V + vol);

                var key = (item.WarehouseID, prod.CompanyID);
                if (cU.ContainsKey(key))
                    cU[key] = (cU[key].W + wt, cU[key].V + vol);
            }
            return (wU, cU);
        }

        private static List<WarehouseInventory> CloneInventory(List<WarehouseInventory> source) =>
            source.Select(x => new WarehouseInventory
            {
                WarehouseID = x.WarehouseID,
                ProductID = x.ProductID,
                CompanyID = x.CompanyID,
                Quantity = x.Quantity
            }).ToList();

        private static DPState CreateNextState(
            DPState previous,
            int warehouseID,
            int weight,
            int volume,
            bool allocated,
            bool strictQuota,
            bool isSelectedWarehouse,
            double fallbackDistance,
            double estimatedRelocPenalty)
        {
            var assignments = new int[previous.Assignments.Length + 1];
            Array.Copy(previous.Assignments, assignments, previous.Assignments.Length);
            assignments[^1] = warehouseID;

            return new DPState
            {
                WarehouseUsage = (long[])previous.WarehouseUsage.Clone(),
                CompanyUsage = (long[])previous.CompanyUsage.Clone(),
                Assignments = assignments,
                AllocatedCount = previous.AllocatedCount + (allocated ? 1 : 0),
                SelectedWarehouseCount = previous.SelectedWarehouseCount + (allocated && isSelectedWarehouse ? 1 : 0),
                FallbackDistance = previous.FallbackDistance + (allocated && !isSelectedWarehouse ? fallbackDistance : 0),
                EstimatedRelocationPenalty = previous.EstimatedRelocationPenalty + estimatedRelocPenalty,
                StrictQuotaCount = previous.StrictQuotaCount + (strictQuota ? 1 : 0),
                TotalWeight = previous.TotalWeight + (allocated ? weight : 0),
                TotalVolume = previous.TotalVolume + (allocated ? volume : 0)
            };
        }

        private static void AddState(Dictionary<string, DPState> layer, DPState state)
        {
            string key = CreateStateKey(state);
            if (!layer.TryGetValue(key, out var existing))
            {
                layer.Add(key, state);
                return;
            }

            if (state.AllocatedCount > existing.AllocatedCount ||
                (state.AllocatedCount == existing.AllocatedCount && state.EstimatedRelocationPenalty < existing.EstimatedRelocationPenalty) ||
                (state.AllocatedCount == existing.AllocatedCount && state.EstimatedRelocationPenalty == existing.EstimatedRelocationPenalty && CompareAssignments(state.Assignments, existing.Assignments) < 0))
            {
                layer[key] = state;
            }
        }

        private static string CreateStateKey(DPState state) =>
            string.Join(",", state.WarehouseUsage) + "|" + string.Join(",", state.CompanyUsage);

        private static decimal StateBalancedUtilization(DPState state, long totalWCap, long totalVCap)
        {
            decimal w = totalWCap == 0 ? 0 : (decimal)state.TotalWeight / totalWCap;
            decimal v = totalVCap == 0 ? 0 : (decimal)state.TotalVolume / totalVCap;
            return Math.Min(w, v);
        }

        private static decimal StateCombinedUtilization(DPState state, long totalWCap, long totalVCap)
        {
            decimal w = totalWCap == 0 ? 0 : (decimal)state.TotalWeight / totalWCap;
            decimal v = totalVCap == 0 ? 0 : (decimal)state.TotalVolume / totalVCap;
            return w + v;
        }

        private static int CompareAssignments(int[] left, int[] right)
        {
            for (int i = 0; i < Math.Min(left.Length, right.Length); i++)
            {
                int compare = left[i].CompareTo(right[i]);
                if (compare != 0) return compare;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}